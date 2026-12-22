using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace NPlugin.Core.Coordination;

public sealed class CoordinationTaskStore
{
    private readonly string _path;
    private readonly object _gate = new object();
    private readonly string _mutexName;

    public static CoordinationTaskStore Default { get; } = new CoordinationTaskStore(Paths.CoordinationTasksPath);

    public CoordinationTaskStore(string path)
    {
        _path = Path.GetFullPath(path ?? throw new ArgumentNullException(nameof(path)));
        using var sha = SHA256.Create();
        var hash = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(_path.ToUpperInvariant()))).Replace("-", "");
        _mutexName = "NPlugin.CoordinationTaskStore." + hash;
    }

    public List<CoordinationTask> Load()
    {
        lock (_gate)
        {
            using var fileLock = AcquireLock();
            var backup = _path + ".bak";
            var source = File.Exists(_path) ? _path : backup;
            if (!File.Exists(source)) return new List<CoordinationTask>();
            List<CoordinationTask> tasks;
            try { tasks = ReadTasks(source); }
            catch (System.Text.Json.JsonException) when (source == _path && File.Exists(backup))
            {
                File.Copy(_path, _path + ".invalid-" + Guid.NewGuid().ToString("N"));
                tasks = ReadTasks(backup);
                WriteTasks(tasks, keepBackup: true);
            }
            foreach (var task in tasks) Normalize(task);
            return tasks;
        }
    }

    public CoordinationTask Get(string taskId) => Load().FirstOrDefault(task => task.TaskId == taskId);

    public void Save(CoordinationTask task)
    {
        if (task == null) throw new ArgumentNullException(nameof(task));
        if (string.IsNullOrWhiteSpace(task.TaskId)) task.TaskId = Guid.NewGuid().ToString("N");
        task.SchemaVersion = 1;
        task.UpdatedAtUtc = DateTime.UtcNow;
        Normalize(task);
        lock (_gate)
        {
            using var fileLock = AcquireLock();
            var tasks = Load();
            var index = tasks.FindIndex(item => item.TaskId == task.TaskId);
            if (index >= 0) tasks[index] = task;
            else tasks.Add(task);
            WriteTasks(tasks);
        }
    }

    public void Delete(string taskId)
    {
        lock (_gate)
        {
            using var fileLock = AcquireLock();
            var tasks = Load();
            if (tasks.RemoveAll(task => task.TaskId == taskId) == 0) return;
            WriteTasks(tasks);
        }
    }

    private IDisposable AcquireLock()
    {
        var mutex = new Mutex(false, _mutexName);
        try
        {
            try
            {
                if (!mutex.WaitOne(TimeSpan.FromSeconds(30))) throw new IOException("Хранилище задач занято другим процессом.");
            }
            catch (AbandonedMutexException) { /* Previous process exited; this thread now owns the mutex. */ }
            return new MutexLease(mutex);
        }
        catch { mutex.Dispose(); throw; }
    }

    private sealed class MutexLease : IDisposable
    {
        private readonly Mutex _mutex;
        public MutexLease(Mutex mutex) => _mutex = mutex;
        public void Dispose() { _mutex.ReleaseMutex(); _mutex.Dispose(); }
    }

    private static List<CoordinationTask> ReadTasks(string path) =>
        Json.Deserialize<List<CoordinationTask>>(File.ReadAllText(path)) ?? throw new System.Text.Json.JsonException("Отсутствует список задач.");

    private void WriteTasks(List<CoordinationTask> tasks, bool keepBackup = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path)));
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(Json.Serialize(tasks));
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
            if (File.Exists(_path)) File.Replace(temporary, _path, keepBackup ? null : _path + ".bak");
            else File.Move(temporary, _path);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public CoordinationTask Clone(string taskId)
    {
        var source = Get(taskId);
        if (source == null) throw new FileNotFoundException("Задача не найдена.", taskId);
        var clone = Json.Deserialize<CoordinationTask>(Json.Serialize(source));
        clone.TaskId = Guid.NewGuid().ToString("N");
        clone.Name = source.Name + " — копия";
        clone.State = CoordinationTaskState.Draft;
        clone.StartedAtUtc = null;
        clone.FinishedAtUtc = null;
        clone.LastRunId = "";
        clone.LastReportDirectory = "";
        clone.LastPublishedReportDirectory = "";
        clone.LastError = "";
        clone.ResultSummary = "";
        clone.WorkingNwfPath = "";
        clone.NwdPath = "";
        clone.NwdPathIsCustom = false;
        clone.CurrentStage = "";
        clone.CurrentModelOrTest = "";
        clone.ProgressPercent = 0;
        clone.Schedule.LastRunAt = null;
        Save(clone);
        return clone;
    }

    public string CreateImmutableSnapshot(CoordinationTask task)
    {
        Normalize(task);
        return Json.Serialize(task);
    }

    private static void Normalize(CoordinationTask task)
    {
        if (task.SchemaVersion <= 0 || task.SchemaVersion > 1) throw new InvalidDataException("Неподдерживаемая версия задачи коллизий.");
        task.Models = task.Models ?? new List<CoordinationModel>();
        foreach (var model in task.Models)
            if (string.IsNullOrWhiteSpace(model.RepresentationId)) model.RepresentationId = model.ModelId;
        task.Rows = task.Rows ?? new List<ClashSide>();
        task.ExcludedMatrixRowIds = task.ExcludedMatrixRowIds ?? new HashSet<string>(StringComparer.Ordinal);
        task.SuppressedMatrixTests = task.SuppressedMatrixTests ?? new List<PlannedClashTest>();
        task.Cells = task.Cells ?? new List<MatrixCell>();
        task.Tests = task.Tests ?? new List<PlannedClashTest>();
        task.ExcludedRuleKeys = task.ExcludedRuleKeys ?? new HashSet<string>(StringComparer.Ordinal);
        task.NameSettings = task.NameSettings ?? new TestNameSettings();
        task.Reports = task.Reports ?? new ClashReportOptions();
        task.Schedule = task.Schedule ?? new CoordinationSchedule();
        task.Grouping = task.Grouping ?? new ClashGroupingOptions();
        task.ExclusionRules = task.ExclusionRules ?? new List<ExclusionRule>();
        task.DefaultHardTolerance = task.DefaultHardTolerance ?? LinearTolerance.FromMillimeters(0.02);
        task.SharedParameters = task.SharedParameters ?? new List<SharedParameterDefinition>();
        task.ParameterPropertyMap = task.ParameterPropertyMap ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        task.InvalidatedSteps = task.InvalidatedSteps ?? new List<string>();
        foreach (var test in task.Tests)
        {
            test.Tolerance = test.Tolerance ?? LinearTolerance.FromMillimeters(0.02);
            test.Warnings = test.Warnings ?? new List<string>();
            test.History = test.History ?? new List<ClashTestRevision>();
        }
    }
}
