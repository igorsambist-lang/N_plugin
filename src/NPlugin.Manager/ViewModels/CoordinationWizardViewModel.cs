using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using NPlugin.Core;
using NPlugin.Core.Coordination;
using NPlugin.Manager.Services;
using NPlugin.UI.Infrastructure;
using NPlugin.UI.ViewModels;
using NPlugin.UI.Services;

namespace NPlugin.Manager.ViewModels;

public sealed class MatrixModeOption
{
    public MatrixMode Mode { get; set; }
    public string Name { get; set; }
    public override string ToString() => Name;
}

public sealed class AnalysisCategoryVm
{
    public string ModelId { get; set; } = "";
    public string Category { get; set; } = "";
    public int Count { get; set; }
    public string Examples { get; set; } = "";
    public string Known { get; set; } = "";
}

public sealed class CoordinationWizardViewModel : ViewModelBase
{
    private readonly CoordinationTaskStore _store;
    private readonly CoordinationRunService _runService;
    private readonly DesktopExportTemplateProvider _templateProvider;
    private ExportTemplateDescriptor _selectedTemplate;
    private NavisworksInstallation _selectedNavisworks;
    private MatrixModeOption _selectedMatrixMode;
    private CoordinationModel _selectedModel;
    private PlannedClashTest _selectedTest;
    private string _status = "Черновик сохраняется при переходе между шагами.";
    private string _toleranceChoice;
    private string _customTolerance = "0,02";
    private bool _mergeSections;
    private bool _isBusy;
    private CancellationTokenSource _cancellation;
    private string _scheduleMode;
    private DateTime? _scheduleDate;
    private string _scheduleTime = "03:00";
    private string _analysisSummary = "Анализ NWC ещё не выполнялся.";

    public CoordinationTask Task { get; }
    public CoordinationExclusionsViewModel ExclusionsEditor { get; }
    public CoordinationGroupingViewModel GroupingEditor { get; }
    public ObservableCollection<ExportTemplateDescriptor> Templates { get; }
    public ObservableCollection<NavisworksInstallation> NavisworksVersions { get; }
    public ObservableCollection<MatrixModeOption> MatrixModes { get; }
    public ObservableCollection<CoordinationModel> Models { get; } = new ObservableCollection<CoordinationModel>();
    public ObservableCollection<ClashSide> Rows { get; } = new ObservableCollection<ClashSide>();
    public ObservableCollection<PlannedClashTest> Tests { get; } = new ObservableCollection<PlannedClashTest>();
    public ObservableCollection<AnalysisCategoryVm> AnalysisCategories { get; } = new ObservableCollection<AnalysisCategoryVm>();
    public List<string> ScheduleModes { get; } = new List<string> { "Now", "Once", "Recurring" };
    public List<string> ToleranceChoices { get; } = new List<string> { "0,02 мм", "20 мм (0,02 м)", "Своё значение" };

    public string ProjectId { get => Task.ProjectId; set { Task.ProjectId = value; OnPropertyChanged(); } }
    public string Name { get => Task.Name; set { Task.Name = value; OnPropertyChanged(); } }
    public string ReportsRoot { get => Task.ReportsRoot; set { Task.ReportsRoot = value; OnPropertyChanged(); } }
    public string WorkingNwfPath { get => Task.WorkingNwfPath; set { Task.WorkingNwfPath = value; OnPropertyChanged(); } }
    public string NwdPath { get => Task.NwdPath; set { Task.NwdPath = value; Task.NwdPathIsCustom = true; OnPropertyChanged(); } }
    public bool PublishNwd { get => Task.PublishNwd; set { Task.PublishNwd = value; OnPropertyChanged(); } }
    public bool UseVerifiedNwcSet { get => Task.UseVerifiedNwcSet; set { Task.UseVerifiedNwcSet = value; OnPropertyChanged(); OnPropertyChanged(nameof(FreshExport)); } }
    public bool FreshExport { get => !UseVerifiedNwcSet; set => UseVerifiedNwcSet = !value; }
    public bool AllowPartialRun { get => Task.AllowPartialRun; set { Task.AllowPartialRun = value; OnPropertyChanged(); } }
    public bool IncludeWholeModelDuplicates { get => Task.IncludeWholeModelDuplicates; set { Task.IncludeWholeModelDuplicates = value; OnPropertyChanged(); } }
    public bool ApproveVersion { get => Task.ApprovedExportTemplateVersion == Task.ExportTemplateVersion; set { Task.ApprovedExportTemplateVersion = value ? Task.ExportTemplateVersion : (int?)null; OnPropertyChanged(); } }
    public bool MergeSections
    {
        get => _mergeSections;
        set
        {
            if (SetProperty(ref _mergeSections, value)) PrepareMatrix();
        }
    }
    public string CustomTolerance { get => _customTolerance; set => SetProperty(ref _customTolerance, value); }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public string AnalysisSummary { get => _analysisSummary; private set => SetProperty(ref _analysisSummary, value); }
    public bool IsBusy { get => _isBusy; private set => SetProperty(ref _isBusy, value); }
    public string ScheduleMode { get => _scheduleMode; set { if (SetProperty(ref _scheduleMode, value)) Task.Schedule.Mode = value; } }
    public DateTime? ScheduleDate { get => _scheduleDate; set => SetProperty(ref _scheduleDate, value); }
    public string ScheduleTime { get => _scheduleTime; set => SetProperty(ref _scheduleTime, value); }
    public string DnParameterGuid { get; set; } = "";
    public bool EnableSmallPipesPreset { get; set; }
    public bool GroupingEnabled { get => Task.GroupingEnabled; set { Task.GroupingEnabled = value; OnPropertyChanged(); } }
    public bool PreserveGroups { get => Task.Grouping.PreserveExistingGroups; set { Task.Grouping.PreserveExistingGroups = value; if (!value) Task.Grouping.AppendExistingGroups = false; OnPropertyChanged(); } }
    public bool AppendGroups { get => Task.Grouping.AppendExistingGroups; set { Task.Grouping.AppendExistingGroups = value; OnPropertyChanged(); } }
    public bool CollectOther { get => Task.Grouping.CollectOther; set { Task.Grouping.CollectOther = value; OnPropertyChanged(); } }
    public bool IncludeNew { get => Task.Grouping.IncludedStatuses.Contains(NativeClashStatus.New); set => SetStatus(NativeClashStatus.New, value); }
    public bool IncludeActive { get => Task.Grouping.IncludedStatuses.Contains(NativeClashStatus.Active); set => SetStatus(NativeClashStatus.Active, value); }
    public bool IncludeReviewed { get => Task.Grouping.IncludedStatuses.Contains(NativeClashStatus.Reviewed); set => SetStatus(NativeClashStatus.Reviewed, value); }
    public bool IncludeApproved { get => Task.Grouping.IncludedStatuses.Contains(NativeClashStatus.Approved); set => SetStatus(NativeClashStatus.Approved, value); }
    public bool IncludeResolved { get => Task.Grouping.IncludedStatuses.Contains(NativeClashStatus.Resolved); set => SetStatus(NativeClashStatus.Resolved, value); }
    public GroupingCriterionKind[] GroupingKinds { get; } = new[]
    {
        GroupingCriterionKind.System, GroupingCriterionKind.Model, GroupingCriterionKind.Section,
        GroupingCriterionKind.Category, GroupingCriterionKind.Level, GroupingCriterionKind.CommonElement,
    };
    public GroupingCriterionKind PrimaryGroupingKind
    {
        get => Task.Grouping.Criteria.FirstOrDefault()?.Kind ?? GroupingCriterionKind.System;
        set
        {
            if (PrimaryGroupingKind == value) return;
            var criterion = new GroupingCriterion { CriterionId = value.ToString().ToLowerInvariant(), Kind = value };
            if (Task.Grouping.Criteria.Count == 0) Task.Grouping.Criteria.Add(criterion);
            else Task.Grouping.Criteria[0] = criterion;
            OnPropertyChanged();
        }
    }

    public ExportTemplateDescriptor SelectedTemplate
    {
        get => _selectedTemplate;
        set
        {
            if (!SetProperty(ref _selectedTemplate, value) || value == null) return;
            var previousModels = Task.ExportTemplateId == value.Id ? Task.Models : new List<CoordinationModel>();
            Task.ExportTemplateId = value.Id;
            Task.ExportTemplateVersion = value.Version;
            Task.ApprovedExportTemplateVersion = null;
            Task.Models = Json.Deserialize<List<CoordinationModel>>(Json.Serialize(value.Models));
            foreach (var model in Task.Models)
            {
                var previous = previousModels.FirstOrDefault(item => item.ModelId == model.ModelId &&
                    item.RepresentationId == model.RepresentationId);
                if (previous == null) continue;
                model.SectionCode = previous.SectionCode;
                model.Selected = previous.Selected;
            }
            Task.InvalidatedSteps = new List<string> { "Версия и модели", "Состав матрицы", "Матрица", "Проверки", "Исключения", "Группировка", "Отчёты и файлы", "Расписание и запуск" };
            RefreshModels();
            OnPropertyChanged(nameof(ApproveVersion));
            EditTemplateCommand?.RaiseCanExecuteChanged();
            DeleteTemplateCommand?.RaiseCanExecuteChanged();
        }
    }

    public NavisworksInstallation SelectedNavisworks
    {
        get => _selectedNavisworks;
        set { if (SetProperty(ref _selectedNavisworks, value) && value != null) Task.NavisworksVersion = value.Version; }
    }

    public MatrixModeOption SelectedMatrixMode
    {
        get => _selectedMatrixMode;
        set
        {
            if (!SetProperty(ref _selectedMatrixMode, value) || value == null) return;
            Task.MatrixMode = value.Mode;
            Task.InvalidatedSteps = new List<string> { "Матрица", "Проверки", "Исключения", "Группировка", "Расписание и запуск" };
            OnPropertyChanged(nameof(IsDetailedMatrix));
            OnPropertyChanged(nameof(MatrixWorkflowHint));
        }
    }

    public bool IsDetailedMatrix => Task.MatrixMode != MatrixMode.ModelOrSection;
    public string MatrixWorkflowHint => IsDetailedMatrix
        ? "Для категорий и значений параметров состав определяется обязательным анализом реальных NWC."
        : "Строки формируются из наименований разделов моделей. Анализ NWC для этой матрицы не выполняется.";

    public CoordinationModel SelectedModel { get => _selectedModel; set => SetProperty(ref _selectedModel, value); }
    public PlannedClashTest SelectedTest { get => _selectedTest; set => SetProperty(ref _selectedTest, value); }

    public string ToleranceChoice
    {
        get => _toleranceChoice;
        set
        {
            if (!SetProperty(ref _toleranceChoice, value)) return;
            if (string.IsNullOrWhiteSpace(value) || value == "Своё значение") return;
            UpdateHardTolerance(LinearTolerance.FromMillimeters(value == "20 мм (0,02 м)" ? 20 : 0.02));
        }
    }

    public string PreflightSummary
    {
        get
        {
            var forecast = ClashMatrixGenerator.Forecast(Task);
            var errors = ClashMatrixGenerator.ValidateBeforeRun(Task);
            var lines = new List<string>
            {
                $"Объект: {ProjectId}; шаблон: {Task.ExportTemplateId} v{Task.ExportTemplateVersion}; Manage: {Task.NavisworksVersion}",
                $"Моделей: {Task.Models.Count(model => model.Selected)}; проверок: {forecast.Total}; активных: {forecast.Active}; заморожено: {forecast.Frozen}; исключено правил: {Task.ExcludedRuleKeys.Count}",
                $"NWF: {Task.WorkingNwfPath}; NWD: {(Task.PublishNwd ? "да" : "нет")}; папка: {Task.ReportsRoot}",
            };
            lines.AddRange(forecast.Warnings);
            lines.AddRange(errors);
            if (Task.InvalidatedSteps.Count > 0) lines.Add("Требуют пересмотра: " + string.Join(", ", Task.InvalidatedSteps.Distinct()));
            return string.Join(Environment.NewLine, lines);
        }
    }

    public string NextRunsText
    {
        get
        {
            try
            {
                CaptureSchedule();
                var runs = CoordinationScheduleCalculator.NextRuns(Task.Schedule, DateTime.UtcNow);
                return runs.Count == 0 ? "Ближайших запусков нет." : string.Join(Environment.NewLine, runs.Select(run => run.ToLocalTime().ToString("dd.MM.yyyy HH:mm") + " · " + Task.Schedule.TimeZoneId));
            }
            catch (Exception ex) { return ex.Message; }
        }
    }

    public RelayCommand CreateRowsCommand { get; }
    public RelayCommand GenerateTestsCommand { get; }
    public RelayCommand FreezeTestCommand { get; }
    public RelayCommand ExcludeTestCommand { get; }
    public RelayCommand AnalyzeCommand { get; }
    public RelayCommand VerifyNwcCommand { get; }
    public RelayCommand RunCommand { get; }
    public RelayCommand QueueCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand SaveCommand { get; }
    public RelayCommand ImportTemplatesCommand { get; }
    public RelayCommand NewTemplateCommand { get; }
    public RelayCommand EditTemplateCommand { get; }
    public RelayCommand DeleteTemplateCommand { get; }

    public event Action ExportOptionsRequested;
    public event Action MatrixChanged;
    public event Action ModelSectionsRequired;
    public event Action EditTemplateRequested;

    public CoordinationWizardViewModel(CoordinationTask task, CoordinationTaskStore store, CoordinationRunService runService)
    {
        Task = task ?? throw new ArgumentNullException(nameof(task));
        ExclusionsEditor = new CoordinationExclusionsViewModel(task);
        GroupingEditor = new CoordinationGroupingViewModel(task);
        var smallPipes = Task.ExclusionRules.FirstOrDefault(rule => rule.RuleId == "small-pipes");
        EnableSmallPipesPreset = smallPipes?.IsEnabled == true;
        DnParameterGuid = smallPipes?.Root?.Condition?.ParameterGuid ?? "";
        _store = store ?? CoordinationTaskStore.Default;
        _runService = runService ?? new CoordinationRunService(_store);
        _templateProvider = new DesktopExportTemplateProvider();
        Templates = new ObservableCollection<ExportTemplateDescriptor>(_templateProvider.GetTemplates());
        NavisworksVersions = new ObservableCollection<NavisworksInstallation>(new NavisworksDetector().DetectManage());
        MatrixModes = new ObservableCollection<MatrixModeOption>(new[]
        {
            new MatrixModeOption { Mode = MatrixMode.ModelOrSection, Name = "Модель / раздел" },
            new MatrixModeOption { Mode = MatrixMode.ModelCategory, Name = "Модель × категория" },
            new MatrixModeOption { Mode = MatrixMode.ModelParameter, Name = "Модель × значение параметра" },
        });
        _selectedTemplate = Templates.FirstOrDefault(template => template.Id == Task.ExportTemplateId && template.Version == Task.ExportTemplateVersion);
        _selectedNavisworks = NavisworksVersions.FirstOrDefault(version => version.Version == Task.NavisworksVersion);
        _selectedMatrixMode = MatrixModes.FirstOrDefault(mode => mode.Mode == Task.MatrixMode);
        _mergeSections = Task.Rows.Any(row => row.IsSectionMerge);
        foreach (var model in Task.Models.Where(model => string.IsNullOrWhiteSpace(model.SectionCode)))
            model.SectionCode = DesktopExportTemplateProvider.SectionFromName(model.DisplayName);
        _scheduleMode = Task.Schedule.Mode;
        _scheduleDate = Task.Schedule.StartAt?.Date ?? DateTime.Today.AddDays(1);
        _scheduleTime = Task.Schedule.StartAt?.ToString("HH:mm") ?? "03:00";
        if (Task.ToleranceChoiceConfirmed) _toleranceChoice = Task.DefaultHardTolerance.ToMillimeters() == 20 ? "20 мм (0,02 м)" : "0,02 мм";
        RefreshModels();
        CreateRowsCommand = new RelayCommand(_ => CreateRows());
        GenerateTestsCommand = new RelayCommand(_ => GenerateTests());
        FreezeTestCommand = new RelayCommand(_ => FreezeTest(), _ => SelectedTest != null);
        ExcludeTestCommand = new RelayCommand(_ => ExcludeTest(), _ => SelectedTest != null);
        AnalyzeCommand = new RelayCommand(async _ => await AnalyzeAsync(), _ => !IsBusy);
        VerifyNwcCommand = new RelayCommand(_ => VerifyNwcSet());
        RunCommand = new RelayCommand(async _ => await RunAsync(), _ => !IsBusy);
        QueueCommand = new RelayCommand(_ => Queue(), _ => !IsBusy);
        CancelCommand = new RelayCommand(_ => CancelOperation(), _ => IsBusy);
        SaveCommand = new RelayCommand(_ => Save());
        ImportTemplatesCommand = new RelayCommand(_ => ImportTemplates());
        NewTemplateCommand = new RelayCommand(_ => NewTemplate());
        EditTemplateCommand = new RelayCommand(_ => EditTemplateRequested?.Invoke(), _ => SelectedTemplate?.LocalProject != null);
        DeleteTemplateCommand = new RelayCommand(_ => DeleteTemplate(), _ => SelectedTemplate?.LocalProject != null);
    }

    public void ReloadTemplates(string selectId = null)
    {
        var id = selectId ?? SelectedTemplate?.Id;
        Templates.Clear();
        foreach (var template in _templateProvider.GetTemplates()) Templates.Add(template);
        SelectedTemplate = Templates.FirstOrDefault(template => template.Id == id) ?? Templates.FirstOrDefault();
    }

    private void ImportTemplates()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Шаблоны N Plugin / Future (*.json)|*.json" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var imported = ModelExportTemplateStore.ReadImport(dialog.FileName);
            ModelExportTemplateStore.Default.Merge(imported);
            ReloadTemplates(imported.Projects.FirstOrDefault()?.Id);
            Status = $"Импортировано объектов: {imported.Projects.Count}. Они доступны в «Экспорте моделей» и «Задачах».";
        }
        catch (Exception ex) { Status = "Ошибка импорта: " + ex.Message; }
    }

    private void NewTemplate()
    {
        var project = new ModelExportProjectSettings
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = "Новый объект",
            RevitVersion = Task.Models.Select(model => model.RevitVersion).FirstOrDefault(version => !string.IsNullOrWhiteSpace(version)) ?? "2025",
            OutputDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "NPlugin", "Exports"),
        };
        ModelExportTemplateStore.Default.Merge(new ModelExportSettings { Projects = new List<ModelExportProjectSettings> { project } });
        ReloadTemplates(project.Id);
        Status = "Объект создан. Нажмите «Модели объекта», чтобы привязать RVT или Revit Server.";
        EditTemplateRequested?.Invoke();
    }

    private void DeleteTemplate()
    {
        if (SelectedTemplate?.LocalProject == null) return;
        if (System.Windows.MessageBox.Show("Удалить объект «" + SelectedTemplate.Name + "» и привязку моделей?", "Удаление объекта",
                System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning) != System.Windows.MessageBoxResult.Yes) return;
        if (!ModelExportTemplateStore.Default.Remove(SelectedTemplate.Id))
        {
            Status = "Этот объект находится в каталоге или расписании и не удаляется из общего редактора.";
            return;
        }
        Task.ExportTemplateId = "";
        Task.Models.Clear();
        Task.Rows.Clear();
        Task.Tests.Clear();
        ReloadTemplates();
        Status = "Объект удалён.";
    }

    public void OpenExportOptions() => ExportOptionsRequested?.Invoke();

    public void Save()
    {
        if (ToleranceChoice == "Своё значение")
            UpdateHardTolerance(LinearTolerance.Parse(CustomTolerance, LengthUnit.Millimeters));
        Task.Name = Name;
        Task.ProjectId = ProjectId;
        CaptureSchedule();
        ExclusionsEditor.Save();
        GroupingEditor.Save();
        var smallPipes = Task.ExclusionRules.FirstOrDefault(rule => rule.RuleId == "small-pipes");
        if (EnableSmallPipesPreset)
        {
            var parameterGuid = Guid.TryParse(DnParameterGuid, out var guid) ? guid.ToString() : DnParameterGuid?.Trim();
            CaptureSmallPipesPreset(parameterGuid ?? "");
        }
        else if (smallPipes != null) smallPipes.IsEnabled = false;
        if (GroupingEnabled && Task.Grouping.Criteria.Count == 0)
            Task.Grouping.Criteria.Add(new GroupingCriterion { CriterionId = "system", Kind = GroupingCriterionKind.System });
        _store.Save(Task);
        Status = "Черновик сохранён: " + DateTime.Now.ToString("HH:mm:ss");
        OnPropertyChanged(nameof(PreflightSummary));
        OnPropertyChanged(nameof(NextRunsText));
    }

    private void RefreshModels()
    {
        Models.Clear();
        foreach (var model in Task.Models) Models.Add(model);
        SelectedModel = Models.FirstOrDefault();
        Rows.Clear();
        foreach (var row in Task.Rows) Rows.Add(row);
        Tests.Clear();
        foreach (var test in Task.Tests) Tests.Add(test);
        GroupingEditor.RefreshTests();
        MatrixChanged?.Invoke();
        OnPropertyChanged(nameof(PreflightSummary));
    }

    public bool ValidateModelSections(bool showModels = true)
    {
        foreach (var model in Task.Models)
            model.SectionCode = model.SectionCode?.Trim() ?? "";
        var message = ClashMatrixGenerator.MissingModelSections(Task.Models);
        if (message.Length == 0) return true;
        Status = message;
        if (showModels)
        {
            MatrixChanged?.Invoke();
            ModelSectionsRequired?.Invoke();
        }
        return false;
    }

    public void PrepareMatrix()
    {
        if (ValidateModelSections(false) && Task.MatrixMode == MatrixMode.ModelOrSection)
            UpdateModelRows();
        MatrixChanged?.Invoke();
    }

    private void UpdateModelRows()
    {
        var rows = ClashMatrixGenerator.CreateDefaultRows(Task.Models, MergeSections);
        if (rows.Count == Task.Rows.Count &&
            rows.All(row => Task.Rows.Any(existing => ClashMatrixGenerator.SameModelSide(existing, row)))) return;

        var previous = Task.Rows.GroupBy(row => row.RowId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        foreach (var row in rows)
            if (previous.TryGetValue(row.RowId, out var existing))
                row.Order = existing.Order;
        Task.Rows = rows;
        RefreshModels();
    }

    private void CreateRows()
    {
        if (!ValidateModelSections()) return;
        if (Task.MatrixMode == MatrixMode.ModelOrSection) UpdateModelRows();
        else
        {
            Task.Rows = ClashMatrixGenerator.CreateDefaultRows(Task.Models, MergeSections);
            RefreshModels();
        }
        Status = MergeSections ? "Разделы объединены. Самопроверки показаны на диагонали." : "Каждая модель оставлена отдельной строкой.";
    }

    public void SetMatrixRule(string leftRowId, string rightRowId, ClashKind kind, bool enabled)
    {
        var cell = Task.Cells.FirstOrDefault(item =>
            item.LeftRowId == leftRowId && item.RightRowId == rightRowId ||
            item.LeftRowId == rightRowId && item.RightRowId == leftRowId);
        if (cell == null)
        {
            cell = new MatrixCell
            {
                LeftRowId = leftRowId,
                RightRowId = rightRowId,
                Rules = ClashMatrixGenerator.RulesForCell(Task, leftRowId, rightRowId).ToList(),
            };
            Task.Cells.Add(cell);
        }

        var rules = cell.Rules.Where(rule => rule.Kind == kind).ToList();
        if (rules.Count == 0 && enabled)
            cell.Rules.Add(new MatrixRule
            {
                RuleId = kind == ClashKind.Duplicates ? "duplicates" : kind == ClashKind.Hard ? "hard" : kind.ToString(),
                Kind = kind,
                UseDefaultHardTolerance = kind == ClashKind.Hard,
                Tolerance = kind == ClashKind.Duplicates ? LinearTolerance.FromMillimeters(0) : Task.DefaultHardTolerance.Clone(),
            });
        foreach (var rule in rules) rule.IsEnabled = enabled;

        MarkPlanStale();
        Status = "Матрица изменена. Сгенерируйте план проверок перед запуском.";
        MatrixChanged?.Invoke();
    }

    private void MarkPlanStale()
    {
        if (!Task.InvalidatedSteps.Contains("Проверки после изменения матрицы"))
            Task.InvalidatedSteps.Add("Проверки после изменения матрицы");
    }

    private void UpdateHardTolerance(LinearTolerance tolerance)
    {
        if (Task.Tests.Count > 0 && Task.DefaultHardTolerance.ToMeters() != tolerance.ToMeters())
            MarkPlanStale();
        Task.DefaultHardTolerance = tolerance;
        Task.ToleranceChoiceConfirmed = true;
        MatrixChanged?.Invoke();
    }

    private void GenerateTests()
    {
        try
        {
            if (!ValidateModelSections()) return;
            if (Task.MatrixMode == MatrixMode.ModelOrSection) UpdateModelRows();
            else if (Task.Rows.Count == 0) CreateRows();
            if (ToleranceChoice == "Своё значение")
                UpdateHardTolerance(LinearTolerance.Parse(CustomTolerance, LengthUnit.Millimeters));
            ClashMatrixGenerator.Generate(Task);
            Task.InvalidatedSteps.RemoveAll(step => step == "Состав матрицы" || step == "Матрица" || step == "Проверки" ||
                step == "Проверки после изменения матрицы");
            RefreshModels();
            Status = "План обновлён. Постоянные TestId и ручные имена сохранены.";
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    private void FreezeTest()
    {
        if (SelectedTest == null) return;
        SelectedTest.State = SelectedTest.State == ClashPlanState.Frozen ? ClashPlanState.Active : ClashPlanState.Frozen;
        SelectedTest.FrozenAtUtc = SelectedTest.State == ClashPlanState.Frozen ? DateTime.UtcNow : (DateTime?)null;
        SelectedTest.PreviousResultsAtUtc = SelectedTest.State == ClashPlanState.Frozen ? DateTime.UtcNow : (DateTime?)null;
        RefreshModels();
        Save();
    }

    private void ExcludeTest()
    {
        if (SelectedTest == null) return;
        Task.ExcludedRuleKeys.Add(SelectedTest.RuleKey);
        ClashMatrixGenerator.Generate(Task);
        RefreshModels();
        Save();
    }

    private async System.Threading.Tasks.Task AnalyzeAsync()
    {
        if (!IsDetailedMatrix)
        {
            Status = "Для матрицы «Модель / раздел» анализ NWC не требуется. Строки уже формируются из разделов моделей.";
            return;
        }
        Save();
        IsBusy = true;
        _cancellation = new CancellationTokenSource();
        try
        {
            var analyses = await _runService.AnalyzeAsync(Task, _cancellation.Token);
            ExclusionsEditor.SetAnalyses(analyses);
            AnalysisCategories.Clear();
            foreach (var analysis in analyses)
            {
                foreach (var row in NwcCompositionAnalyzer.Categories(analysis))
                    AnalysisCategories.Add(new AnalysisCategoryVm
                    {
                        ModelId = analysis.ModelId,
                        Category = row.LocalizedName,
                        Count = row.ElementCount,
                        Examples = string.Join(", ", row.Examples),
                        Known = row.KnownInCatalog ? "да" : "требуется сопоставление",
                    });
            }
            AnalysisSummary = $"Проанализировано моделей: {analyses.Count}; элементов: {analyses.Sum(analysis => analysis.Elements.Count)}. Утвердите состав перед запуском.";
            Status = AnalysisSummary;
        }
        catch (OperationCanceledException) { Status = "Анализ NWC остановлен."; }
        catch (Exception ex) { Status = "Ошибка анализа: " + ex.Message; }
        finally { IsBusy = false; Save(); }
    }

    private void VerifyNwcSet()
    {
        try
        {
            foreach (var model in Task.Models.Where(model => model.Selected))
            {
                if (!File.Exists(model.NwcPath)) throw new FileNotFoundException("NWC не найден: " + model.DisplayName, model.NwcPath);
                using (var sha = SHA256.Create())
                using (var stream = File.OpenRead(model.NwcPath)) model.NwcSha256 = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
                model.ExportedAtUtc = File.GetLastWriteTimeUtc(model.NwcPath);
                model.FreshnessUnknown = true;
            }
            Task.UseVerifiedNwcSet = true;
            Save();
            Status = "Комплект проверен по SHA-256. Актуальность ревизии источника: неизвестна.";
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    private async System.Threading.Tasks.Task RunAsync()
    {
        if (!ValidateModelSections()) return;
        Save();
        IsBusy = true;
        _cancellation = new CancellationTokenSource();
        try
        {
            var response = await _runService.RunAsync(Task, _cancellation.Token);
            Status = "Завершено: " + response.WorkingNwfPath;
        }
        catch (OperationCanceledException) { Status = "Отменено на безопасной границе."; }
        catch (Exception ex) { Status = "Ошибка: " + ex.Message; }
        finally
        {
            IsBusy = false;
            var runStatus = Status;
            Save();
            Status = runStatus;
        }
    }

    private void Queue()
    {
        if (!ValidateModelSections()) return;
        Save();
        var readyAt = DateTime.UtcNow;
        var uniqueKey = Task.TaskId + ":manual:" + Guid.NewGuid().ToString("N");
        if (Task.Schedule.Mode != "Now")
        {
            var next = CoordinationScheduleCalculator.NextRuns(Task.Schedule, DateTime.UtcNow, 1);
            if (next.Count == 0) throw new InvalidOperationException("Нет будущих запусков по расписанию.");
            readyAt = next[0];
            uniqueKey = CoordinationScheduleCalculator.ScheduledUniqueKey(Task.TaskId, readyAt);
        }
        var item = new HeavyWorkItem
        {
            JobId = "R" + Guid.NewGuid().ToString("N"),
            UniqueKey = uniqueKey,
            Kind = "clash.run",
            ReadyAtUtc = readyAt,
            PayloadJson = _store.CreateImmutableSnapshot(Task),
        };
        item.RunId = item.JobId;
        HeavyWorkQueue.Default.Enqueue(item);
        Task.LastRunId = item.JobId;
        Task.State = Task.Schedule.Mode == "Now" ? CoordinationTaskState.Queued : CoordinationTaskState.Scheduled;
        Save();
        Status = "Задача добавлена в общую очередь.";
    }

    private void CancelOperation()
    {
        Status = "Остановка запрошена. Текущий вызов Autodesk завершится на безопасной границе.";
        Task.State = CoordinationTaskState.Cancelling;
        _cancellation?.Cancel();
    }

    private void CaptureSchedule()
    {
        Task.Schedule.Mode = ScheduleMode ?? "Now";
        if (ScheduleDate.HasValue && TimeSpan.TryParseExact(ScheduleTime, "hh\\:mm", CultureInfo.InvariantCulture, out var time))
            Task.Schedule.StartAt = ScheduleDate.Value.Date.Add(time);
        if (Task.Schedule.Mode == "Recurring" && Task.Schedule.IntervalDays <= 0) Task.Schedule.IntervalDays = 1;
    }

    private void CaptureSmallPipesPreset(string parameterGuid)
    {
        var rule = Task.ExclusionRules.FirstOrDefault(item => item.RuleId == "small-pipes");
        if (rule == null)
        {
            rule = new ExclusionRule { RuleId = "small-pipes", Name = "Мелкие трубопроводы DN < 25 мм", IsEnabled = false };
            Task.ExclusionRules.Add(rule);
        }
        rule.Root = new ExclusionNode
        {
            Condition = new ExclusionCondition
            {
                ParameterGuid = parameterGuid,
                Operator = ExclusionOperator.LessThan,
                Value = "25",
                Unit = LengthUnit.Millimeters,
            },
        };
        rule.IsEnabled = true;
    }

    private void SetStatus(NativeClashStatus status, bool include)
    {
        if (include) Task.Grouping.IncludedStatuses.Add(status);
        else Task.Grouping.IncludedStatuses.Remove(status);
        OnPropertyChanged();
    }
}
