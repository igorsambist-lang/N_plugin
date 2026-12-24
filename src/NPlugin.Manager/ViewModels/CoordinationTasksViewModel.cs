using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NPlugin.Core;
using NPlugin.Core.Coordination;
using NPlugin.Core.ClashAnalysis;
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
    public RelayCommand OpenReportsCommand { get; }
    public RelayCommand OpenLogCommand { get; }
    public RelayCommand OpenSummaryCommand { get; }
    public RelayCommand OpenWorkingNwfCommand { get; }
    public RelayCommand ScheduleCommand { get; }
    public RelayCommand DecisionsCommand { get; }
    public RelayCommand AnalysisCommand { get; }
    public RelayCommand RefreshCommand { get; }

    public CoordinationTasksViewModel(CoordinationTaskStore store = null, CoordinationRunService runService = null)
    {
        _store = store ?? CoordinationTaskStore.Default;
        _runService = runService ?? new CoordinationRunService(_store);
        CreateCommand = new RelayCommand(_ => OpenWizard(NewTask()));
        ContinueCommand = new RelayCommand(_ => OpenWizard(SelectedTask?.Task), _ => SelectedTask != null);
        CopyCommand = new RelayCommand(_ => { if (SelectedTask != null) { _store.Clone(SelectedTask.Task.TaskId); Refresh(); } }, _ => SelectedTask != null);
        DeleteCommand = new RelayCommand(row => ConfirmDelete(row as CoordinationTaskRowVm), row => row is CoordinationTaskRowVm);
        RunCommand = new RelayCommand(_ => QueueSelected(), _ => SelectedTask != null && !IsBusy);
        RetryCommand = new RelayCommand(_ => QueueSelected(), _ => SelectedTask != null && !IsBusy);
        QueueCommand = new RelayCommand(_ => QueueSelected(), _ => SelectedTask != null && !IsBusy);
        CancelCommand = new RelayCommand(_ => CancelSelected(), _ => SelectedTask != null);
        OpenFolderCommand = new RelayCommand(parameter => OpenFolder(parameter as CoordinationTaskRowVm), parameter => parameter is CoordinationTaskRowVm || SelectedTask != null);
        OpenReportsCommand = new RelayCommand(parameter => OpenFolder(parameter as CoordinationTaskRowVm, true), parameter => parameter is CoordinationTaskRowVm || SelectedTask != null);
        OpenLogCommand = new RelayCommand(_ => OpenLog(), _ => SelectedTask != null);
        OpenSummaryCommand = new RelayCommand(parameter => OpenSummary(parameter as CoordinationTaskRowVm), parameter => parameter is CoordinationTaskRowVm || SelectedTask != null);
        OpenWorkingNwfCommand = new RelayCommand(_ =>
        {
            var path = SelectedTask?.Task.WorkingNwfPath;
            if (File.Exists(path)) OpenPath(path);
            else Status = "Рабочий NWF ещё не создан.";
        }, _ => SelectedTask != null);
        ScheduleCommand = new RelayCommand(_ => OpenWizard(SelectedTask?.Task, 8), _ => SelectedTask != null);
        DecisionsCommand = new RelayCommand(_ => new Views.CoordinationDecisionWindow().ShowDialog());
        AnalysisCommand = new RelayCommand(_ => OpenAnalysis(), _ => SelectedTask != null && ClashAnalysisFeature.IsEnabled);
        RefreshCommand = new RelayCommand(_ => Refresh());
        Refresh();
    }

    public void RefreshProgress()
    {
        foreach (var task in _store.Load())
        {
            var row = Tasks.FirstOrDefault(item => item.Task.TaskId == task.TaskId);
            if (row != null && row.Task.UpdatedAtUtc != task.UpdatedAtUtc)
            {
                Refresh();
                return;
            }
        }
    }

    public void Refresh()
    {
        var selectedId = SelectedTask?.Task.TaskId;
        var expanded = Tasks.Where(row => row.IsExpanded).Select(row => row.Task.TaskId).ToHashSet();
        var updated = _store.Load();
        Tasks.Clear();
        foreach (var task in updated.OrderByDescending(task => task.UpdatedAtUtc))
        {
            if (!string.IsNullOrWhiteSpace(ProjectFilter) && task.ProjectId.IndexOf(ProjectFilter, StringComparison.OrdinalIgnoreCase) < 0) continue;
            if (!string.IsNullOrWhiteSpace(StateFilter) && CoordinationText.State(task.State) != StateFilter) continue;
            if (DateFrom.HasValue && task.CreatedAtUtc.ToLocalTime().Date < DateFrom.Value.Date) continue;
            if (DateTo.HasValue && task.CreatedAtUtc.ToLocalTime().Date > DateTo.Value.Date) continue;
            Tasks.Add(new CoordinationTaskRowVm(task) { IsExpanded = expanded.Contains(task.TaskId) });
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

    private void OpenAnalysis()
    {
        var task = SelectedTask == null ? null : _store.Get(SelectedTask.Task.TaskId);
        if (task == null) return;
        if (!ClashAnalysisFeature.IsEnabled)
        {
            Status = "Анализ коллизий отключён переменной NPLUGIN_CLASH_ANALYSIS.";
            return;
        }
        try { new Views.ClashAnalysisWindow(task, _store).ShowDialog(); }
        catch (Exception ex) { Status = "Не удалось открыть анализ коллизий: " + ex.Message; }
        Refresh();
    }

    private void OpenWizard(CoordinationTask task, int step = 0)
    {
        if (task == null) return;
        var current = _store.Get(task.TaskId);
        if (current?.State is CoordinationTaskState.Queued or CoordinationTaskState.Running or CoordinationTaskState.Cancelling)
        {
            Status = "Задача сейчас выполняется или стоит в очереди. Её ход виден в списке.";
            return;
        }
        var window = new Views.CoordinationWizardWindow(task, _store, _runService, step);
        window.ShowDialog();
        Refresh();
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
        var task = _store.Get(SelectedTask.Task.TaskId);
        if (task == null) return;
        if (task.State is CoordinationTaskState.Queued or CoordinationTaskState.Running or CoordinationTaskState.Cancelling)
        {
            Status = "Задача уже поставлена в очередь или выполняется.";
            return;
        }
        var item = new HeavyWorkItem
        {
            JobId = NewRunId(),
            UniqueKey = task.TaskId + ":manual:" + Guid.NewGuid().ToString("N"),
            Kind = "clash.run",
            ReadyAtUtc = DateTime.UtcNow,
            PayloadJson = _store.CreateImmutableSnapshot(task),
        };
        item.RunId = item.JobId;
        try
        {
            _queue.Enqueue(item, added =>
            {
                task.LastRunId = added.JobId;
                task.State = CoordinationTaskState.Queued;
                task.ProgressPercent = 0;
                task.LastError = "";
                task.ResultSummary = "";
                task.CurrentStage = "Ожидание фонового исполнителя";
                task.CurrentModelOrTest = "";
                _store.Save(task);
            });
            Status = "Задача поставлена в общую очередь.";
        }
        catch (Exception ex)
        {
            Status = "Не удалось записать состояние фоновой задачи. " + ex.Message;
        }
        Refresh();
    }

    private void CancelSelected()
    {
        var task = SelectedTask == null ? null : _store.Get(SelectedTask.Task.TaskId);
        if (task == null) return;
        if ((task.State is CoordinationTaskState.Queued or CoordinationTaskState.Scheduled) && _queue.Cancel(task.LastRunId))
        {
            task.State = CoordinationTaskState.Canceled;
            _store.Save(task);
            Status = "Задача снята с очереди.";
        }
        else if (CoordinationBackgroundWorker.Default.RequestCancel(task.TaskId))
            Status = "Остановка запрошена. Текущая операция Autodesk завершится на безопасной границе.";
        Refresh();
    }

    private void OpenFolder(CoordinationTaskRowVm row = null, bool reports = false)
    {
        var task = (row ?? SelectedTask)?.Task;
        if (task == null) return;
        if (reports && Directory.Exists(task.LastPublishedReportDirectory))
        {
            OpenPath(task.LastPublishedReportDirectory);
            return;
        }
        var runDirectory = FindRunDirectory(task);
        if (runDirectory != null)
        {
            var reportDirectory = Path.Combine(runDirectory, "Reports");
            if (!reports) OpenPath(runDirectory);
            else if (Directory.Exists(reportDirectory)) OpenPath(reportDirectory);
            else Status = "Для этого прогона файловые отчёты ещё не сформированы.";
            return;
        }
        var workspace = Path.Combine(CoordinationStorage.ServiceRoot(task), "_Workspace", task.TaskId);
        if (Directory.Exists(workspace)) { OpenPath(workspace); return; }
        Status = "Для этой задачи ещё нет сохранённой папки прогона.";
    }

    private void OpenSummary(CoordinationTaskRowVm row = null)
    {
        var task = (row ?? SelectedTask)?.Task;
        if (task == null) return;
        var runDirectory = FindRunDirectory(task);
        var summary = runDirectory == null ? "" : Path.Combine(runDirectory, "Summary.html");
        if (runDirectory != null && task.Reports?.Images == true)
        {
            var updated = Path.Combine(runDirectory, "Summary-images.html");
            if (File.Exists(updated)) summary = updated;
        }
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
        if (!string.IsNullOrWhiteSpace(task.LastRunId) && Directory.Exists(task.LastReportDirectory))
        {
            var markerPath = Path.Combine(task.LastReportDirectory, "run.json");
            if (File.Exists(markerPath))
            {
                try
                {
                    var identity = Json.Deserialize<CoordinationRunIdentity>(File.ReadAllText(markerPath));
                    if (identity?.TaskId == task.TaskId && identity.RunId == task.LastRunId) return task.LastReportDirectory;
                }
                catch (Exception ex) { Log.Warn("Cannot read run identity: " + ex.Message); }
            }
        }
        if (!string.IsNullOrWhiteSpace(task.LastRunId) && !string.IsNullOrWhiteSpace(task.ReportsRoot))
        {
            var serviceRun = Path.Combine(CoordinationStorage.ServiceRoot(task), "Runs", task.TaskId, task.LastRunId);
            if (File.Exists(Path.Combine(serviceRun, "run.json"))) return serviceRun;
        }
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
