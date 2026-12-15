using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NPlugin.Core.Exporting;

namespace NPlugin.Core.Remote;

/// <summary>
/// Устойчивая локальная очередь удалённых заданий:
/// дедупликация по JobId / IdempotencyKey, срок ожидания, восстановление после перезапуска клиента.
/// Прерванные задания не перезапускаются автоматически, чтобы не перезаписывать результаты неожиданно.
/// </summary>
public sealed class RemoteJobQueue
{
    private static readonly RemoteJobState[] ActiveStates =
    {
        RemoteJobState.Acknowledged, RemoteJobState.StartingRevit, RemoteJobState.Running,
    };

    private readonly string _storePath;
    private readonly object _gate = new object();
    private List<RemoteJobRecord> _jobs;

    public static RemoteJobQueue Default { get; } = new RemoteJobQueue(
        Path.Combine(Paths.BaseDir, "remote", "jobs.json"));

    public RemoteJobQueue(string storePath)
    {
        _storePath = storePath;
        _jobs = LoadFromDisk();
    }

    public RemoteJobRecord Enqueue(RemoteExportJobRequest request)
    {
        if (request == null)
            throw new ArgumentNullException(nameof(request));

        lock (_gate)
        {
            var existing = FindExisting(request.JobId, request.IdempotencyKey);
            if (existing != null)
            {
                var copy = existing.Clone();
                copy.IsDuplicate = true;
                return copy;
            }

            var expired = request.ExpiresAtUtc <= DateTime.UtcNow;
            var record = new RemoteJobRecord
            {
                JobId = string.IsNullOrWhiteSpace(request.JobId) ? Guid.NewGuid().ToString("N") : request.JobId,
                IdempotencyKey = request.IdempotencyKey ?? "",
                DeviceId = request.DeviceId ?? "",
                TemplateId = request.TemplateId ?? "",
                TemplateVersion = request.TemplateVersion,
                ModelIds = (request.ModelIds ?? new List<string>()).ToList(),
                Formats = (request.Formats ?? new List<string>()).ToList(),
                CreatedAtUtc = request.CreatedAtUtc,
                ExpiresAtUtc = request.ExpiresAtUtc,
                State = expired ? RemoteJobState.Expired : RemoteJobState.Queued,
                LastErrorCode = expired ? ExportErrorCode.JobExpired : ExportErrorCode.None,
                LastErrorMessage = expired ? "Срок ожидания задания истёк до постановки в очередь." : "",
                FinishedAtUtc = expired ? DateTime.UtcNow : (DateTime?)null,
            };
            _jobs.Add(record);
            SaveLocked();
            return record.Clone();
        }
    }

    public int RecoverAfterRestart()
    {
        lock (_gate)
        {
            var changed = 0;
            foreach (var job in _jobs)
            {
                if (ActiveStates.Contains(job.State))
                {
                    job.State = RemoteJobState.Interrupted;
                    job.FinishedAtUtc = DateTime.UtcNow;
                    job.LastErrorCode = ExportErrorCode.RevitUnavailable;
                    job.LastErrorMessage = "Выполнение прервано перезапуском Windows-клиента. Записанные файлы сохранены; для повтора создайте новое задание.";
                    changed++;
                }
            }

            changed += ExpireDueLocked();
            if (changed > 0)
                SaveLocked();
            return changed;
        }
    }

    public bool TryClaimNext(out RemoteJobRecord claimed)
    {
        lock (_gate)
        {
            ExpireDueLocked();
            var next = _jobs
                .Where(j => j.State == RemoteJobState.Queued && j.ExpiresAtUtc > DateTime.UtcNow)
                .OrderBy(j => j.CreatedAtUtc)
                .FirstOrDefault();
            if (next == null)
            {
                claimed = null;
                return false;
            }

            next.State = RemoteJobState.Acknowledged;
            next.StartedAtUtc = DateTime.UtcNow;
            SaveLocked();
            claimed = next.Clone();
            return true;
        }
    }

    public void SetState(string jobId, RemoteJobState state, ExportErrorCode errorCode = ExportErrorCode.None, string message = "")
    {
        lock (_gate)
        {
            var job = _jobs.FirstOrDefault(j => j.JobId == jobId);
            if (job == null)
                return;
            job.State = state;
            job.LastErrorCode = errorCode;
            job.LastErrorMessage = message ?? "";
            SaveLocked();
        }
    }

    public void AddItemResult(string jobId, ExportItemResult item)
    {
        lock (_gate)
        {
            var job = _jobs.FirstOrDefault(j => j.JobId == jobId);
            if (job == null || item == null)
                return;
            job.Items.Add(item);
            SaveLocked();
        }
    }

    public void Complete(string jobId, ExportRunResult result)
    {
        lock (_gate)
        {
            var job = _jobs.FirstOrDefault(j => j.JobId == jobId);
            if (job == null)
                return;

            job.FinishedAtUtc = DateTime.UtcNow;
            job.Items = result.Items.ToList();
            job.State = result.Status == ExportRunStatus.Succeeded ? RemoteJobState.Succeeded
                : result.Status == ExportRunStatus.PartiallySucceeded ? RemoteJobState.PartiallySucceeded
                : result.Status == ExportRunStatus.Canceled ? RemoteJobState.Canceled
                : RemoteJobState.Failed;
            var firstError = result.Items.FirstOrDefault(i => i.ErrorCode != ExportErrorCode.None);
            job.LastErrorCode = firstError?.ErrorCode ?? ExportErrorCode.None;
            job.LastErrorMessage = firstError?.ErrorMessage ?? "";
            SaveLocked();
        }
    }

    public void Fail(string jobId, ExportErrorCode code, string message, RemoteJobState state = RemoteJobState.Failed)
    {
        lock (_gate)
        {
            var job = _jobs.FirstOrDefault(j => j.JobId == jobId);
            if (job == null)
                return;
            job.State = state;
            job.LastErrorCode = code;
            job.LastErrorMessage = message ?? "";
            job.FinishedAtUtc = DateTime.UtcNow;
            SaveLocked();
        }
    }

    public bool Cancel(string jobId)
    {
        lock (_gate)
        {
            var job = _jobs.FirstOrDefault(j => j.JobId == jobId);
            if (job == null || (job.State != RemoteJobState.Queued && !ActiveStates.Contains(job.State)))
                return false;
            job.State = RemoteJobState.Canceled;
            job.LastErrorCode = ExportErrorCode.Canceled;
            job.FinishedAtUtc = DateTime.UtcNow;
            SaveLocked();
            return true;
        }
    }

    public RemoteJobRecord Get(string jobId)
    {
        lock (_gate)
            return _jobs.FirstOrDefault(j => j.JobId == jobId)?.Clone();
    }

    public List<RemoteJobRecord> GetAll()
    {
        lock (_gate)
            return _jobs.OrderByDescending(j => j.CreatedAtUtc).Select(j => j.Clone()).ToList();
    }

    public int ExpireDue()
    {
        lock (_gate)
        {
            var changed = ExpireDueLocked();
            if (changed > 0)
                SaveLocked();
            return changed;
        }
    }

    private RemoteJobRecord FindExisting(string jobId, string idempotencyKey)
    {
        if (!string.IsNullOrWhiteSpace(jobId))
        {
            var byId = _jobs.FirstOrDefault(j => j.JobId == jobId);
            if (byId != null)
                return byId;
        }

        if (!string.IsNullOrWhiteSpace(idempotencyKey))
            return _jobs.FirstOrDefault(j => j.IdempotencyKey == idempotencyKey);
        return null;
    }

    private int ExpireDueLocked()
    {
        var now = DateTime.UtcNow;
        var changed = 0;
        foreach (var job in _jobs.Where(j => j.State == RemoteJobState.Queued && j.ExpiresAtUtc <= now))
        {
            job.State = RemoteJobState.Expired;
            job.LastErrorCode = ExportErrorCode.JobExpired;
            job.LastErrorMessage = "Срок ожидания задания истёк.";
            job.FinishedAtUtc = now;
            changed++;
        }

        return changed;
    }

    private List<RemoteJobRecord> LoadFromDisk()
    {
        try
        {
            if (File.Exists(_storePath))
                return Json.Deserialize<List<RemoteJobRecord>>(File.ReadAllText(_storePath)) ?? new List<RemoteJobRecord>();
        }
        catch (Exception ex)
        {
            Log.Warn("Cannot read remote job queue: " + ex.Message);
        }

        return new List<RemoteJobRecord>();
    }

    private void SaveLocked()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_storePath));
            var temp = _storePath + ".tmp";
            File.WriteAllText(temp, Json.Serialize(_jobs));
            if (File.Exists(_storePath))
                File.Delete(_storePath);
            File.Move(temp, _storePath);
        }
        catch (Exception ex)
        {
            Log.Warn("Cannot save remote job queue: " + ex.Message);
        }
    }
}
