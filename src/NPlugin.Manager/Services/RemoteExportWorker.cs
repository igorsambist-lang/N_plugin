using System;
using System.Threading;
using System.Threading.Tasks;
using NPlugin.Core;
using NPlugin.Core.Analytics;
using NPlugin.Core.Coordination;
using NPlugin.Core.Exporting;
using NPlugin.Core.Remote;

namespace NPlugin.Manager.Services;

/// <summary>
/// Фоновый обработчик очереди удалённого экспорта в NPlugin Manager:
/// восстановление после перезапуска, опрос транспорта, дедупликация, запуск Revit и выполнение через мост.
/// </summary>
public sealed class RemoteExportWorker : IDisposable
{
    private readonly RemoteJobQueue _queue;
    private readonly RemoteCatalogStore _catalogStore;
    private readonly RevitBridgeClient _bridge = new RevitBridgeClient();
    private CancellationTokenSource _cts;
    private Task _loopTask;

    public static RemoteExportWorker Default { get; } = new RemoteExportWorker(
        RemoteJobQueue.Default, RemoteCatalogStore.Default, DevicePairingService.Default);

    public IRemoteExportTransport Transport { get; private set; }

    public event Action Changed;

    public RemoteExportWorker(RemoteJobQueue queue, RemoteCatalogStore catalogStore, DevicePairingService pairing)
    {
        _queue = queue;
        _catalogStore = catalogStore;
        Pairing = pairing;
        Transport = new LoopbackRemoteTransport();
    }

    public DevicePairingService Pairing { get; }

    public void SetTransport(IRemoteExportTransport transport)
    {
        Transport = transport ?? throw new ArgumentNullException(nameof(transport));
    }

    public void Start()
    {
        if (_loopTask != null)
            return;

        var recovered = _queue.RecoverAfterRestart();
        if (recovered > 0)
            Log.Info($"RemoteExportWorker: marked {recovered} interrupted/expired jobs after restart.");

        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    public async Task<RemoteJobRecord> SubmitLocalAsync(RemoteExportJobRequest request, CancellationToken cancellationToken = default)
    {
        var record = _queue.Enqueue(request);
        Changed?.Invoke();
        if (record.IsDuplicate)
            return record;

        await ProcessJobAsync(record.JobId, cancellationToken);
        return _queue.Get(record.JobId);
    }

    private async Task RunLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                if (_queue.TryClaimNext(out var claimed))
                {
                    await ProcessClaimedAsync(claimed, cancellationToken);
                    continue;
                }

                if (Transport != null)
                {
                    var incoming = await Transport.PollNextJobAsync(cancellationToken);
                    if (incoming != null)
                    {
                        _queue.Enqueue(incoming);
                        Changed?.Invoke();
                        continue;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Warn("RemoteExportWorker loop: " + ex.Message);
            }

            try { await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task ProcessJobAsync(string jobId, CancellationToken cancellationToken)
    {
        if (_queue.Get(jobId) is { State: RemoteJobState.Queued } &&
            _queue.TryClaimNext(out var claimed) &&
            claimed.JobId == jobId)
        {
            await ProcessClaimedAsync(claimed, cancellationToken);
        }
    }

    private async Task ProcessClaimedAsync(RemoteJobRecord job, CancellationToken cancellationToken)
    {
        Changed?.Invoke();
        try
        {
            using var heavyWorkLease = await HeavyWorkGate.AcquireAsync(cancellationToken);
            if (Transport != null)
                await Transport.AckAsync(job.JobId, cancellationToken);

            var request = _catalogStore.BuildJobRequest(new RemoteExportJobRequest
            {
                JobId = job.JobId,
                IdempotencyKey = job.IdempotencyKey,
                DeviceId = job.DeviceId,
                TemplateId = job.TemplateId,
                TemplateVersion = job.TemplateVersion,
                ModelIds = job.ModelIds,
                Formats = job.Formats,
                CreatedAtUtc = job.CreatedAtUtc,
                ExpiresAtUtc = job.ExpiresAtUtc,
            });
            request.HeavyWorkOwnerToken = heavyWorkLease.Token;

            var catalog = _catalogStore.Load();
            var template = catalog.Templates.Find(t => t.TemplateId == job.TemplateId);
            _queue.SetState(job.JobId, RemoteJobState.StartingRevit);
            Changed?.Invoke();

            var year = template?.RevitVersion;
            if (string.IsNullOrWhiteSpace(year))
                throw new RemoteApiException(ExportErrorCode.RevitUnavailable, "Укажите версию Revit в шаблоне удалённого экспорта.");
            var ready = await _bridge.EnsureRevitReadyAsync(year, TimeSpan.FromMinutes(5), cancellationToken);
            if (ready.RevitVersion != year)
                throw new RemoteApiException(ExportErrorCode.RevitBusy,
                    $"Открыт Revit {ready.RevitVersion}, а заданию требуется Revit {year}.");

            _queue.SetState(job.JobId, RemoteJobState.Running);
            Changed?.Invoke();

            var result = await _bridge.ExecuteAsync(request, item =>
            {
                _queue.AddItemResult(job.JobId, item);
                Changed?.Invoke();
                if (Transport != null)
                    _ = Transport.ReportProgressAsync(job.JobId, RemoteJobState.Running, item, CancellationToken.None);
            }, cancellationToken);

            _queue.Complete(job.JobId, result);
            AnalyticsStore.Default.CommandFinished("RemoteExport", job.JobId, result.Status.ToString(),
                result.FailedCount > 0 ? "ExportFailed" : "None", (long)(result.FinishedAtUtc - result.StartedAtUtc).TotalMilliseconds);

            if (Transport != null)
                await Transport.CompleteAsync(job.JobId, result.ToSanitized(), cancellationToken);
        }
        catch (RemoteApiException ex)
        {
            _queue.Fail(job.JobId, ex.Code, ex.Message,
                ex.Code == ExportErrorCode.Canceled ? RemoteJobState.Canceled : RemoteJobState.Failed);
            AnalyticsStore.Default.CommandFinished("RemoteExport", job.JobId, "Failed", ex.Code.ToString(), 0);
        }
        catch (OperationCanceledException)
        {
            _queue.Fail(job.JobId, ExportErrorCode.Canceled, "Отменено пользователем.", RemoteJobState.Canceled);
            AnalyticsStore.Default.Canceled("RemoteExport", job.JobId);
        }
        catch (Exception ex)
        {
            _queue.Fail(job.JobId, ExportErrorClassifier.Classify(ex), ex.Message);
            Log.Error("RemoteExportWorker job " + job.JobId + ": " + ex);
        }
        finally
        {
            Changed?.Invoke();
        }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
    }
}
