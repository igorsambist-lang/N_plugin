using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NPlugin.Core;
using NPlugin.Core.Coordination;
using NPlugin.Manager.Services;
using NPlugin.UI.Infrastructure;

namespace NPlugin.Manager.ViewModels;

public static class CoordinationText
{
    public static string State(CoordinationTaskState state)
    {
        switch (state)
        {
            case CoordinationTaskState.Draft: return "Черновик";
            case CoordinationTaskState.Scheduled: return "Запланировано";
            case CoordinationTaskState.Queued: return "В очереди";
            case CoordinationTaskState.Running: return "Выполняется";
            case CoordinationTaskState.RequiresDecision: return "Требуется решение";
            case CoordinationTaskState.Cancelling: return "Отменяется";
            case CoordinationTaskState.Canceled: return "Отменено";
            case CoordinationTaskState.PartiallyCompleted: return "Частично выполнено";
            case CoordinationTaskState.Failed: return "Ошибка";
            case CoordinationTaskState.Completed: return "Завершено";
            default: return state.ToString();
        }
    }
}

public sealed class CoordinationTaskRowVm
{
    public CoordinationTask Task { get; }
    public bool IsExpanded { get; set; }
    public CoordinationTaskRowVm(CoordinationTask task) { Task = task; }
    public string ProjectId => Task.ProjectId;
    public string Name => Task.Name;
    public string Type => "Navisworks Manage";
    public string Template => Task.ExportTemplateId + " · v" + Task.ExportTemplateVersion;
    public string Status => CoordinationText.State(Task.State);
    public int Progress => Task.ProgressPercent;
    public string Stage => Task.CurrentStage;
    public string Current => Task.CurrentModelOrTest;
    public string Started => Task.StartedAtUtc?.ToLocalTime().ToString("dd.MM.yyyy HH:mm") ?? "—";
    public string Duration => Task.StartedAtUtc.HasValue ? ((Task.FinishedAtUtc ?? DateTime.UtcNow) - Task.StartedAtUtc.Value).ToString(@"hh\:mm\:ss") : "—";
    public string NextRun
    {
        get
        {
            try
            {
                var next = CoordinationScheduleCalculator.NextRuns(Task.Schedule, DateTime.UtcNow, 1).FirstOrDefault();
                return next == default ? "—" : next.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
            }
            catch { return "—"; }
        }
    }
    public string Result => string.IsNullOrWhiteSpace(Task.LastError) ? Task.ResultSummary : Task.LastError;
}

public sealed class CoordinationTasksViewModel : ViewModelBase
{
    private readonly CoordinationTaskStore _store;
    private readonly CoordinationRunService _runService;
    private readonly HeavyWorkQueue _queue = HeavyWorkQueue.Default;
    private CoordinationTaskRowVm _selectedTask;
    private string _projectFilter = "";
    private string _stateFilter = "";
    private DateTime? _dateFrom;
    private DateTime? _dateTo;
    private string _status = "Мастер и история доступны без запуска Autodesk.";
    private bool _isBusy;
    private CancellationTokenSource _cancellation;

    public ObservableCollection<CoordinationTaskRowVm> Tasks { get; } = new ObservableCollection<CoordinationTaskRowVm>();
    public ObservableCollection<string> StateFilters { get; } = new ObservableCollection<string>(new[] { "", "Черновик", "Запланировано", "В очереди", "Выполняется", "Требуется решение", "Ошибка", "Завершено" });

    public CoordinationTaskRowVm SelectedTask { get => _selectedTask; set => SetProperty(ref _selectedTask, value); }
    public string ProjectFilter { get => _projectFilter; set { if (SetProperty(ref _projectFilter, value)) Refresh(); } }
    public string StateFilter { get => _stateFilter; set { if (SetProperty(ref _stateFilter, value)) Refresh(); } }
    public DateTime? DateFrom { get => _dateFrom; set { if (SetProperty(ref _dateFrom, value)) Refresh(); } }
    public DateTime? DateTo { get => _dateTo; set { if (SetProperty(ref _dateTo, value)) Refresh(); } }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public bool IsBusy { get => _isBusy; private set => SetProperty(ref _isBusy, value); }

    public RelayCommand CreateCommand { get; }
    public RelayCommand ContinueCommand { get; }
    public RelayCommand CopyCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand RunCommand { get; }
    public RelayCommand QueueCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand RetryCommand { get; }
    public RelayCommand OpenFolderCommand { get; }
    public RelayCommand OpenLogCommand { get; }
    public RelayCommand OpenSummaryCommand { get; }
    public RelayCommand ScheduleCommand { get; }
    public RelayCommand DecisionsCommand { get; }
    public RelayCommand RefreshCommand { get; }

    public CoordinationTasksViewModel(CoordinationTaskStore store = null, CoordinationRunService runService = null)
    {
        _store = store ?? CoordinationTaskStore.Default;
        _runService = runService ?? new CoordinationRunService(_store);
        CreateCommand = new RelayCommand(_ => OpenWizard(NewTask()));
        ContinueCommand = new RelayCommand(_ => OpenWizard(SelectedTask?.Task), _ => SelectedTask != null);
        CopyCommand = new RelayCommand(_ => { if (SelectedTask != null) { _store.Clone(SelectedTask.Task.TaskId); Refresh(); } }, _ => SelectedTask != null);
        DeleteCommand = new RelayCommand(row => ConfirmDelete(row as CoordinationTaskRowVm), row => row is CoordinationTaskRowVm);
        RunCommand = new RelayCommand(async _ => await RunSelectedAsync(), _ => SelectedTask != null && !IsBusy);
        RetryCommand = new RelayCommand(async _ => await RunSelectedAsync(), _ => SelectedTask != null && !IsBusy);
        QueueCommand = new RelayCommand(_ => QueueSelected(), _ => SelectedTask != null && !IsBusy);
        CancelCommand = new RelayCommand(_ => CancelSelected(), _ => SelectedTask != null);
        OpenFolderCommand = new RelayCommand(_ => OpenFolder(), _ => SelectedTask != null);
        OpenLogCommand = new RelayCommand(_ => OpenLog(), _ => SelectedTask != null);
        OpenSummaryCommand = new RelayCommand(_ => OpenSummary(), _ => SelectedTask != null);
        ScheduleCommand = new RelayCommand(_ => OpenWizard(SelectedTask?.Task, 8), _ => SelectedTask != null);
        DecisionsCommand = new RelayCommand(_ => new Views.CoordinationDecisionWindow().ShowDialog());
        RefreshCommand = new RelayCommand(_ => Refresh());
        Refresh();
    }

    public void Refresh()
    {
        var selectedId = SelectedTask?.Task.TaskId;
        Tasks.Clear();
        foreach (var task in _store.Load().OrderByDescending(task => task.UpdatedAtUtc))
        {
            if (!string.IsNullOrWhiteSpace(ProjectFilter) && task.ProjectId.IndexOf(ProjectFilter, StringComparison.OrdinalIgnoreCase) < 0) continue;
            if (!string.IsNullOrWhiteSpace(StateFilter) && CoordinationText.State(task.State) != StateFilter) continue;
            if (DateFrom.HasValue && task.CreatedAtUtc.ToLocalTime().Date < DateFrom.Value.Date) continue;
            if (DateTo.HasValue && task.CreatedAtUtc.ToLocalTime().Date > DateTo.Value.Date) continue;
            Tasks.Add(new CoordinationTaskRowVm(task));
        }
        SelectedTask = Tasks.FirstOrDefault(row => row.Task.TaskId == selectedId) ?? Tasks.FirstOrDefault();
    }

    private CoordinationTask NewTask()
    {
        return new CoordinationTask
        {
            ProjectId = "Объект01",
            ReportsRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "NPlugin", "Clashes"),
            NavisworksVersion = new NavisworksDetector().DetectManage().LastOrDefault()?.Version ?? "",
        };
    }

    private void OpenWizard(CoordinationTask task, int step = 0)
    {
        if (task == null) return;
        var window = new Views.CoordinationWizardWindow(task, _store, _runService, step);
        window.ShowDialog();
        Refresh();
    }

    private async Task RunSelectedAsync()
    {
        if (SelectedTask == null || IsBusy) return;
        IsBusy = true;
        _cancellation = new CancellationTokenSource();
        Status = "Задача выполняется. Можно подготовить другую задачу.";
        try
        {
            var response = await _runService.RunAsync(SelectedTask.Task, _cancellation.Token);
            Status = "Завершено: " + response.WorkingNwfPath;
        }
        catch (OperationCanceledException) { Status = "Задача отменена."; }
        catch (Exception ex) { Status = "Ошибка: " + ex.Message; }
        finally
        {
            _cancellation?.Dispose();
            _cancellation = null;
            IsBusy = false;
            Refresh();
        }
    }

    private void ConfirmDelete(CoordinationTaskRowVm row)
    {
        if (row == null) return;
        SelectedTask = row;
        if (System.Windows.MessageBox.Show("Удалить задачу «" + row.Name + "»? История прогонов будет сохранена.",
                "Удаление задачи", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning) == System.Windows.MessageBoxResult.Yes)
            DeleteTask(row);
    }

    public bool DeleteTask(CoordinationTaskRowVm row)
    {
        if (row == null) return false;
        if (row.Task.State == CoordinationTaskState.Running || row.Task.State == CoordinationTaskState.Cancelling ||
            row.Task.State == CoordinationTaskState.Queued)
        {
            Status = "Сначала остановите выполнение или снимите задачу с очереди.";
            return false;
        }
        _store.Delete(row.Task.TaskId);
        Status = "Задача «" + row.Task.Name + "» удалена. История прогонов сохранена.";
        Refresh();
        return true;
    }

    private void QueueSelected()
    {
        if (SelectedTask == null) return;
        var task = SelectedTask.Task;
        var item = new HeavyWorkItem
        {
            JobId = NewRunId(),
            UniqueKey = task.TaskId + ":manual:" + Guid.NewGuid().ToString("N"),
            Kind = "clash.run",
            ReadyAtUtc = DateTime.UtcNow,
            PayloadJson = _store.CreateImmutableSnapshot(task),
        };
        item.RunId = item.JobId;
        _queue.Enqueue(item);
        task.LastRunId = item.JobId;
        task.State = CoordinationTaskState.Queued;
        _store.Save(task);
        Status = "Задача поставлена в общую очередь.";
        Refresh();
    }

    private void CancelSelected()
    {
        var task = SelectedTask?.Task;
        if (task == null) return;
        if (task.State == CoordinationTaskState.Queued && _queue.Cancel(task.LastRunId))
        {
            task.State = CoordinationTaskState.Canceled;
            _store.Save(task);
        }
        else if (task.State == CoordinationTaskState.Running)
        {
            task.State = CoordinationTaskState.Cancelling;
            _store.Save(task);
            _cancellation?.Cancel();
            CoordinationBackgroundWorker.Default.RequestCancel(task.TaskId);
        }
        Refresh();
    }

    private void OpenFolder()
    {
        var task = SelectedTask.Task;
        var runDirectory = FindRunDirectory(task);
        if (runDirectory != null) { OpenPath(runDirectory); return; }
        var workspace = Path.Combine(task.ReportsRoot, "_Workspace", task.TaskId);
        if (Directory.Exists(workspace)) { OpenPath(workspace); return; }
        Status = "Для этой задачи ещё нет сохранённой папки прогона.";
    }

    private void OpenSummary()
    {
        var runDirectory = FindRunDirectory(SelectedTask.Task);
        var summary = runDirectory == null ? "" : Path.Combine(runDirectory, "Summary.html");
        if (!string.IsNullOrWhiteSpace(summary) && File.Exists(summary)) { OpenPath(summary); return; }
        Status = "Сводка для выбранной задачи и RunId ещё не создана.";
    }

    private void OpenLog()
    {
        var runDirectory = FindRunDirectory(SelectedTask.Task);
        if (runDirectory == null) { Status = "Журнал выбранного прогона ещё не создан."; return; }
        var errorLog = Path.Combine(runDirectory, "runner.stderr.log");
        var outputLog = Path.Combine(runDirectory, "runner.stdout.log");
        if (File.Exists(errorLog) && new FileInfo(errorLog).Length > 0) { OpenPath(errorLog); return; }
        if (File.Exists(outputLog)) { OpenPath(outputLog); return; }
        OpenPath(runDirectory);
    }

    private static string FindRunDirectory(CoordinationTask task)
    {
        var root = Path.Combine(task.ReportsRoot, task.ProjectId);
        if (!Directory.Exists(root)) return null;
        if (!string.IsNullOrWhiteSpace(task.LastRunId))
        {
            var exact = Directory.GetDirectories(root, "*" + task.LastRunId, SearchOption.AllDirectories)
                .OrderByDescending(Directory.GetLastWriteTimeUtc).FirstOrDefault();
            if (exact != null) return exact;
        }
        foreach (var marker in Directory.GetFiles(root, "run.json", SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc))
        {
            try
            {
                var identity = Json.Deserialize<CoordinationRunIdentity>(File.ReadAllText(marker));
                if (identity?.TaskId == task.TaskId) return Path.GetDirectoryName(marker);
            }
            catch (Exception ex) { Log.Warn("Cannot read run identity: " + ex.Message); }
        }
        return null;
    }

    private sealed class CoordinationRunIdentity
    {
        public string TaskId { get; set; }
        public string RunId { get; set; }
    }

    private void OpenPath(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch (Exception ex) { Status = "Не удалось открыть артефакт: " + ex.Message; }
    }

    private static string NewRunId() => "R" + DateTime.UtcNow.ToString("yyyyMMddHHmmss") + Guid.NewGuid().ToString("N").Substring(0, 6);
}
