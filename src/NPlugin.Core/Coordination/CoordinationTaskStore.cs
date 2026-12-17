using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace NPlugin.Core.Coordination;

public sealed class CoordinationTaskStore
{
    private readonly string _path;
    private readonly object _gate = new object();

    public static CoordinationTaskStore Default { get; } = new CoordinationTaskStore(Paths.CoordinationTasksPath);

    public CoordinationTaskStore(string path)
    {
        _path = path ?? throw new ArgumentNullException(nameof(path));
    }

    public List<CoordinationTask> Load()
    {
        lock (_gate)
        {
            if (!File.Exists(_path)) return new List<CoordinationTask>();
            var tasks = Json.Deserialize<List<CoordinationTask>>(File.ReadAllText(_path)) ?? new List<CoordinationTask>();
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
            var tasks = Load();
            var index = tasks.FindIndex(item => item.TaskId == task.TaskId);
            if (index >= 0) tasks[index] = task;
            else tasks.Add(task);
            Directory.CreateDirectory(Path.GetDirectoryName(_path));
            var temporary = _path + ".tmp";
            File.WriteAllText(temporary, Json.Serialize(tasks));
            if (File.Exists(_path)) File.Replace(temporary, _path, null);
            else File.Move(temporary, _path);
        }
    }

    public void Delete(string taskId)
    {
        lock (_gate)
        {
            var tasks = Load();
            if (tasks.RemoveAll(task => task.TaskId == taskId) == 0) return;
            Directory.CreateDirectory(Path.GetDirectoryName(_path));
            var temporary = _path + ".tmp";
            File.WriteAllText(temporary, Json.Serialize(tasks));
            if (File.Exists(_path)) File.Replace(temporary, _path, null);
            else File.Move(temporary, _path);
        }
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
        task.Cells = task.Cells ?? new List<MatrixCell>();
        task.Tests = task.Tests ?? new List<PlannedClashTest>();
        task.ExcludedRuleKeys = task.ExcludedRuleKeys ?? new HashSet<string>(StringComparer.Ordinal);
        task.NameSettings = task.NameSettings ?? new TestNameSettings();
        task.Schedule = task.Schedule ?? new CoordinationSchedule();
        task.Grouping = task.Grouping ?? new ClashGroupingOptions();
        task.ExclusionRules = task.ExclusionRules ?? new List<ExclusionRule>();
        task.DefaultHardTolerance = task.DefaultHardTolerance ?? LinearTolerance.FromMillimeters(0.02);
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
