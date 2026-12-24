using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NPlugin.Core;
using NPlugin.Core.Coordination;
using NPlugin.Core.ClashAnalysis;

namespace NPlugin.Manager.Services;

public sealed class CoordinationBackgroundWorker : IDisposable
{
    private readonly HeavyWorkQueue _queue;
    private readonly CoordinationTaskStore _store;
    private readonly CoordinationRunService _runService;
    private readonly DateTime _startedUtc = DateTime.UtcNow;
    private CancellationTokenSource _cts;
    private CancellationTokenSource _activeRunCancellation;
    private string _activeTaskId;
    private readonly object _cancellationGate = new object();
    private Task _loop;

    public static CoordinationBackgroundWorker Default { get; } = new CoordinationBackgroundWorker(
        HeavyWorkQueue.Default, CoordinationTaskStore.Default, new CoordinationRunService());

    public event Action Changed;

    public CoordinationBackgroundWorker(HeavyWorkQueue queue, CoordinationTaskStore store, CoordinationRunService runService)
    {
        _queue = queue;
        _store = store;
        _runService = runService;
    }

    public void Start()
    {
        if (_loop != null) return;
        _cts = new CancellationTokenSource();
        _loop = Task.Run(RunLoopAsync);
    }

    public bool RequestCancel(string taskId)
    {
        lock (_cancellationGate)
        {
            if (_activeTaskId != taskId || _activeRunCancellation == null) return false;
            _ = _activeRunCancellation.CancelAsync();
            return true;
        }
    }

    private async Task RunLoopAsync()
    {
        var owner = Environment.MachineName + ":" + System.Diagnostics.Process.GetCurrentProcess().Id;
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                var item = _queue.ClaimNext(owner, DateTime.UtcNow);
                if (item != null)
                {
                    if (item.Kind == "clash.run") await ProcessAsync(item, owner);
                    else if (item.Kind == "clash.analysis") await ProcessAnalysisAsync(item, owner);
                    continue;
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { Log.Warn("Coordination worker: " + ex.Message); }
            try { await Task.Delay(TimeSpan.FromSeconds(2), _cts.Token); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task ProcessAsync(HeavyWorkItem item, string owner)
    {
        var task = Json.Deserialize<CoordinationTask>(item.PayloadJson);
        if (task == null)
        {
            _queue.Complete(item.JobId, owner, "Failed");
            return;
        }
        if (!item.UniqueKey.Contains(":manual:", StringComparison.Ordinal) && task.Schedule.Mode != "Now" && item.ReadyAtUtc < _startedUtc && !CoordinationScheduleCalculator.ShouldRunMissed(task.Schedule, item.ReadyAtUtc, _startedUtc))
        {
            task.State = CoordinationTaskState.Scheduled;
            task.ResultSummary = "Запуск пропущен: ПК или агент был выключен. Политика: пропускать.";
            task.Schedule.LastRunAt = item.ReadyAtUtc;
            _store.Save(task);
            _queue.Complete(item.JobId, owner, "Skipped");
            Changed?.Invoke();
            return;
        }

        using var heartbeat = new Timer(_ => _queue.Heartbeat(item.JobId, owner, DateTime.UtcNow), null, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(20));
        using var runCancellation = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        lock (_cancellationGate)
        {
            _activeTaskId = task.TaskId;
            _activeRunCancellation = runCancellation;
        }
        try
        {
            await _runService.RunAsync(task, runCancellation.Token);
            _queue.Complete(item.JobId, owner, task.State == CoordinationTaskState.Completed ? "Completed" : "PartiallyCompleted");
            if (task.State == CoordinationTaskState.Completed && task.RunAnalysisAfterSuccessfulRun && ClashAnalysisFeature.IsEnabled)
                EnqueueAnalysis(task);
        }
        catch (OperationCanceledException)
        {
            _queue.Complete(item.JobId, owner, _cts.IsCancellationRequested ? "Interrupted" : "Canceled");
        }
        catch (Exception ex)
        {
            if (task.State != CoordinationTaskState.Failed)
            {
                task.State = CoordinationTaskState.Failed;
                task.LastError = ex.Message;
                task.FinishedAtUtc = DateTime.UtcNow;
                _store.Save(task);
            }
            _queue.Complete(item.JobId, owner, "Failed");
        }
        finally
        {
            lock (_cancellationGate)
            {
                _activeTaskId = null;
                _activeRunCancellation = null;
            }
            if (!item.UniqueKey.Contains(":manual:", StringComparison.Ordinal))
                EnqueueNextRun(task);
            Changed?.Invoke();
        }
    }

    private async Task ProcessAnalysisAsync(HeavyWorkItem item, string owner)
    {
        var payload = Json.Deserialize<AnalysisQueuePayload>(item.PayloadJson);
        var task = payload == null ? null : _store.Get(payload.TaskId);
        if (task == null)
        {
            _queue.Complete(item.JobId, owner, "Failed");
            return;
        }
        using var heartbeat = new Timer(_ => _queue.Heartbeat(item.JobId, owner, DateTime.UtcNow), null, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(20));
        using var runCancellation = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        lock (_cancellationGate)
        {
            _activeTaskId = task.TaskId;
            _activeRunCancellation = runCancellation;
        }
        try
        {
            await new ClashAnalysisRunService(_store).RunAsync(task, payload.SourceRunId, PriorityPolicyResolver.DefaultProfile(), runCancellation.Token);
            _queue.Complete(item.JobId, owner, "Completed");
        }
        catch (OperationCanceledException) { _queue.Complete(item.JobId, owner, _cts.IsCancellationRequested ? "Interrupted" : "Canceled"); }
        catch (Exception ex)
        {
            Log.Warn("Clash analysis " + task.TaskId + ": " + ex.Message);
            _queue.Complete(item.JobId, owner, "Failed");
        }
        finally
        {
            lock (_cancellationGate)
            {
                _activeTaskId = null;
                _activeRunCancellation = null;
            }
            Changed?.Invoke();
        }
    }

    private void EnqueueAnalysis(CoordinationTask task)
    {
        var item = new HeavyWorkItem
        {
            UniqueKey = task.TaskId + ":clash-analysis:" + task.LastRunId + ":default-v1",
            Kind = "clash.analysis",
            ReadyAtUtc = DateTime.UtcNow,
            PayloadJson = Json.Serialize(new AnalysisQueuePayload { TaskId = task.TaskId, SourceRunId = task.LastRunId }),
        };
        item.RunId = item.JobId;
        _queue.Enqueue(item);
    }

    private sealed class AnalysisQueuePayload
    {
        public string TaskId { get; set; } = "";
        public string SourceRunId { get; set; } = "";
    }

    private void EnqueueNextRun(CoordinationTask task)
    {
        if (task.Schedule.Mode != "Recurring") return;
        var next = CoordinationScheduleCalculator.NextRuns(task.Schedule, DateTime.UtcNow, 1).FirstOrDefault();
        if (next == default) return;
        task.State = CoordinationTaskState.Scheduled;
        _store.Save(task);
        var item = new HeavyWorkItem
        {
            UniqueKey = CoordinationScheduleCalculator.ScheduledUniqueKey(task.TaskId, next),
            Kind = "clash.run",
            ReadyAtUtc = next,
            PayloadJson = _store.CreateImmutableSnapshot(task),
        };
        item.RunId = item.JobId;
        _queue.Enqueue(item);
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
    }
}
