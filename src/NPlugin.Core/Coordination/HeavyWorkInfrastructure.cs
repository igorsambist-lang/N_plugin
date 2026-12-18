using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace NPlugin.Core.Coordination;

public sealed class HeavyWorkItem
{
    public string JobId { get; set; } = Guid.NewGuid().ToString("N");
    public string UniqueKey { get; set; } = "";
    public string Kind { get; set; } = "";
    public string RunId { get; set; } = "";
    public string PayloadJson { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime ReadyAtUtc { get; set; } = DateTime.UtcNow;
    public string State { get; set; } = "Queued";
    public string Owner { get; set; } = "";
    public DateTime? LeaseExpiresAtUtc { get; set; }
}

public sealed class HeavyWorkQueue
{
    private readonly string _path;
    private readonly string _mutexName;

    public static HeavyWorkQueue Default { get; } = new HeavyWorkQueue(Path.Combine(Paths.BaseDir, "queue", "heavy-work.json"));

    public HeavyWorkQueue(string path, string machineScope = "")
    {
        _path = path ?? throw new ArgumentNullException(nameof(path));
        var scope = string.IsNullOrWhiteSpace(machineScope) ? Environment.UserName : machineScope;
        _mutexName = "Local\\NPlugin.HeavyWorkQueue." + scope.Replace('\\', '_');
    }

    public HeavyWorkItem Enqueue(HeavyWorkItem item) => Enqueue(item, null);

    public HeavyWorkItem Enqueue(HeavyWorkItem item, Action<HeavyWorkItem> onEnqueued)
    {
        if (item == null) throw new ArgumentNullException(nameof(item));
        if (string.IsNullOrWhiteSpace(item.UniqueKey)) throw new InvalidDataException("UniqueKey обязателен для идемпотентного запуска.");
        using (Lock())
        {
            var jobs = Load();
            var existing = jobs.FirstOrDefault(job => job.UniqueKey == item.UniqueKey);
            if (existing != null) return existing;
            item.JobId = string.IsNullOrWhiteSpace(item.JobId) ? Guid.NewGuid().ToString("N") : item.JobId;
            item.State = item.ReadyAtUtc <= DateTime.UtcNow ? "Queued" : "Scheduled";
            jobs.Add(item);
            Save(jobs);
            onEnqueued?.Invoke(item);
            return item;
        }
    }

    public HeavyWorkItem ClaimNext(string owner, DateTime utcNow)
    {
        using (Lock())
        {
            var jobs = Load();
            foreach (var leased in jobs.Where(job => job.State == "Leased" && job.LeaseExpiresAtUtc <= utcNow))
            {
                leased.State = "Queued";
                leased.Owner = "";
                leased.LeaseExpiresAtUtc = null;
            }
            foreach (var scheduled in jobs.Where(job => job.State == "Scheduled" && job.ReadyAtUtc <= utcNow)) scheduled.State = "Queued";
            var next = jobs.Where(job => job.State == "Queued" && job.ReadyAtUtc <= utcNow)
                .OrderBy(job => job.ReadyAtUtc).ThenBy(job => job.CreatedAtUtc).FirstOrDefault();
            if (next == null)
            {
                Save(jobs);
                return null;
            }
            next.State = "Leased";
            next.Owner = owner ?? "";
            next.LeaseExpiresAtUtc = utcNow.AddMinutes(2);
            Save(jobs);
            return next;
        }
    }

    public void Heartbeat(string jobId, string owner, DateTime utcNow)
    {
        Update(jobId, owner, job => job.LeaseExpiresAtUtc = utcNow.AddMinutes(2));
    }

    public void Complete(string jobId, string owner, string state)
    {
        Update(jobId, owner, job =>
        {
            job.State = state;
            job.LeaseExpiresAtUtc = null;
        });
    }

    public bool Cancel(string jobId)
    {
        var canceled = false;
        Update(jobId, null, job =>
        {
            if (job.State != "Queued" && job.State != "Scheduled") return;
            job.State = "Canceled";
            canceled = true;
        }, requireOwner: false);
        return canceled;
    }

    public List<HeavyWorkItem> GetAll()
    {
        using (Lock()) return Load().OrderBy(job => job.CreatedAtUtc).ToList();
    }

    private void Update(string jobId, string owner, Action<HeavyWorkItem> update, bool requireOwner = true)
    {
        using (Lock())
        {
            var jobs = Load();
            var job = jobs.FirstOrDefault(item => item.JobId == jobId);
            if (job == null || requireOwner && !string.Equals(job.Owner, owner, StringComparison.Ordinal)) return;
            update(job);
            Save(jobs);
        }
    }

    private IDisposable Lock()
    {
        var mutex = new Mutex(false, _mutexName);
        try
        {
            try { mutex.WaitOne(TimeSpan.FromSeconds(30)); }
            catch (AbandonedMutexException) { }
            return new MutexLease(mutex);
        }
        catch
        {
            mutex.Dispose();
            throw;
        }
    }

    private List<HeavyWorkItem> Load()
    {
        if (!File.Exists(_path)) return new List<HeavyWorkItem>();
        return Json.Deserialize<List<HeavyWorkItem>>(File.ReadAllText(_path)) ?? new List<HeavyWorkItem>();
    }

    private void Save(List<HeavyWorkItem> jobs)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path));
        var temporary = _path + ".tmp";
        File.WriteAllText(temporary, Json.Serialize(jobs));
        if (File.Exists(_path)) File.Replace(temporary, _path, null);
        else File.Move(temporary, _path);
    }

    private sealed class MutexLease : IDisposable
    {
        private Mutex _mutex;
        public MutexLease(Mutex mutex) { _mutex = mutex; }
        public void Dispose()
        {
            if (_mutex == null) return;
            _mutex.ReleaseMutex();
            _mutex.Dispose();
            _mutex = null;
        }
    }
}

public interface IHeavyWorkLease : IDisposable
{
    string Token { get; }
}

public static class HeavyWorkGate
{
    private static readonly AsyncLocal<string> CurrentToken = new AsyncLocal<string>();
    private static string OwnerPath => Path.Combine(Paths.BaseDir, "queue", "heavy-work.owner");

    public static async Task<IHeavyWorkLease> AcquireAsync(CancellationToken cancellationToken, string nestedOwnerToken = null)
    {
        if (!string.IsNullOrWhiteSpace(nestedOwnerToken) && IsOwner(nestedOwnerToken))
            return new EmptyLease();
        if (CurrentToken.Value != null)
            return new EmptyLease();

        var token = Guid.NewGuid().ToString("N");
        var mutex = new Semaphore(1, 1, "Global\\NPlugin.HeavyWork.Execution");
        var acquired = await Task.Run(() =>
        {
            try
            {
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (mutex.WaitOne(TimeSpan.FromMilliseconds(250))) return true;
                }
            }
            catch
            {
                mutex.Dispose();
                throw;
            }
        }, cancellationToken);
        if (!acquired)
        {
            mutex.Dispose();
            throw new TimeoutException("Тяжёлая операция не получила слот выполнения.");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(OwnerPath));
        File.WriteAllText(OwnerPath, token + "|" + System.Diagnostics.Process.GetCurrentProcess().Id + "|" + DateTime.UtcNow.ToString("O"));
        CurrentToken.Value = token;
        return new ExecutionLease(mutex, token);
    }

    private static bool IsOwner(string token)
    {
        try
        {
            if (!File.Exists(OwnerPath)) return false;
            var content = File.ReadAllText(OwnerPath);
            if (!content.StartsWith(token + "|", StringComparison.Ordinal)) return false;
            if (CurrentToken.Value == token) return true;
            var parts = content.Split('|');
            if (parts.Length < 2 || !int.TryParse(parts[1], out var processId)) return false;
            try { System.Diagnostics.Process.GetProcessById(processId); return true; }
            catch (ArgumentException) { return false; }
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private sealed class ExecutionLease : IHeavyWorkLease
    {
        private Semaphore _mutex;
        private readonly string _token;
        public string Token => _token;
        public ExecutionLease(Semaphore mutex, string token) { _mutex = mutex; _token = token; }
        public void Dispose()
        {
            if (_mutex == null) return;
            if (CurrentToken.Value == _token) CurrentToken.Value = null;
            try { if (File.Exists(OwnerPath) && File.ReadAllText(OwnerPath).StartsWith(_token + "|", StringComparison.Ordinal)) File.Delete(OwnerPath); }
            catch (IOException) { }
            _mutex.Release();
            _mutex.Dispose();
            _mutex = null;
        }
    }

    private sealed class EmptyLease : IHeavyWorkLease
    {
        public string Token => CurrentToken.Value ?? "";
        public void Dispose() { }
    }
}

public static class CoordinationScheduleCalculator
{
    public static List<DateTime> NextRuns(CoordinationSchedule schedule, DateTime afterUtc, int count = 3)
    {
        if (schedule == null) throw new ArgumentNullException(nameof(schedule));
        if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
        var result = new List<DateTime>();
        if (count == 0 || schedule.Mode == "Now") return result;
        var zone = TimeZoneInfo.FindSystemTimeZoneById(schedule.TimeZoneId);
        var afterLocal = TimeZoneInfo.ConvertTimeFromUtc(afterUtc, zone);
        if (schedule.Mode == "Once")
        {
            if (schedule.StartAt.HasValue)
            {
                var local = DateTime.SpecifyKind(schedule.StartAt.Value, DateTimeKind.Unspecified);
                if (local > afterLocal && (!schedule.EndAt.HasValue || local <= schedule.EndAt.Value)) result.Add(ToUtc(local, zone));
            }
            return result;
        }
        if (schedule.Mode != "Recurring" || !schedule.StartAt.HasValue)
            throw new InvalidDataException("Для повторения задайте дату и время начала.");
        var start = DateTime.SpecifyKind(schedule.StartAt.Value, DateTimeKind.Unspecified);
        var days = new HashSet<DayOfWeek>(schedule.DaysOfWeek ?? new List<DayOfWeek>());
        var interval = Math.Max(1, schedule.IntervalDays);
        for (var date = start.Date; date <= afterLocal.Date.AddYears(5) && result.Count < count; date = date.AddDays(1))
        {
            if (date < start.Date || (date - start.Date).Days % interval != 0 || days.Count > 0 && !days.Contains(date.DayOfWeek)) continue;
            var local = date.Add(start.TimeOfDay);
            if (local <= afterLocal || local < start || schedule.EndAt.HasValue && local > schedule.EndAt.Value) continue;
            result.Add(ToUtc(local, zone));
        }
        return result;
    }

    public static string ScheduledUniqueKey(string taskId, DateTime scheduledUtc) => taskId + ":" + scheduledUtc.ToUniversalTime().Ticks;

    public static bool ShouldRunMissed(CoordinationSchedule schedule, DateTime scheduledUtc, DateTime agentStartedUtc)
    {
        if (scheduledUtc > agentStartedUtc) return true;
        return schedule.MissedStartPolicy == "RunOnce" && (!schedule.LastRunAt.HasValue || schedule.LastRunAt.Value < scheduledUtc);
    }

    private static DateTime ToUtc(DateTime local, TimeZoneInfo zone) => TimeZoneInfo.ConvertTimeToUtc(local, zone);
}
