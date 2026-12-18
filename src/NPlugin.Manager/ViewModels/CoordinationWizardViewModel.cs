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
    private readonly HeavyWorkQueue _queue;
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
    public IReadOnlyList<string> SectionCodes => DesktopExportTemplateProvider.SectionCodes;
    public ObservableCollection<CoordinationModel> Models { get; } = new ObservableCollection<CoordinationModel>();
    public ObservableCollection<ClashSide> Rows { get; } = new ObservableCollection<ClashSide>();
    public ObservableCollection<PlannedClashTest> Tests { get; } = new ObservableCollection<PlannedClashTest>();
    public ObservableCollection<AnalysisCategoryVm> AnalysisCategories { get; } = new ObservableCollection<AnalysisCategoryVm>();
    public Dictionary<string, string> ScheduleModes { get; } = new Dictionary<string, string>
    {
        ["Now"] = "Сейчас", ["Once"] = "Один раз", ["Recurring"] = "По расписанию",
    };
    public ObservableCollection<SharedParameterDefinition> SharedParameters { get; } = new ObservableCollection<SharedParameterDefinition>();
    private SharedParameterDefinition _selectedParameter;
    private string _parameterPropertyId = "";
    public SharedParameterDefinition SelectedParameter
    {
        get => _selectedParameter;
        set
        {
            if (!SetProperty(ref _selectedParameter, value)) return;
            Task.MatrixParameterGuid = value?.Guid.ToString("D") ?? "";
            ParameterPropertyId = value != null && Task.ParameterPropertyMap.TryGetValue(Task.MatrixParameterGuid, out var mapping)
                ? mapping : "";
            if (Task.MatrixMode == MatrixMode.ModelParameter)
            {
                Task.Rows.Clear();
                RefreshModels();
                MarkPlanStale();
                if (value != null && _matrixAnalyses.Count > 0) CreateRows();
            }
        }
    }
    public string ParameterPropertyId
    {
        get => _parameterPropertyId;
        set
        {
            if (SetProperty(ref _parameterPropertyId, value) && Task.MatrixMode == MatrixMode.ModelParameter)
                MarkPlanStale();
        }
    }
    public ObservableCollection<string> AnalyzedProperties { get; } = new ObservableCollection<string>();
    public bool IsParameterMatrix => Task.MatrixMode == MatrixMode.ModelParameter;
    public string SharedParameterSummary => SharedParameters.Count == 0
        ? "ФОП не загружен"
        : $"{Task.SharedParameterFileName} · {SharedParameters.Count} параметров";
    public event Func<string, bool> ConfirmNwcExport;
    private List<NwcModelAnalysis> _matrixAnalyses = new List<NwcModelAnalysis>();
    public List<string> ToleranceChoices { get; } = new List<string> { "20 мм (0,02 м)", "Своё значение" };

    public string ProjectId { get => Task.ProjectId; set { Task.ProjectId = value; OnPropertyChanged(); } }
    public string Name { get => Task.Name; set { Task.Name = value; OnPropertyChanged(); } }
    public string ReportsRoot { get => Task.ReportsRoot; set { Task.ReportsRoot = value; OnPropertyChanged(); NotifyOutputNames(); } }
    public string WorkingNwfPath { get => Task.WorkingNwfPath; set { Task.WorkingNwfPath = value; OnPropertyChanged(); NotifyOutputNames(); } }
    public string NwdPath { get => Task.NwdPath; set { Task.NwdPath = value; Task.NwdPathIsCustom = true; OnPropertyChanged(); NotifyOutputNames(); } }
    private string EffectiveWorkingNwf => !string.IsNullOrWhiteSpace(WorkingNwfPath) ? WorkingNwfPath :
        !string.IsNullOrWhiteSpace(ReportsRoot) ? CoordinationStorage.DefaultWorkingNwf(Task) : "Working.nwf";
    public string WorkingNwfDirectory
    {
        get => Path.GetDirectoryName(EffectiveWorkingNwf) ?? "";
        set => SetOutputFile(false, value, WorkingNwfFileName);
    }
    public string WorkingNwfFileName
    {
        get => Path.GetFileName(EffectiveWorkingNwf);
        set => SetOutputFile(false, WorkingNwfDirectory, value);
    }
    public string NwdDirectory
    {
        get => Task.NwdPathIsCustom && !string.IsNullOrWhiteSpace(NwdPath)
            ? (string.Equals(Path.GetExtension(NwdPath), ".nwd", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(NwdPath) ?? "" : NwdPath)
            : WorkingNwfDirectory;
        set => SetOutputFile(true, value, NwdFileNamePattern);
    }
    public string NwdFileNamePattern
    {
        get => Task.NwdPathIsCustom && !string.IsNullOrWhiteSpace(NwdPath)
            ? (string.Equals(Path.GetExtension(NwdPath), ".nwd", StringComparison.OrdinalIgnoreCase) ? Path.GetFileName(NwdPath) : "Published.nwd")
            : "Модель №1_{Date}_{Time}.nwd";
        set => SetOutputFile(true, NwdDirectory, value);
    }
    private void SetOutputFile(bool nwd, string folder, string name)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0 || name == "." || name == ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            Status = "Введите допустимое имя файла.";
            NotifyOutputNames();
            return;
        }
        var extension = nwd ? ".nwd" : ".nwf";
        if (!name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) name += extension;
        try
        {
            var path = Path.Combine((folder ?? "").Trim(), name);
            if (nwd) NwdPath = path;
            else WorkingNwfPath = path;
        }
        catch (ArgumentException ex) { Status = "Некорректный путь: " + ex.Message; NotifyOutputNames(); }
    }
    private void NotifyOutputNames()
    {
        OnPropertyChanged(nameof(WorkingNwfDirectory));
        OnPropertyChanged(nameof(WorkingNwfFileName));
        OnPropertyChanged(nameof(NwdDirectory));
        OnPropertyChanged(nameof(NwdFileNamePattern));
    }
    public string ReportFolderPattern { get => Task.ReportFolderPattern; set { Task.ReportFolderPattern = value; OnPropertyChanged(); } }
    public void SuggestReportName()
    {
        var pattern = string.IsNullOrWhiteSpace(ReportFolderPattern) ? "Отчет №1_{Date}_{Time}" : ReportFolderPattern;
        ReportFolderPattern = SuggestNumberedName(pattern, ReportsRoot, false);
    }
    public void SuggestNwdName() => NwdFileNamePattern = SuggestNumberedName(NwdFileNamePattern, NwdDirectory, true);

    public void PrepareOutputNames()
    {
        SuggestReportName();
        if (PublishNwd) SuggestNwdName();
    }

    private static string SuggestNumberedName(string pattern, string directory, bool files)
    {
        var match = System.Text.RegularExpressions.Regex.Match(pattern, @"№\s*(\d+)");
        if (!match.Success || !Directory.Exists(directory)) return pattern;
        var prefix = pattern.Substring(0, match.Index);
        var max = 0;
        foreach (var entry in files ? Directory.EnumerateFiles(directory, "*.nwd") : Directory.EnumerateDirectories(directory))
        {
            var name = Path.GetFileName(entry);
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var existing = System.Text.RegularExpressions.Regex.Match(name.Substring(prefix.Length), @"^№\s*(\d+)");
            if (existing.Success && int.TryParse(existing.Groups[1].Value, out var number)) max = Math.Max(max, number);
        }
        if (int.TryParse(match.Groups[1].Value, out var current) && max >= current && max < int.MaxValue)
            pattern = pattern.Substring(0, match.Index) + "№" + (max + 1) + pattern.Substring(match.Index + match.Length);
        return pattern;
    }
    public bool PublishNwd { get => Task.PublishNwd; set { Task.PublishNwd = value; OnPropertyChanged(); if (value && !Task.NwdPathIsCustom) SuggestNwdName(); } }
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
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetProperty(ref _isBusy, value)) return;
            OnPropertyChanged(nameof(CanEdit));
            AnalyzeCommand?.RaiseCanExecuteChanged();
            CancelCommand?.RaiseCanExecuteChanged();
            SaveCommand?.RaiseCanExecuteChanged();
            CreateRowsCommand?.RaiseCanExecuteChanged();
        }
    }
    public bool CanEdit => !IsBusy;
    public int AnalysisProgress => Task.ProgressPercent;
    public string AnalysisProgressText => _cancellation?.IsCancellationRequested == true
        ? "Останавливается… Ожидание завершения текущего вызова Autodesk."
        : Task.CurrentStage + (string.IsNullOrWhiteSpace(Task.CurrentModelOrTest) ? "" : " · " + Task.CurrentModelOrTest);
    private void RefreshAnalysisProgress()
    {
        OnPropertyChanged(nameof(AnalysisProgress));
        OnPropertyChanged(nameof(AnalysisProgressText));
    }
    public string ScheduleMode
    {
        get => _scheduleMode;
        set { if (SetProperty(ref _scheduleMode, value)) OnPropertyChanged(nameof(NextRunsText)); }
    }
    public DateTime? ScheduleDate
    {
        get => _scheduleDate;
        set { if (SetProperty(ref _scheduleDate, value)) OnPropertyChanged(nameof(NextRunsText)); }
    }
    public string ScheduleTime
    {
        get => _scheduleTime;
        set { if (SetProperty(ref _scheduleTime, value)) OnPropertyChanged(nameof(NextRunsText)); }
    }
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
                if (!string.IsNullOrWhiteSpace(previous.NwcPath)) model.NwcPath = previous.NwcPath;
                model.NwcSha256 = previous.NwcSha256;
                model.ExportedAtUtc = previous.ExportedAtUtc;
                model.FreshnessUnknown = previous.FreshnessUnknown;
            }
            Task.InvalidatedSteps = new List<string> { "Версия и модели", "Состав матрицы", "Матрица", "Проверки", "Исключения", "Группировка", "Отчёты и файлы", "Расписание и запуск" };
            RefreshModels();
            if (Task.Models.Any(model => model.Selected) && Task.Models.Where(model => model.Selected).All(model => System.IO.Path.GetExtension(model.SourcePath).Equals(".nwc", StringComparison.OrdinalIgnoreCase)))
                UseVerifiedNwcSet = true;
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
            var changed = Task.MatrixMode != value.Mode;
            Task.MatrixMode = value.Mode;
            if (changed)
            {
                Task.Rows.Clear();
                RefreshModels();
                if (IsParameterMatrix)
                    Status = SharedParameters.Count == 0 ? "Загрузите ФОП." : "ФОП загружен. Выберите параметр из списка.";
                if (!IsDetailedMatrix || (_matrixAnalyses.Count > 0 && (!IsParameterMatrix || SelectedParameter != null)))
                    CreateRows();
            }
            Task.InvalidatedSteps = new List<string> { "Матрица", "Проверки", "Исключения", "Группировка", "Расписание и запуск" };
            MarkPlanStale();
            OnPropertyChanged(nameof(IsDetailedMatrix));
            OnPropertyChanged(nameof(IsParameterMatrix));
            OnPropertyChanged(nameof(MatrixWorkflowHint));
        }
    }

    public bool IsDetailedMatrix => Task.MatrixMode != MatrixMode.ModelOrSection;
    public string MatrixDataNotice
    {
        get
        {
            if (!IsDetailedMatrix || Task.Rows.Count == 0) return "";
            var missing = Task.Models.Where(model => model.Selected && !Task.Rows.Any(row =>
                (string.IsNullOrWhiteSpace(row.RepresentationId) ? row.ModelId : row.RepresentationId) ==
                (string.IsNullOrWhiteSpace(model.RepresentationId) ? model.ModelId : model.RepresentationId)))
                .Select(model => model.DisplayName).ToList();
            return missing.Count == 0 ? "" : "Не вошли в матрицу (нет подходящих данных NWC): " + string.Join(", ", missing);
        }
    }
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
            var formats = new List<string>();
            if (Task.Reports.Xml) formats.Add("XML");
            if (Task.Reports.Html) formats.Add("HTML");
            if (Task.Reports.HtmlTable) formats.Add("HTML (таблица)");
            if (Task.Reports.Text) formats.Add("TXT");
            if (Task.Reports.Viewpoints) formats.Add("точки обзора");
            var lines = new List<string>
            {
                $"Объект: {ProjectId}; шаблон: {Task.ExportTemplateId} v{Task.ExportTemplateVersion}; Manage: {Task.NavisworksVersion}",
                $"Моделей: {Task.Models.Count(model => model.Selected)}; проверок: {forecast.Total}; активных: {forecast.Active}; заморожено: {forecast.Frozen}; исключено правил: {Task.ExcludedRuleKeys.Count}",
                $"Выбранные модели: {string.Join(", ", Task.Models.Where(model => model.Selected).Select(model => model.SectionCode + " · " + model.DisplayName))}",
                $"Включено исключений: {ExclusionsEditor.Rules.Count(rule => rule.IsEnabled)}; группировка: {(Task.GroupingEnabled ? "включена" : "выключена")}",
                "Отчёты: " + (formats.Count == 0 ? "только служебная сводка" : string.Join(", ", formats)) +
                    (Task.Reports.Images && (Task.Reports.Xml || Task.Reports.Html || Task.Reports.HtmlTable || Task.Reports.Text) ? " · JPEG включены" : ""),
                $"NWF: {Task.WorkingNwfPath}; NWD: {(Task.PublishNwd ? "да" : "нет")}; папка: {Task.ReportsRoot}",
            };
            lines.AddRange(forecast.Warnings);
            lines.AddRange(errors);
            if (Task.InvalidatedSteps.Count > 0) lines.Add("Требуют пересмотра: " + string.Join(", ", Task.InvalidatedSteps.Distinct()));
            return string.Join(Environment.NewLine, lines);
        }
    }

    public void RefreshPreflight() => OnPropertyChanged(nameof(PreflightSummary));

    public string NextRunsText
    {
        get
        {
            try
            {
                if (ScheduleMode == "Now") return "Запуск по команде пользователя.";
                if (!HasValidScheduleTime) return "Укажите дату и время в формате ЧЧ:ММ.";
                CaptureSchedule();
                var runs = CoordinationScheduleCalculator.NextRuns(Task.Schedule, DateTime.UtcNow);
                return runs.Count == 0 ? "Ближайших запусков нет." : "Ближайшие запуски (местное время)" + Environment.NewLine +
                    string.Join(Environment.NewLine, runs.Select(run => run.ToLocalTime().ToString("dd.MM.yyyy HH:mm")));
            }
            catch (Exception ex) { return ex.Message; }
        }
    }

    public RelayCommand CreateRowsCommand { get; }
    public RelayCommand GenerateTestsCommand { get; }
    public RelayCommand RefreshTestNamesCommand { get; }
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
    public event Action JobQueued;
    public event Action ModelSectionsRequired;
    public event Action EditTemplateRequested;

    public CoordinationWizardViewModel(CoordinationTask task, CoordinationTaskStore store, CoordinationRunService runService, HeavyWorkQueue queue = null)
    {
        Task = task ?? throw new ArgumentNullException(nameof(task));
        ExclusionsEditor = new CoordinationExclusionsViewModel(task);
        GroupingEditor = new CoordinationGroupingViewModel(task);
        foreach (var definition in task.SharedParameters.OrderBy(item => item.Name)) SharedParameters.Add(definition);
        _selectedParameter = SharedParameters.FirstOrDefault(item =>
            string.Equals(item.Guid.ToString("D"), task.MatrixParameterGuid, StringComparison.OrdinalIgnoreCase));
        if (_selectedParameter != null && task.ParameterPropertyMap.TryGetValue(task.MatrixParameterGuid, out var mapping))
            _parameterPropertyId = mapping;
        var smallPipes = Task.ExclusionRules.FirstOrDefault(rule => rule.RuleId == "small-pipes");
        EnableSmallPipesPreset = smallPipes?.IsEnabled == true;
        DnParameterGuid = smallPipes?.Root?.Condition?.ParameterGuid ?? "";
        _store = store ?? CoordinationTaskStore.Default;
        _queue = queue ?? HeavyWorkQueue.Default;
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
        if ((Task.MatrixMode == MatrixMode.ModelCategory && Task.Rows.Any(row =>
            !row.StableCategoryId.StartsWith("LcRevitData_Element|LcRevitPropertyElementCategory|", StringComparison.Ordinal))) ||
            (Task.MatrixMode == MatrixMode.ModelParameter && Task.Rows.Any(row => string.IsNullOrWhiteSpace(row.ParameterGuid) ||
                !string.Equals(row.ParameterGuid, Task.MatrixParameterGuid, StringComparison.OrdinalIgnoreCase))))
        {
            Task.Rows.Clear();
            MarkPlanStale();
            _status = "Состав матрицы устарел. Выберите режим и повторите анализ NWC на шаге 3.";
        }
        DesktopExportTemplateProvider.RefreshLocalModelNames(Task, _selectedTemplate);
        _mergeSections = Task.Rows.Any(row => row.IsSectionMerge);
        foreach (var model in Task.Models.Where(model => string.IsNullOrWhiteSpace(model.SectionCode)))
            model.SectionCode = DesktopExportTemplateProvider.SectionFromName(model.DisplayName);
        _scheduleMode = Task.Schedule.Mode;
        _scheduleDate = Task.Schedule.StartAt?.Date ?? DateTime.Today.AddDays(1);
        _scheduleTime = Task.Schedule.StartAt?.ToString("HH:mm") ?? "03:00";
        if (Task.ToleranceChoiceConfirmed)
        {
            var millimeters = Task.DefaultHardTolerance.ToMillimeters();
            _toleranceChoice = millimeters == 20 ? "20 мм (0,02 м)" :
                "Своё значение";
            _customTolerance = millimeters.ToString("G17", CultureInfo.CurrentCulture);
        }
        else
        {
            _toleranceChoice = "20 мм (0,02 м)";
            Task.DefaultHardTolerance = LinearTolerance.FromMeters(0.02);
            Task.ToleranceChoiceConfirmed = true;
        }
        RefreshModels();
        CreateRowsCommand = new RelayCommand(_ => CreateRows(), _ => !IsBusy);
        GenerateTestsCommand = new RelayCommand(_ => GenerateTests());
        RefreshTestNamesCommand = new RelayCommand(_ =>
        {
            ClashMatrixGenerator.ApplyNames(Task.Tests, Task.NameSettings);
            RefreshModels();
            TrySave();
        });
        FreezeTestCommand = new RelayCommand(_ => FreezeTest(), _ => SelectedTest != null);
        ExcludeTestCommand = new RelayCommand(_ => ExcludeTest(), _ => SelectedTest != null);
        AnalyzeCommand = new RelayCommand(async _ => await AnalyzeAsync(), _ => !IsBusy);
        VerifyNwcCommand = new RelayCommand(_ => VerifyNwcSet());
        RunCommand = new RelayCommand(_ => Queue(immediate: true), _ => !IsBusy);
        QueueCommand = new RelayCommand(_ => Queue(), _ => !IsBusy);
        CancelCommand = new RelayCommand(_ => CancelOperation(), _ => IsBusy && _cancellation?.IsCancellationRequested == false);
        SaveCommand = new RelayCommand(_ => TrySave(), _ => !IsBusy);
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

    public bool TrySave()
    {
        if (IsBusy) return false;
        try { Save(); return true; }
        catch (Exception ex)
        {
            Status = "Не удалось сохранить черновик. " + ex.Message;
            return false;
        }
    }

    private void Save()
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
        foreach (var row in Task.Rows)
        {
            row.IsExcludedFromMatrix = Task.ExcludedMatrixRowIds.Contains(row.RowId);
            Rows.Add(row);
        }
        Tests.Clear();
        foreach (var test in Task.Tests) Tests.Add(test);
        GroupingEditor.RefreshTests();
        MatrixChanged?.Invoke();
        OnPropertyChanged(nameof(PreflightSummary));
        OnPropertyChanged(nameof(MatrixDataNotice));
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
            rows.All(row => Task.Rows.Any(existing => ClashMatrixGenerator.SameModelSide(existing, row) &&
                existing.DisplayName == row.DisplayName))) return;

        var previous = Task.Rows.GroupBy(row => row.RowId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        foreach (var row in rows)
            if (previous.TryGetValue(row.RowId, out var existing))
                row.Order = existing.Order;
        Task.Rows = rows;
        RefreshModels();
    }

    public void LoadSharedParameters(string path)
    {
        try
        {
            var definitions = SharedParameterFileReader.Read(path);
            if (definitions.Count == 0) throw new InvalidDataException("В файле нет определений общих параметров.");
            var savedGuid = SelectedParameter?.Guid.ToString("D") ?? (string.IsNullOrWhiteSpace(Task.MatrixParameterGuid) ? null : Task.MatrixParameterGuid) ??
                Task.Rows.FirstOrDefault(row => !string.IsNullOrWhiteSpace(row.ParameterGuid))?.ParameterGuid;
            Task.SharedParameters = definitions;
            Task.SharedParameterFileName = Path.GetFileName(path);
            SharedParameters.Clear();
            foreach (var definition in definitions.OrderBy(item => item.Name)) SharedParameters.Add(definition);
            SelectedParameter = SharedParameters.FirstOrDefault(definition =>
                string.Equals(definition.Guid.ToString("D"), savedGuid, StringComparison.OrdinalIgnoreCase));
            ExclusionsEditor.SetSharedParameters(definitions);
            GroupingEditor.SetSharedParameters(definitions);
            OnPropertyChanged(nameof(SharedParameterSummary));
            Status = $"Из ФОП загружено параметров: {definitions.Count}.";
        }
        catch (Exception ex) { Status = "Ошибка чтения ФОП. " + ex.Message; }
    }

    public bool ValidateMatrixParameter()
    {
        if (!IsParameterMatrix || SelectedParameter != null) return true;
        Status = SharedParameters.Count == 0
            ? "Для матрицы по значениям параметра загрузите TXT ФОП."
            : "Выберите параметр из ФОП на шаге «Данные для матрицы».";
        return false;
    }

    private bool CreateRows()
    {
        if (!ValidateModelSections() || !ValidateMatrixParameter()) return false;
        if (!IsDetailedMatrix)
        {
            UpdateModelRows();
            Status = MergeSections ? "Разделы объединены. Самопроверки показаны на диагонали." : "Каждая модель оставлена отдельной строкой.";
            return true;
        }
        if (_matrixAnalyses.Count == 0)
        {
            Status = "Сначала проанализируйте NWC выбранных моделей.";
            return false;
        }
        var byParameter = Task.MatrixMode == MatrixMode.ModelParameter;
        var parameter = SelectedParameter;
        var parameterId = parameter?.Guid.ToString("D");
        var propertyId = ParameterPropertyId?.Trim();
        if (byParameter && string.IsNullOrEmpty(propertyId))
        {
            var uniqueName = Task.SharedParameters.Count(item => string.Equals(item.Name, parameter.Name, StringComparison.OrdinalIgnoreCase)) == 1
                ? parameter.Name : "";
            var matches = _matrixAnalyses.SelectMany(analysis => analysis.Elements)
                .SelectMany(element => NwcSharedParameterResolver.Resolve(element.Properties, parameterId, null, uniqueName))
                .Where(property => !string.IsNullOrWhiteSpace(property.CategoryStableId) && !string.IsNullOrWhiteSpace(property.PropertyStableId))
                .Select(property => property.CategoryStableId + "|" + property.PropertyStableId).Distinct().ToList();
            if (matches.Count == 1) propertyId = matches[0];
            else Task.ParameterPropertyMap.TryGetValue(parameterId, out propertyId);
            if (matches.Count == 0 && string.IsNullOrWhiteSpace(propertyId))
            {
                Status = $"Параметр «{parameter.Name}» из ФОП не найден в проанализированных NWC. Выберите другой параметр или проверьте его наличие в моделях Revit.";
                return false;
            }
        }
        var propertyParts = propertyId?.Split('|');
        if (byParameter && (propertyParts?.Length != 2 || propertyParts.Any(string.IsNullOrWhiteSpace)))
        {
            Status = "Для выбранного параметра найдено несколько свойств. Выберите соответствующее свойство NWC из второго списка.";
            return false;
        }

        var rows = new List<ClashSide>();
        var missing = new List<string>();
        foreach (var model in Task.Models.Where(item => item.Selected))
        {
            var representation = string.IsNullOrWhiteSpace(model.RepresentationId) ? model.ModelId : model.RepresentationId;
            var analysis = _matrixAnalyses.FirstOrDefault(item => item.RepresentationId == representation);
            if (analysis == null)
            {
                Status = "Повторите анализ. Нет данных NWC для " + model.DisplayName + ".";
                return false;
            }

            void AddRow(string key, string category, string label, string parameterValue)
            {
                rows.Add(new ClashSide
                {
                    RowId = representation + "|" + key, ModelId = model.ModelId, RepresentationId = representation,
                    DisplayName = model.DisplayName, SectionCode = model.SectionCode, StableCategoryId = category,
                    LocalizedCategoryName = label, ParameterGuid = byParameter ? parameterId : "",
                    ParameterName = byParameter ? parameter.Name : "", ParameterValue = parameterValue, Order = rows.Count,
                });
            }

            var previousCount = rows.Count;
            if (byParameter)
            {
                var values = analysis.Elements.SelectMany(element => element.Properties).Where(property =>
                        property.CategoryStableId == propertyParts[0] && property.PropertyStableId == propertyParts[1])
                    .Select(property => property.Value).Where(value => !string.IsNullOrEmpty(value)).Distinct().OrderBy(value => value);
                foreach (var value in values) AddRow("parameter|" + parameterId + "|" + value, "", "", value);
            }
            else
            {
                foreach (var category in NwcCompositionAnalyzer.Categories(analysis).Where(item => item.StableCategoryId.Split('|').Length >= 3))
                    AddRow("category|" + category.StableCategoryId, category.StableCategoryId, category.LocalizedName, "");
            }
            if (rows.Count == previousCount)
            {
                missing.Add(model.DisplayName);
            }
        }
        if (byParameter)
        {
            Task.ParameterPropertyMap[parameterId] = propertyId;
            ParameterPropertyId = propertyId;
        }
        if (rows.Count == 0) { Status = "В выбранных моделях не найдено значений для матрицы."; return false; }
        Task.Rows = rows;
        MarkPlanStale();
        RefreshModels();
        Status = $"Сформировано строк матрицы: {rows.Count}." + (missing.Count > 0 ? " Нет подходящих значений у моделей: " + string.Join(", ", missing) : "");
        return true;
    }

    public void ToggleMatrixRow(ClashSide row)
    {
        if (IsBusy || row == null || !Task.Rows.Contains(row)) return;
        var previouslyStale = Task.InvalidatedSteps.Contains("Проверки после изменения матрицы");
        if (!Task.ExcludedMatrixRowIds.Remove(row.RowId)) Task.ExcludedMatrixRowIds.Add(row.RowId);
        MarkPlanStale();
        try
        {
            if (Task.ToleranceChoiceConfirmed && (Task.Tests.Count > 0 || Task.SuppressedMatrixTests.Count > 0))
            {
                ClashMatrixGenerator.Generate(Task);
                if (!previouslyStale) Task.InvalidatedSteps.Remove("Проверки после изменения матрицы");
            }
        }
        catch (Exception ex)
        {
            if (!Task.ExcludedMatrixRowIds.Remove(row.RowId)) Task.ExcludedMatrixRowIds.Add(row.RowId);
            if (!previouslyStale) Task.InvalidatedSteps.Remove("Проверки после изменения матрицы");
            RefreshModels();
            Status = "Не удалось изменить состав матрицы: " + ex.Message;
            return;
        }
        RefreshModels();
        var active = Task.Rows.Count(item => !Task.ExcludedMatrixRowIds.Contains(item.RowId));
        if (TrySave()) Status = $"В матрице {active} из {Task.Rows.Count} строк.";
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

    public void EditMatrixTest(PlannedClashTest test, string name, LinearTolerance tolerance)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Укажите название проверки.");
        var cell = Task.Cells.FirstOrDefault(item =>
            ClashMatrixGenerator.RuleKey(item.LeftRowId, item.RightRowId, test.RuleId) == test.RuleKey);
        var rule = cell?.Rules.FirstOrDefault(item => item.RuleId == test.RuleId);
        if (rule == null)
        {
            if (cell != null) throw new InvalidOperationException("Правило этой проверки изменилось. Обновите план.");
            var defaults = ClashMatrixGenerator.RulesForCell(Task, test.LeftRowId, test.RightRowId);
            rule = defaults.FirstOrDefault(item => item.RuleId == test.RuleId);
            if (rule != null)
                Task.Cells.Add(new MatrixCell { LeftRowId = test.LeftRowId, RightRowId = test.RightRowId, Rules = defaults.ToList() });
        }
        if (rule != null)
        {
            rule.UseDefaultHardTolerance = false;
            rule.Tolerance = tolerance;
        }
        else if (Math.Abs(test.Tolerance.ToMillimeters() - tolerance.ToMillimeters()) > 0.00005)
            throw new InvalidOperationException("Допуск этой специальной проверки определяется генератором.");
        test.ManualName = name.Trim();
        ClashMatrixGenerator.Generate(Task);
        RefreshModels();
        Save();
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
            if (!ValidateModelSections() || !ValidateMatrixParameter()) return;
            if (Task.MatrixMode == MatrixMode.ModelOrSection) UpdateModelRows();
            else if (_matrixAnalyses.Count > 0 || Task.Rows.Count == 0 || Task.Rows.Any(row =>
                Task.MatrixMode == MatrixMode.ModelParameter
                    ? !string.Equals(row.ParameterGuid, Task.MatrixParameterGuid, StringComparison.OrdinalIgnoreCase)
                    : !row.StableCategoryId.StartsWith("LcRevitData_Element|LcRevitPropertyElementCategory|", StringComparison.Ordinal)))
            {
                if (!CreateRows()) return;
            }
            if (ToleranceChoice == "Своё значение")
                UpdateHardTolerance(LinearTolerance.Parse(CustomTolerance, LengthUnit.Millimeters));
            ClashMatrixGenerator.Generate(Task);
            Task.InvalidatedSteps.RemoveAll(step => step == "Состав матрицы" || step == "Матрица" || step == "Проверки" ||
                step == "Проверки после изменения матрицы");
            RefreshModels();
            if (!TrySave()) return;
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
        TrySave();
    }

    private void ExcludeTest()
    {
        if (SelectedTest == null) return;
        if (!TrySave()) return;
        Task.ExcludedRuleKeys.Add(SelectedTest.RuleKey);
        ClashMatrixGenerator.Generate(Task);
        RefreshModels();
        TrySave();
    }

    private async System.Threading.Tasks.Task AnalyzeAsync()
    {
        if (!IsDetailedMatrix)
        {
            Status = "Для матрицы «Модель / раздел» анализ NWC не требуется. Строки уже формируются из разделов моделей.";
            return;
        }
        if (!ValidateMatrixParameter()) return;
        if (!ValidateModelSections()) return;
        var selected = Task.Models.Where(model => model.Selected).ToList();
        if (selected.Count == 0) { Status = "Выберите модели для анализа."; return; }
        var needsExport = !Task.UseVerifiedNwcSet || selected.Any(model => !File.Exists(model.NwcPath) || string.IsNullOrWhiteSpace(model.NwcSha256));
        if (needsExport && ConfirmNwcExport?.Invoke(
            $"Для анализа потребуется отдельная выгрузка NWC через Revit. Моделей: {selected.Count}. После выгрузки Manage прочитает их свойства. Продолжить?") != true)
            return;
        if (needsExport) UseVerifiedNwcSet = false;
        if (!TrySave()) return;
        _cancellation = new CancellationTokenSource();
        Task.ProgressPercent = 0;
        Task.CurrentStage = "Подготовка анализа NWC";
        Task.CurrentModelOrTest = "";
        IsBusy = true;
        var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        var progressTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        progressTimer.Tick += (_, _) => RefreshAnalysisProgress();
        progressTimer.Start();
        RefreshAnalysisProgress();
        Status = needsExport ? "Выгрузка выбранных моделей и анализ NWC…" : "Анализ проверенных NWC…";
        try
        {
            var token = _cancellation.Token;
            var analyses = await System.Threading.Tasks.Task.Run(() => _runService.AnalyzeAsync(Task, token), token);
            token.ThrowIfCancellationRequested();
            var properties = await System.Threading.Tasks.Task.Run(() => analyses.SelectMany(item => item.Elements)
                .SelectMany(item => { token.ThrowIfCancellationRequested(); return item.Properties; })
                .DistinctBy(item => (item.CategoryStableId, item.CategoryDisplayName, item.PropertyStableId, item.PropertyDisplayName)).ToList(), token);
            await dispatcher.InvokeAsync(() =>
            {
                token.ThrowIfCancellationRequested();
                _matrixAnalyses = analyses;
                AnalyzedProperties.Clear();
                foreach (var property in properties.Where(item => !string.IsNullOrWhiteSpace(item.CategoryStableId) && !string.IsNullOrWhiteSpace(item.PropertyStableId))
                    .Select(item => item.CategoryStableId + "|" + item.PropertyStableId).Distinct().OrderBy(item => item))
                    AnalyzedProperties.Add(property);
                if (needsExport && analyses.Count == selected.Count && selected.All(model => File.Exists(model.NwcPath) && !string.IsNullOrWhiteSpace(model.NwcSha256)))
                    UseVerifiedNwcSet = true;
                MarkPlanStale();
                ExclusionsEditor.SetAnalyses(analyses, properties);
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
                var rebuilt = CreateRows();
                AnalysisSummary = $"Проанализировано моделей: {analyses.Count}; элементов: {analyses.Sum(analysis => analysis.Elements.Count)}."
                    + (" " + Status + (rebuilt ? " Проверьте состав и сформируйте проверки." : ""));
                Status = AnalysisSummary;
                Task.ProgressPercent = 100;
                Task.CurrentStage = "Анализ NWC завершён";
                Task.CurrentModelOrTest = "";
                RefreshAnalysisProgress();
            });
        }
        catch (OperationCanceledException)
        {
            await dispatcher.InvokeAsync(() => { Task.State = CoordinationTaskState.Canceled; Task.CurrentStage = "Анализ остановлен"; Status = "Анализ NWC остановлен."; });
        }
        catch (Exception ex)
        {
            await dispatcher.InvokeAsync(() => { Task.State = CoordinationTaskState.Failed; Task.LastError = ex.Message; Status = "Ошибка анализа: " + ex.Message; });
        }
        finally
        {
            await dispatcher.InvokeAsync(() => { progressTimer.Stop(); CompleteOperation(); });
        }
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

    private void CompleteOperation()
    {
        _cancellation?.Dispose();
        _cancellation = null;
        IsBusy = false;
        var operationStatus = Status;
        Status = TrySave() ? operationStatus : operationStatus + " " + Status;
    }

    private bool HasValidScheduleTime => ScheduleDate.HasValue &&
        TimeSpan.TryParseExact(ScheduleTime, "hh\\:mm", CultureInfo.InvariantCulture, out _);

    private void Queue(bool immediate = false)
    {
        if (!ValidateModelSections()) return;
        var stored = _store.Get(Task.TaskId);
        if (stored?.State is CoordinationTaskState.Queued or CoordinationTaskState.Running or CoordinationTaskState.Cancelling)
        {
            Status = "Задача уже поставлена в очередь или выполняется.";
            return;
        }
        if (!immediate && ScheduleMode != "Now" && !HasValidScheduleTime) { Status = "Укажите дату и время в формате ЧЧ:ММ."; return; }
        if (!TrySave()) return;
        try { Enqueue(immediate); }
        catch (Exception ex) { Status = "Не удалось поставить задачу в очередь. " + ex.Message; }
    }

    private void Enqueue(bool immediate)
    {
        var readyAt = DateTime.UtcNow;
        var uniqueKey = Task.TaskId + ":manual:" + Guid.NewGuid().ToString("N");
        if (!immediate && Task.Schedule.Mode != "Now")
        {
            var next = CoordinationScheduleCalculator.NextRuns(Task.Schedule, DateTime.UtcNow, 1);
            if (next.Count == 0) { Status = "Нет будущих запусков по расписанию."; return; }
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
        var queued = _queue.Enqueue(item, added =>
        {
            Task.LastRunId = added.JobId;
            Task.State = added.State == "Queued" ? CoordinationTaskState.Queued : CoordinationTaskState.Scheduled;
            Task.ProgressPercent = 0;
            Task.LastError = "";
            Task.ResultSummary = "";
            Task.CurrentStage = "Ожидание фонового исполнителя";
            Task.CurrentModelOrTest = "";
            _store.Save(Task);
        });
        if (queued.JobId != item.JobId)
        {
            Status = "Этот запуск уже есть в очереди.";
            return;
        }
        Status = "Задача поставлена в фоновую очередь. Ход выполнения виден в списке задач.";
        JobQueued?.Invoke();
    }

    private void CancelOperation()
    {
        Status = "Остановка запрошена. Текущий вызов Autodesk завершится на безопасной границе.";
        Task.State = CoordinationTaskState.Cancelling;
        _cancellation?.Cancel();
        RefreshAnalysisProgress();
        CancelCommand.RaiseCanExecuteChanged();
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
