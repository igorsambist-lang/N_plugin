using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using NPlugin.Core;
using NPlugin.Core.ClashAnalysis;
using NPlugin.Core.Coordination;
using NPlugin.Manager.Services;
using NPlugin.ClashAnalysis.ML;
using NPlugin.UI.Infrastructure;

namespace NPlugin.Manager.ViewModels;

public sealed class ClashAnalysisViewModel : ViewModelBase
{
    private readonly CoordinationTaskStore _tasks;
    private readonly ClashAnalysisRunService _runs;
    private readonly ClashAnalysisPublicationService _publication;
    private readonly ClashPreviewService _preview;
    private readonly CoordinationTask _task;
    private ClashAnalysisProfile _profile = PriorityPolicyResolver.DefaultProfile();
    private RevitTopologySidecar _topology;
    private ClashAnalysisSnapshot _snapshot;
    private List<ClashAnalysisIndexRecord> _resultIndex = new List<ClashAnalysisIndexRecord>();
    private SourceRunRow _selectedSource;
    private AnalysisGroupRow _selectedGroup;
    private AnalysisGroupRow _mergeTargetGroup;
    private ClashResultRow _selectedResult;
    private CandidateRow _selectedCandidate;
    private string _selectedFilter = "Ожидают проверки";
    private string _status = "Выберите успешный RunId и запустите read-only анализ.";
    private bool _isBusy;
    private CancellationTokenSource _cancellation;
    private ClashClassification _selectedClassification;
    private ClashSeverity _selectedSeverity;
    private string _reasonCode = "";
    private string _comment = "";
    private string _evidenceReference = "";
    private string _scope = "Result";
    private bool _runAfterSearch;
    private int _currentPage = 1;
    private int _pageSize = 200;
    private int _filteredResultCount;
    private int _analysisProgress;
    private string _analysisStage = "Ожидание запуска";

    public ObservableCollection<SourceRunRow> Sources { get; } = new ObservableCollection<SourceRunRow>();
    public ObservableCollection<AnalysisGroupRow> Groups { get; } = new ObservableCollection<AnalysisGroupRow>();
    public ObservableCollection<ClashResultRow> Results { get; } = new ObservableCollection<ClashResultRow>();
    public ObservableCollection<CandidateRow> Candidates { get; } = new ObservableCollection<CandidateRow>();
    public ObservableCollection<string> Filters { get; } = new ObservableCollection<string>(new[]
    {
        "Все", "Ожидают проверки", "Критические", "Предполагаемые ложные", "Отверстия", "Без решения", "Устарели", "Нет данных", "Проверены", "Согласованные", "Решённые",
    });
    public ObservableCollection<ClashClassification> Classifications { get; } = new ObservableCollection<ClashClassification>((ClashClassification[])Enum.GetValues(typeof(ClashClassification)));
    public ObservableCollection<ClashSeverity> Severities { get; } = new ObservableCollection<ClashSeverity>((ClashSeverity[])Enum.GetValues(typeof(ClashSeverity)));

    public string ProjectId => _task.ProjectId;
    public string TaskName => _task.Name;
    public string ModelText => _snapshot?.Manifest == null ? "Правила · ML не обучена" : _snapshot.Manifest.DecisionBasis;
    public string ProfileText => _profile.ProfileId + " · v" + _profile.Version;
    public string TopologyText => _topology == null ? "Revit sidecar не загружен" : $"Sidecar: {_topology.Elements.Count} элементов · {_topology.SourceRunId}";
    public string AnalysisRunText => _snapshot == null ? "AnalysisRunId ещё не создан" : _snapshot.Manifest.AnalysisRunId + " · " + _snapshot.Manifest.State;
    public string ActualText => _snapshot == null ? "Актуальность не проверена" : _snapshot.Manifest.State == ClashAnalysisState.Stale ? "Устарел: " + _snapshot.Manifest.LastError : "Снимок проверен для " + _snapshot.Manifest.SourceRunId;
    public string Summary => _snapshot == null ? "" : $"Результатов: {_resultIndex.Count}; групп: {_snapshot.Groups.Count}; ожидают: {_resultIndex.Count(item => item.ReviewState == ReviewState.Pending)}; активных: {_resultIndex.Count(item => item.IsActive)}; решённых: {_resultIndex.Count(item => item.IsResolved)}";

    public SourceRunRow SelectedSource { get => _selectedSource; set { if (SetProperty(ref _selectedSource, value)) LoadLatest(); } }
    public AnalysisGroupRow SelectedGroup { get => _selectedGroup; set { if (SetProperty(ref _selectedGroup, value)) RefreshResults(true); } }
    public AnalysisGroupRow MergeTargetGroup { get => _mergeTargetGroup; set => SetProperty(ref _mergeTargetGroup, value); }
    public ClashResultRow SelectedResult
    {
        get => _selectedResult;
        set
        {
            if (!SetProperty(ref _selectedResult, value)) return;
            if (value != null)
            {
                SelectedClassification = value.Result.EffectiveClassification;
                SelectedSeverity = value.Result.EffectiveSeverity;
                ReasonCode = value.Result.Review.ReasonCode;
                Comment = value.Result.Review.Comment;
                EvidenceReference = value.Result.Review.EvidenceReference;
                Scope = value.Result.Review.Scope;
            }
            RefreshCandidates();
        }
    }
    public CandidateRow SelectedCandidate { get => _selectedCandidate; set => SetProperty(ref _selectedCandidate, value); }
    public string SelectedFilter { get => _selectedFilter; set { if (SetProperty(ref _selectedFilter, value)) RefreshResults(true); } }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public int AnalysisProgress { get => _analysisProgress; private set => SetProperty(ref _analysisProgress, value); }
    public string AnalysisStage { get => _analysisStage; private set => SetProperty(ref _analysisStage, value); }
    public bool IsBusy { get => _isBusy; private set => SetProperty(ref _isBusy, value); }
    public ClashClassification SelectedClassification { get => _selectedClassification; set => SetProperty(ref _selectedClassification, value); }
    public ClashSeverity SelectedSeverity { get => _selectedSeverity; set => SetProperty(ref _selectedSeverity, value); }
    public string ReasonCode { get => _reasonCode; set => SetProperty(ref _reasonCode, value); }
    public string Comment { get => _comment; set => SetProperty(ref _comment, value); }
    public string EvidenceReference { get => _evidenceReference; set => SetProperty(ref _evidenceReference, value); }
    public string Scope { get => _scope; set => SetProperty(ref _scope, value); }
    public bool RunAfterSearch
    {
        get => _runAfterSearch;
        set
        {
            if (!SetProperty(ref _runAfterSearch, value)) return;
            var current = _tasks.Get(_task.TaskId) ?? _task;
            current.RunAnalysisAfterSuccessfulRun = value;
            _tasks.Save(current);
            _task.RunAnalysisAfterSuccessfulRun = value;
        }
    }

    public int[] PageSizes { get; } = { 100, 200, 500, 1000 };
    public int CurrentPage { get => _currentPage; private set { if (SetProperty(ref _currentPage, value)) OnPropertyChanged(nameof(PageText)); } }
    public int FilteredResultCount { get => _filteredResultCount; private set => SetProperty(ref _filteredResultCount, value); }
    public int TotalPages => Math.Max(1, (int)Math.Ceiling(FilteredResultCount / (double)PageSize));
    public string PageText => Snapshot == null ? "Нет загруженного анализа" :
        $"Страница {CurrentPage}/{TotalPages} · показано {Results.Count} из {FilteredResultCount}";
    public int PageSize
    {
        get => _pageSize;
        set { if (value > 0 && SetProperty(ref _pageSize, value)) RefreshResults(true); }
    }

    public RelayCommand RunCommand { get; }
    public RelayCommand ResumeCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand RefreshCommand { get; }
    public RelayCommand ConfirmClassCommand { get; }
    public RelayCommand ConfirmGroupCommand { get; }
    public RelayCommand ConfirmFilteredCommand { get; }
    public RelayCommand CheckGroupCommand { get; }
    public RelayCommand ApproveGroupCommand { get; }
    public RelayCommand SplitGroupCommand { get; }
    public RelayCommand MergeGroupCommand { get; }
    public RelayCommand ConfirmRealCommand { get; }
    public RelayCommand AuthorizeExceptionCommand { get; }
    public RelayCommand RequestOpeningCommand { get; }
    public RelayCommand DeferCommand { get; }
    public RelayCommand ResetCommand { get; }
    public RelayCommand UndoCommand { get; }
    public RelayCommand RedoCommand { get; }
    public RelayCommand ApproveCandidateCommand { get; }
    public RelayCommand RejectCandidateCommand { get; }
    public RelayCommand PreviewCommand { get; }
    public RelayCommand DesktopPreviewCommand { get; }
    public RelayCommand ClearPreviewCommand { get; }
    public RelayCommand PublishCommand { get; }
    public RelayCommand PublishGroupCommand { get; }
    public RelayCommand PublishFilteredCommand { get; }
    public RelayCommand ExportCommand { get; }
    public RelayCommand OpenReportCommand { get; }
    public RelayCommand OpenNwfCommand { get; }
    public RelayCommand ImportProfileCommand { get; }
    public RelayCommand EditProfileCommand { get; }
    public RelayCommand ImportTopologyCommand { get; }
    public RelayCommand ExportProfileCommand { get; }
    public RelayCommand RestoreProfileCommand { get; }
    public RelayCommand TrainShadowCommand { get; }
    public RelayCommand RollbackShadowCommand { get; }
    public RelayCommand PreviousPageCommand { get; }
    public RelayCommand NextPageCommand { get; }

    public ClashAnalysisViewModel(CoordinationTask task, CoordinationTaskStore tasks = null, ClashAnalysisRunService runs = null)
    {
        _task = task ?? throw new ArgumentNullException(nameof(task));
        _tasks = tasks ?? CoordinationTaskStore.Default;
        _runs = runs ?? new ClashAnalysisRunService(_tasks);
        _publication = new ClashAnalysisPublicationService(_runs);
        _preview = new ClashPreviewService(_runs);
        _runAfterSearch = task.RunAnalysisAfterSuccessfulRun;
        RunCommand = new RelayCommand(async _ => await Run(), _ => SelectedSource != null && !IsBusy);
        ResumeCommand = new RelayCommand(async _ => await Resume(), _ => SelectedSource != null && !IsBusy);
        CancelCommand = new RelayCommand(_ => _cancellation?.Cancel(), _ => IsBusy);
        RefreshCommand = new RelayCommand(_ => LoadLatest(), _ => SelectedSource != null && !IsBusy);
        ConfirmClassCommand = new RelayCommand(_ => ApplySelected("ConfirmClassification"), _ => SelectedResult != null && !IsBusy);
        ConfirmGroupCommand = new RelayCommand(_ => ApplyGroup(), _ => SelectedGroup?.Group != null && !IsBusy);
        ConfirmFilteredCommand = new RelayCommand(_ => ApplyFiltered(), _ => Snapshot != null && !IsBusy);
        CheckGroupCommand = new RelayCommand(_ => CheckGroup(), _ => SelectedGroup?.Group != null && !IsBusy);
        ApproveGroupCommand = new RelayCommand(_ => ApproveGroup(), _ => SelectedGroup?.Group != null && !IsBusy);
        SplitGroupCommand = new RelayCommand(_ => ApplySelected("SplitGroup"), _ => SelectedResult != null && !IsBusy);
        MergeGroupCommand = new RelayCommand(_ => MergeGroup(), _ => SelectedResult != null && MergeTargetGroup?.Group != null && !IsBusy);
        ConfirmRealCommand = new RelayCommand(_ => ApplySelected("ConfirmReal", ClashClassification.ActionableReal), _ => SelectedResult != null && !IsBusy);
        AuthorizeExceptionCommand = new RelayCommand(_ => ApplySelected("AuthorizeException", SelectedClassification), _ => SelectedResult != null && !IsBusy);
        RequestOpeningCommand = new RelayCommand(_ => ApplySelected("RequestOpening", ClashClassification.PlannedOpening), _ => SelectedResult != null && !IsBusy);
        DeferCommand = new RelayCommand(_ => ApplySelected("Defer"), _ => SelectedResult != null && !IsBusy);
        ResetCommand = new RelayCommand(_ => ApplySelected("Reset"), _ => SelectedResult != null && !IsBusy);
        UndoCommand = new RelayCommand(_ => Undo(), _ => Snapshot != null && !IsBusy);
        RedoCommand = new RelayCommand(_ => Redo(), _ => Snapshot != null && !IsBusy);
        ApproveCandidateCommand = new RelayCommand(_ => ApplySelected("ApproveCandidate", ClashClassification.ActionableReal, SelectedCandidate?.Candidate.CandidateId),
            _ => SelectedResult != null && SelectedCandidate != null && !IsBusy);
        RejectCandidateCommand = new RelayCommand(_ => ApplySelected("RejectCandidate", null, SelectedCandidate?.Candidate.CandidateId),
            _ => SelectedResult != null && SelectedCandidate != null && !IsBusy);
        PreviewCommand = new RelayCommand(_ => Preview(), _ => SelectedResult != null && SelectedCandidate != null && !IsBusy);
        DesktopPreviewCommand = new RelayCommand(_ =>
        {
            if (SelectedCandidate != null) new Views.ClashSchematicPreviewWindow(Candidates, SelectedCandidate.Candidate.CandidateId).ShowDialog();
        }, _ => SelectedResult != null && SelectedCandidate != null && !IsBusy);
        ClearPreviewCommand = new RelayCommand(_ => ClearPreview());
        PublishCommand = new RelayCommand(async _ => await Publish(), _ => SelectedResult != null && !IsBusy);
        PublishGroupCommand = new RelayCommand(async _ => await PublishGroup(), _ => SelectedGroup?.Group != null && !IsBusy);
        PublishFilteredCommand = new RelayCommand(async _ => await PublishFiltered(), _ => Snapshot != null && !IsBusy);
        ExportCommand = new RelayCommand(_ => Export(), _ => Snapshot != null && !IsBusy);
        OpenReportCommand = new RelayCommand(_ => OpenReport(), _ => Snapshot != null);
        OpenNwfCommand = new RelayCommand(_ => OpenNwf());
        ImportProfileCommand = new RelayCommand(_ => ImportProfile(), _ => !IsBusy);
        EditProfileCommand = new RelayCommand(_ => EditProfile(), _ => !IsBusy);
        ImportTopologyCommand = new RelayCommand(_ => ImportTopology(), _ => !IsBusy && SelectedSource != null);
        ExportProfileCommand = new RelayCommand(_ => ExportProfile());
        RestoreProfileCommand = new RelayCommand(_ => { _profile = PriorityPolicyResolver.DefaultProfile(); OnPropertyChanged(nameof(ProfileText)); Status = "Восстановлен исходный профиль; абсолютные ограничения релиза сохранены."; }, _ => !IsBusy);
        TrainShadowCommand = new RelayCommand(async _ => await TrainShadow(), _ => !IsBusy);
        RollbackShadowCommand = new RelayCommand(_ =>
        {
            new LocalModelRegistry(LocalModelRegistry.DefaultRoot).RollbackShadow(_task.ProjectId, Environment.UserName);
            Status = "Shadow-модель отключена; правила и существующие решения не изменены.";
        }, _ => !IsBusy);
        PreviousPageCommand = new RelayCommand(_ => ChangePage(-1), _ => CurrentPage > 1 && !IsBusy);
        NextPageCommand = new RelayCommand(_ => ChangePage(1), _ => CurrentPage < TotalPages && !IsBusy);
        RefreshSources();
    }

    public ClashAnalysisSnapshot Snapshot { get => _snapshot; private set => SetProperty(ref _snapshot, value); }

    private void RefreshSources()
    {
        try
        {
            Sources.Clear();
            foreach (var source in _runs.Sources(_task)) Sources.Add(new SourceRunRow(source));
            SelectedSource = Sources.FirstOrDefault(item => item.Source.IsComplete) ?? Sources.FirstOrDefault();
            if (SelectedSource == null) Status = "Нет успешного RunId. Перейдите к настройке задачи и выполните поиск коллизий.";
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    private void LoadLatest()
    {
        if (SelectedSource == null || IsBusy) return;
        try
        {
            SetSnapshot(_runs.Latest(_task, SelectedSource.Source.RunId));
            if (Snapshot == null) Status = "Для этого RunId анализ ещё не выполнялся.";
            else Status = "Загружен " + Snapshot.Manifest.AnalysisRunId + ". Журнал и решения доступны локально.";
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    private async Task Run()
    {
        if (SelectedSource == null) return;
        IsBusy = true;
        _cancellation = new CancellationTokenSource();
        try
        {
            Status = "Валидация неизменяемого исходного пакета и запуск правил…";
            if (_topology != null && (_topology.ProjectId != _task.ProjectId || _topology.SourceRunId != SelectedSource.Source.RunId))
                throw new InvalidDataException("Sidecar относится к другому ProjectId/RunId.");
            var snapshot = await _runs.RunAsync(_task, SelectedSource.Source.RunId, _profile, _cancellation.Token, _topology,
                new Progress<ClashAnalysisRunManifest>(ReportProgress));
            SetSnapshot(snapshot);
            Status = "Анализ готов к согласованию. Координаты не сгенерированы; решения координатора не означают исполнение.";
        }
        catch (OperationCanceledException) { Status = "Анализ отменён; промежуточный AnalysisRunId сохранён как Cancelled."; }
        catch (Exception ex) { Status = ex.Message; }
        finally
        {
            _cancellation.Dispose();
            _cancellation = null;
            IsBusy = false;
        }
    }

    private async Task Resume()
    {
        if (SelectedSource == null) return;
        IsBusy = true;
        _cancellation = new CancellationTokenSource();
        try
        {
            Status = "Повторная проверка исходных хешей и возобновление последнего Cancelled/Failed AnalysisRunId…";
            var snapshot = await _runs.ResumeAsync(_task, SelectedSource.Source.RunId, _cancellation.Token, _topology,
                new Progress<ClashAnalysisRunManifest>(ReportProgress));
            SetSnapshot(snapshot);
            Status = "Анализ " + snapshot.Manifest.AnalysisRunId + " возобновлен и готов к согласованию; создан новый запуск поиска не требовался.";
        }
        catch (OperationCanceledException) { Status = "Возобновление отменено; тот же AnalysisRunId сохранён как Cancelled."; }
        catch (Exception ex) { Status = ex.Message; }
        finally
        {
            _cancellation.Dispose();
            _cancellation = null;
            IsBusy = false;
        }
    }

    private void ReportProgress(ClashAnalysisRunManifest manifest)
    {
        AnalysisProgress = manifest.ProgressPercent;
        AnalysisStage = manifest.CurrentStage;
        Status = manifest.CurrentStage + " · " + manifest.ProgressPercent + "%";
    }

    private void ApplySelected(string kind, ClashClassification? classification = null, string candidateId = null)
    {
        if (SelectedResult == null) return;
        Apply(kind, new List<ClashResultRow> { SelectedResult }, classification, candidateId);
    }

    private void CheckGroup()
    {
        if (Snapshot == null || SelectedGroup?.Group == null) return;
        try
        {
            var full = _runs.Load(_task, Snapshot.Manifest.SourceRunId, Snapshot.Manifest.AnalysisRunId, reconcile: false);
            var geometry = _runs.CachedGeometry(_task, full);
            var plan = new GroupCompatibilityPlanner().Find(SelectedGroup.Group, full, geometry, CancellationToken.None);
            full.GroupPlans.RemoveAll(item => item.GroupId == plan.GroupId);
            full.GroupPlans.Add(plan);
            _runs.Store(_task, Snapshot.Manifest.SourceRunId).Save(full);
            SetSnapshot(full);
            Status = "План группы: " + plan.State + "; комбинаций: " + plan.CombinationsEvaluated + "; полный перебор исчерпан: " + plan.SearchExhausted + ".";
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    private void MergeGroup()
    {
        if (MergeTargetGroup?.Group == null || SelectedResult == null) return;
        if (SelectedResult.Result.AnalyticalGroupId == MergeTargetGroup.Group.GroupId)
        {
            Status = "Результат уже находится в целевой группе.";
            return;
        }
        Apply("MergeGroups", new List<ClashResultRow> { SelectedResult }, null, MergeTargetGroup.Group.GroupId);
    }

    private void ApproveGroup()
    {
        if (Snapshot == null || SelectedGroup?.Group == null) return;
        var plan = Snapshot.GroupPlans.Where(item => item.GroupId == SelectedGroup.Group.GroupId && item.State == "Compatible")
            .OrderByDescending(item => item.CombinationsEvaluated).FirstOrDefault();
        if (plan == null) { Status = "Сначала выполните проверку совместимости группы."; return; }
        var full = _runs.Load(_task, Snapshot.Manifest.SourceRunId, Snapshot.Manifest.AnalysisRunId, reconcile: false);
        var rows = full.Results.Where(item => SelectedGroup.Group.ResultIds.Contains(item.ResultId)).Select(item => new ClashResultRow(item)).ToList();
        if (MessageBox.Show("Утвердить совместимый план для фиксированных ResultId: " + rows.Count + "? Нативные статусы не изменятся.",
                "Совместное решение", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Apply("ApproveGroup", rows, null, plan.PlanId);
    }

    private void ApplyGroup()
    {
        if (SelectedGroup?.Group == null || Snapshot == null) return;
        var members = _resultIndex.Where(item => SelectedGroup.Group.ResultIds.Contains(item.ResultId)).ToList();
        var eligible = members.Where(item => !item.IsStale && item.ReviewState != ReviewState.Stale && item.ReviewState != ReviewState.Conflict).ToList();
        if (eligible.Count == 0) { Status = "В группе нет актуальных однозначных результатов для массового действия."; return; }
        if (MessageBox.Show("Подтвердить класс для фиксированного списка: " + eligible.Count + " результатов? Исключены устаревшие/конфликтные: " + (members.Count - eligible.Count) + ".",
                "Групповое согласование", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        ApplyIndexes("ConfirmClassification", eligible, SelectedClassification);
    }

    private void ApplyFiltered()
    {
        if (Snapshot == null) return;
        var members = CurrentFilterIndexes();
        var eligible = members.Where(item => !item.IsStale && item.ReviewState != ReviewState.Stale && item.ReviewState != ReviewState.Conflict).ToList();
        if (eligible.Count == 0) { Status = "В текущем фильтре нет актуальных однозначных результатов для массового действия."; return; }
        if (MessageBox.Show("Подтвердить класс для фиксированного списка текущего фильтра: " + eligible.Count + " результатов? Исключены устаревшие/конфликтные: " + (members.Count - eligible.Count) + ".",
                "Согласование фильтра", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        ApplyIndexes("ConfirmClassification", eligible, SelectedClassification);
    }

    private void Apply(string kind, List<ClashResultRow> rows, ClashClassification? classification, string candidateId = null)
    {
        ApplyAction(kind, rows.Select(row => row.Result.ResultId).ToList(),
            rows.ToDictionary(row => row.Result.ResultId, row => row.Result.Revision, StringComparer.Ordinal), classification, candidateId);
    }

    private void ApplyIndexes(string kind, List<ClashAnalysisIndexRecord> rows, ClashClassification? classification, string candidateId = null)
    {
        ApplyAction(kind, rows.Select(row => row.ResultId).ToList(),
            rows.ToDictionary(row => row.ResultId, row => row.Revision, StringComparer.Ordinal), classification, candidateId);
    }

    private void ApplyAction(string kind, List<string> ids, Dictionary<string, int> revisions, ClashClassification? classification, string candidateId = null)
    {
        if (Snapshot == null || ids.Count == 0) return;
        try
        {
            var action = new ReviewAction
            {
                Kind = kind,
                ResultIds = ids,
                ExpectedRevisions = revisions,
                Classification = classification ?? (kind == "ConfirmClassification" ? SelectedClassification : (ClashClassification?)null),
                CandidateId = candidateId ?? "",
                Severity = SelectedSeverity,
                ReasonCode = ReasonCode,
                Comment = Comment,
                EvidenceReference = EvidenceReference,
                Scope = Scope,
                Author = Environment.UserName,
            };
            var store = _runs.Store(_task, Snapshot.Manifest.SourceRunId);
            SetSnapshot(new ClashReviewService(store).Apply(Snapshot.Manifest.ProjectId, Snapshot.Manifest.SourceRunId, Snapshot.Manifest.AnalysisRunId, action));
            Status = kind == "AuthorizeException"
                ? "Исключение подтверждено локально и ожидает явной публикации Approved. Активная выдача пока сохраняет результат."
                : "Решение записано в append-only журнал для фиксированного списка ID: " + ids.Count + ".";
        }
        catch (Exception ex) { Status = ex.Message; LoadLatest(); }
    }

    private void Undo()
    {
        if (Snapshot == null) return;
        try
        {
            var store = _runs.Store(_task, Snapshot.Manifest.SourceRunId);
            SetSnapshot(store.Undo(Snapshot.Manifest.ProjectId, Snapshot.Manifest.SourceRunId, Snapshot.Manifest.AnalysisRunId,
                _resultIndex.ToDictionary(item => item.ResultId, item => item.Revision, StringComparer.Ordinal), Environment.UserName));
            Status = "Последнее поддерживаемое действие отменено; checkpoint и новая ревизия сохранены в журнале.";
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    private void Redo()
    {
        if (Snapshot == null) return;
        try
        {
            var store = _runs.Store(_task, Snapshot.Manifest.SourceRunId);
            SetSnapshot(store.Redo(Snapshot.Manifest.ProjectId, Snapshot.Manifest.SourceRunId, Snapshot.Manifest.AnalysisRunId,
                _resultIndex.ToDictionary(item => item.ResultId, item => item.Revision, StringComparer.Ordinal), Environment.UserName));
            Status = "Действие повторено с новым ActionId и полной проверкой ограничений.";
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    private async Task Publish()
    {
        if (SelectedResult != null) await PublishIds(new[] { SelectedResult.Result.ResultId });
    }

    private async Task PublishGroup()
    {
        if (Snapshot == null || SelectedGroup?.Group == null) return;
        var members = _runs.Load(_task, Snapshot.Manifest.SourceRunId, Snapshot.Manifest.AnalysisRunId, reconcile: false).Results
            .Where(item => SelectedGroup.Group.ResultIds.Contains(item.ResultId)).ToList();
        var ids = ClashBulkSelection.PendingPublication(members).Select(item => item.ResultId).ToList();
        if (ids.Count == 0) { Status = "В группе нет авторизованных исключений, ожидающих публикации."; return; }
        Status = "Фиксированный список к публикации: " + ids.Count + "; исключено неподходящих/устаревших: " + (members.Count - ids.Count) + ".";
        await PublishIds(ids);
    }

    private async Task PublishFiltered()
    {
        if (Snapshot == null) return;
        var indexes = CurrentFilterIndexes();
        var selectedIds = new HashSet<string>(indexes.Select(item => item.ResultId), StringComparer.Ordinal);
        var members = _runs.Load(_task, Snapshot.Manifest.SourceRunId, Snapshot.Manifest.AnalysisRunId, reconcile: false).Results
            .Where(item => selectedIds.Contains(item.ResultId)).ToList();
        var ids = ClashBulkSelection.PendingPublication(members).Select(item => item.ResultId).ToList();
        if (ids.Count == 0) { Status = "В текущем фильтре нет полных авторизованных исключений, ожидающих публикации."; return; }
        Status = "Фиксированный список текущего фильтра к публикации: " + ids.Count + "; исключено неподходящих/неполных/устаревших: " + (members.Count - ids.Count) + ".";
        await PublishIds(ids);
    }

    private async Task PublishIds(IEnumerable<string> resultIds)
    {
        if (Snapshot == null) return;
        IsBusy = true;
        try
        {
            var preview = _publication.Preview(_task, Snapshot.Manifest.SourceRunId, Snapshot.Manifest.AnalysisRunId, resultIds.ToList());
            if (preview.Items.Count == 0) { Status = "Результаты уже синхронизированы."; return; }
            var text = "Будут изменены только отдельные результаты Clash Detective из фиксированного списка.\n\n" +
                       "Количество: " + preview.Items.Count + "\nResultId: " + string.Join(", ", preview.Items.Take(5).Select(item => item.ResultId)) +
                       (preview.Items.Count > 5 ? "\n…" : "") +
                       "\nNWF: " + preview.WorkingNwfPath + "\nSHA-256: " + preview.WorkingNwfSha256 +
                       "\n\nСоздаются резервная копия и журнал; после записи выполняется повторное чтение каждого результата.";
            if (MessageBox.Show(text, "Предпросмотр публикации", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            var result = await _publication.PublishAsync(_task, preview, CancellationToken.None);
            SetSnapshot(_runs.Load(_task, preview.SourceRunId, preview.AnalysisRunId, reconcile: false));
            Status = result.State == "Synchronized"
                ? $"Approved записаны и перечитаны: {result.Synchronized}. Результаты исключены из активной выдачи и сохранены в полном архиве/реестре «Согласованные»."
                : "PendingSync: запись не подтверждена. Результат остаётся в активной выдаче; подробности в status-sync.";
        }
        catch (Exception ex)
        {
            Status = "Публикация не подтверждена: " + ex.Message;
            try { SetSnapshot(_runs.Load(_task, Snapshot.Manifest.SourceRunId, Snapshot.Manifest.AnalysisRunId, reconcile: false)); } catch { }
        }
        finally { IsBusy = false; }
    }

    private void Export()
    {
        try { Status = "Экспорт JSON/JSONL/HTML/XLSX/BCF: " + _runs.Export(_task, Snapshot); }
        catch (Exception ex) { Status = ex.Message; }
    }

    private void OpenReport()
    {
        if (Snapshot == null) return;
        try
        {
            var directory = _runs.Export(_task, Snapshot);
            Open(Path.Combine(directory, "report.html"));
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    private void OpenNwf()
    {
        try
        {
            if (File.Exists(_task.WorkingNwfPath)) Open(_task.WorkingNwfPath);
            else Status = "Рабочий NWF отсутствует. Анализ не создаёт и не изменяет его.";
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    private async Task TrainShadow()
    {
        IsBusy = true;
        try
        {
            using var lease = await HeavyWorkGate.AcquireAsync(CancellationToken.None);
            var result = await Task.Run(() =>
            {
                var store = _runs.Store(_task, SelectedSource.Source.RunId);
                var snapshots = store.ListAll(_task.ProjectId).Select(item => store.Load(_task.ProjectId, item.SourceRunId, item.AnalysisRunId)).ToList();
                var dataset = LearningDatasetBuilder.Build(snapshots);
                var registry = new LocalModelRegistry(LocalModelRegistry.DefaultRoot);
                var service = new MlNetTrainingService(registry);
                var trained = service.Train(dataset, _task.ProjectId, Environment.UserName);
                var severity = service.TrainSeverity(dataset, _task.ProjectId, Environment.UserName);
                registry.ActivateShadow(_task.ProjectId, trained.Manifest.ModelId, trained.Manifest.Version, Environment.UserName, "Classification");
                registry.ActivateShadow(_task.ProjectId, severity.Manifest.ModelId, severity.Manifest.Version, Environment.UserName, "Severity");
                return new { Dataset = dataset, Trained = trained, Severity = severity };
            });
            Status = $"Shadow-модель {result.Trained.Manifest.Algorithm} v{result.Trained.Manifest.Version}: разметка {result.Dataset.Rows.Count}; validation macro-F1={result.Trained.Manifest.ValidationMetrics.MacroF1:0.###}; test macro-F1={result.Trained.Manifest.TestMetrics.MacroF1:0.###}; Severity macro-F1={result.Severity.Manifest.TestMetrics.MacroF1:0.###}; покрытие={result.Trained.Manifest.TestMetrics.Coverage:P0}; очередь разметки={result.Dataset.ActiveLearningQueue.Count}; production не активирована.";
        }
        catch (Exception ex) { Status = "Обучение не выполнено: " + ex.Message; }
        finally { IsBusy = false; }
    }

    private void ImportTopology()
    {
        if (SelectedSource == null) return;
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "JSON (*.json)|*.json" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var topology = Json.Deserialize<RevitTopologySidecar>(File.ReadAllText(dialog.FileName));
            if (topology == null || topology.SchemaVersion != "1.0" || topology.ProjectId != _task.ProjectId || topology.SourceRunId != SelectedSource.Source.RunId)
                throw new InvalidDataException("Sidecar не соответствует выбранному ProjectId/RunId или schemaVersion.");
            _topology = topology;
            OnPropertyChanged(nameof(TopologyText));
            Status = "Sidecar принят для следующего AnalysisRunId. RVT hash и время будут проверены перед Verified.";
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    private void ImportProfile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "JSON (*.json)|*.json" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            ConfirmProfile(Json.Deserialize<ClashAnalysisProfile>(File.ReadAllText(dialog.FileName)));
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    private void EditProfile()
    {
        try
        {
            var editor = new Views.PriorityPolicyEditorWindow(_profile);
            if (editor.ShowDialog() == true) ConfirmProfile(editor.AcceptProfile());
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    private void ConfirmProfile(ClashAnalysisProfile profile)
    {
        if (profile == null || string.IsNullOrWhiteSpace(profile.ProfileId) || profile.Version < 1 || profile.PriorityPolicy == null)
            throw new InvalidDataException("Некорректный профиль анализа.");
        var results = Snapshot == null ? new List<AnalyticalResult>() : _runs.Load(_task, Snapshot.Manifest.SourceRunId,
            Snapshot.Manifest.AnalysisRunId, reconcile: false).Results;
        var preview = PriorityPolicyPreviewService.Evaluate(results, profile, _profile);
        if (preview.Errors.Count > 0) throw new InvalidDataException(string.Join("\n", preview.Errors));
        var nextProfileVersion = Math.Max(profile.Version, _profile.Version) + 1;
        var nextPolicyVersion = Math.Max(profile.PriorityPolicy.Version, _profile.PriorityPolicy.Version) + 1;
        var text = "Профиль будет v" + nextProfileVersion + "; политика " + preview.PolicyId + " будет v" + nextPolicyVersion +
            ".\nЭлементов: " + preview.ElementCount + "; Conditional: " + preview.ConditionalCount + "; HardLock: " + preview.HardLockCount +
            "; NoAutoProposal: " + preview.NoAutoProposalCount + "; неоднозначных: " + preview.AmbiguousCount + ".\n\nИзменения:\n" +
            (preview.Changes.Count == 0 ? "Нет изменений правил." : string.Join("\n", preview.Changes.Take(12))) +
            "\n\nСовпадения и примеры:\n" + string.Join("\n", preview.Rules.Where(item => item.MatchCount > 0).OrderByDescending(item => item.MatchCount).Take(8)
                .Select(item => item.RuleId + " · " + item.MatchCount + " · " + item.Mobility + "\n  " + string.Join("\n  ", item.Examples.Take(2))));
        if (preview.UnassignedExamples.Count > 0)
            text += "\n\nНе назначены/требуют проверки:\n" + string.Join("\n", preview.UnassignedExamples.Take(5));
        text += "\n\nАбсолютные HardLock релиза сохраняются. Применить профиль только к следующим AnalysisRunId?";
        if (MessageBox.Show(text, "Предпросмотр PriorityPolicy", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        profile.Version = nextProfileVersion;
        profile.PriorityPolicy.Version = nextPolicyVersion;
        profile.PriorityPolicy.Author = Environment.UserName;
        profile.PriorityPolicy.ApprovedAtUtc = DateTime.UtcNow;
        _profile = profile;
        OnPropertyChanged(nameof(ProfileText));
        Status = "Профиль утверждён после preview: v" + profile.Version + ", политика v" + profile.PriorityPolicy.Version +
            "; элементов в preview: " + preview.ElementCount + ". Старые AnalysisRunId не изменены.";
    }

    private void ExportProfile()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "JSON (*.json)|*.json", FileName = "clash-analysis-profile.json" };
        if (dialog.ShowDialog() != true) return;
        try { File.WriteAllText(dialog.FileName, Json.Serialize(_profile)); Status = "Профиль сохранён."; }
        catch (Exception ex) { Status = ex.Message; }
    }

    private void Preview()
    {
        try
        {
            _preview.Show(_task, Snapshot, SelectedResult.Result, SelectedCandidate.Candidate);
            Status = "Схема кандидата записана для RenderPlugin. В Manage обновите вид; исходный NWF/RVT не изменён.";
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    private void ClearPreview()
    {
        try { _preview.Clear(); Status = "Слой preview удалён для этого окна."; }
        catch (Exception ex) { Status = ex.Message; }
    }

    private void RefreshCandidates()
    {
        var selectedId = SelectedCandidate?.Candidate.CandidateId;
        Candidates.Clear();
        foreach (var candidate in SelectedResult?.Result.Candidates ?? new List<SolutionCandidate>()) Candidates.Add(new CandidateRow(candidate));
        SelectedCandidate = Candidates.FirstOrDefault(item => item.Candidate.CandidateId == selectedId) ??
            Candidates.FirstOrDefault(item => item.Candidate.GeometryValidation == ProposalValidation.VerifiedWithinSnapshot) ??
            Candidates.FirstOrDefault(item => item.Candidate.GeometryValidation == ProposalValidation.Approximate) ?? Candidates.FirstOrDefault();
    }

    public void Dispose()
    {
        _cancellation?.Cancel();
        try { _preview.Clear(); } catch (Exception ex) { Log.Warn("Clash preview cleanup: " + ex.Message); }
    }

    private void SetSnapshot(ClashAnalysisSnapshot snapshot)
    {
        var selectedResult = SelectedResult?.Result.ResultId;
        var selectedGroup = SelectedGroup?.Group?.GroupId;
        var mergeTarget = MergeTargetGroup?.Group?.GroupId;
        CurrentPage = 1;
        Snapshot = snapshot;
        _resultIndex = new List<ClashAnalysisIndexRecord>();
        if (snapshot != null)
        {
            var store = _runs.Store(_task, snapshot.Manifest.SourceRunId);
            Snapshot = store.LoadIndex(snapshot.Manifest.ProjectId, snapshot.Manifest.SourceRunId, snapshot.Manifest.AnalysisRunId);
            _resultIndex = store.ReadResultIndex(snapshot.Manifest.ProjectId, snapshot.Manifest.SourceRunId, snapshot.Manifest.AnalysisRunId);
        }
        Groups.Clear();
        Groups.Add(new AnalysisGroupRow(null));
        foreach (var group in snapshot?.Groups ?? new List<AnalyticalGroup>()) Groups.Add(new AnalysisGroupRow(group));
        SelectedGroup = Groups.FirstOrDefault(item => item.Group?.GroupId == selectedGroup) ?? Groups.FirstOrDefault();
        MergeTargetGroup = Groups.FirstOrDefault(item => item.Group?.GroupId == mergeTarget && item.Group != null) ?? Groups.FirstOrDefault(item => item.Group != null);
        RefreshResults();
        SelectedResult = Results.FirstOrDefault(item => item.Result.ResultId == selectedResult) ?? Results.FirstOrDefault();
        OnPropertyChanged(nameof(ModelText));
        OnPropertyChanged(nameof(AnalysisRunText));
        OnPropertyChanged(nameof(ActualText));
        OnPropertyChanged(nameof(Summary));
    }

    private void ChangePage(int delta)
    {
        CurrentPage = Math.Max(1, Math.Min(TotalPages, CurrentPage + delta));
        RefreshResults();
    }

    private List<ClashAnalysisIndexRecord> CurrentFilterIndexes()
    {
        if (Snapshot == null) return new List<ClashAnalysisIndexRecord>();
        IEnumerable<ClashAnalysisIndexRecord> query = _resultIndex;
        if (SelectedGroup?.Group != null)
        {
            var ids = new HashSet<string>(SelectedGroup.Group.ResultIds, StringComparer.Ordinal);
            query = query.Where(item => ids.Contains(item.ResultId));
        }
        return query.Where(MatchesFilter).ToList();
    }

    private void RefreshResults(bool resetPage = false)
    {
        if (resetPage) CurrentPage = 1;
        var selectedResult = SelectedResult?.Result.ResultId;
        Results.Clear();
        if (Snapshot == null)
        {
            FilteredResultCount = 0;
            CurrentPage = 1;
            SelectedResult = null;
            OnPropertyChanged(nameof(TotalPages));
            OnPropertyChanged(nameof(PageText));
            return;
        }
        var filtered = CurrentFilterIndexes();
        FilteredResultCount = filtered.Count;
        CurrentPage = Math.Max(1, Math.Min(TotalPages, CurrentPage));
        var ids = filtered.OrderBy(item => item.Severity).ThenBy(item => item.ResultId, StringComparer.Ordinal)
            .Skip((CurrentPage - 1) * PageSize).Take(PageSize).Select(item => item.ResultId).ToList();
        var page = _runs.Store(_task, Snapshot.Manifest.SourceRunId).ReadResults(Snapshot.Manifest.ProjectId,
            Snapshot.Manifest.SourceRunId, Snapshot.Manifest.AnalysisRunId, ids);
        foreach (var result in page) Results.Add(new ClashResultRow(result));
        SelectedResult = Results.FirstOrDefault(item => item.Result.ResultId == selectedResult) ?? Results.FirstOrDefault();
        OnPropertyChanged(nameof(TotalPages));
        OnPropertyChanged(nameof(PageText));
    }

    private bool MatchesFilter(ClashAnalysisIndexRecord result)
    {
        switch (SelectedFilter)
        {
            case "Все": return true;
            case "Ожидают проверки": return result.ReviewState == ReviewState.Pending;
            case "Критические": return result.Severity == ClashSeverity.Critical;
            case "Предполагаемые ложные": return result.Classification == ClashClassification.SuspectedFalsePositive;
            case "Отверстия": return result.Classification == ClashClassification.PlannedOpening;
            case "Без решения": return result.Disposition == ClashDisposition.NoFeasibleSolution || result.Disposition == ClashDisposition.InsufficientData || result.Disposition == ClashDisposition.DesignReview;
            case "Устарели": return result.IsStale;
            case "Нет данных": return result.MissingFeatureCount > 0 || result.HasWarnings;
            case "Проверены": return result.ReviewState == ReviewState.Confirmed || result.ReviewState == ReviewState.Edited;
            case "Согласованные": return result.IsAuthorized;
            case "Решённые": return result.IsResolved;
            default: return true;
        }
    }

    private static void Open(string path)
    {
        if (!string.IsNullOrWhiteSpace(path)) Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
    }
}

public sealed class SourceRunRow
{
    public SourceRunRow(ClashRunSnapshot source) { Source = source; }
    public ClashRunSnapshot Source { get; }
    public string Display => Source.RunId + " · " + Source.StartedAtUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm") + (Source.IsComplete ? "" : " · неполный");
    public override string ToString() => Display;
}

public sealed class AnalysisGroupRow
{
    public AnalysisGroupRow(AnalyticalGroup group) { Group = group; }
    public AnalyticalGroup Group { get; }
    public string Display => Group == null ? "Все аналитические группы" : Group.DisplayName + (Group.RequiresManualSplit ? " · требуется разбиение" : "");
    public override string ToString() => Display;
}

public sealed class ClashResultRow
{
    public ClashResultRow(AnalyticalResult result) { Result = result; }
    public AnalyticalResult Result { get; }
    public string ResultId => Result.ResultId;
    public string Elements => (Result.Record.ElementA.Identity?.DisplayName ?? Result.Record.ElementA.StableKey()) + " / " + (Result.Record.ElementB.Identity?.DisplayName ?? Result.Record.ElementB.StableKey());
    public string Classification => Result.EffectiveClassification.ToString();
    public string Severity => Result.EffectiveSeverity.ToString();
    public string Disposition => Result.Assessment.Disposition.ToString();
    public string Review => Result.Review.State + " / " + Result.Review.Resolution;
    public string NativeStatus => Result.NativeStatusBefore + " → " + Result.NativeStatusAfter;
    public string Synchronization => Result.Review.SynchronizationState;
    public string SourceGroup => Result.Record.Source.GroupId;
    public string Point => Result.Record.PointMillimeters == null ? "Нет данных" : $"X={Result.Record.PointMillimeters.X:0.###}; Y={Result.Record.PointMillimeters.Y:0.###}; Z={Result.Record.PointMillimeters.Z:0.###} мм";
    public string Reasons => string.Join("\n", Result.Assessment.Evidence.Select(item => item.RuleId + ": " + item.Message + " [" + item.Source + "]"));
    public string Warnings => string.Join("\n", Result.Record.DataWarnings.Concat(Result.Assessment.Warnings).Distinct());
    public string Quality => "Признаки: " + Result.Assessment.Features.SchemaVersion + "; пропуски: " + (Result.Assessment.Features.Missing.Count == 0 ? "нет" : string.Join(", ", Result.Assessment.Features.Missing));
    public string Shadow => Result.ShadowPrediction == null ? "Shadow: модель не активирована" :
        $"Shadow: {Result.ShadowPrediction.PredictedClassification} / {Result.ShadowPrediction.PredictedSeverity} · {Result.ShadowPrediction.ModelId} v{Result.ShadowPrediction.ModelVersion} · review={Result.ShadowPrediction.RequiresReview} · OOD={Result.ShadowPrediction.OutOfDistribution} · production не изменена";
    public string Candidates => Result.Candidates.Count == 0 ? "Кандидаты не сформированы для этой записи. Способ решения не является проверенной траекторией; причины перечислены выше." :
        string.Join("\n", Result.Candidates.Select(item => item.CandidateId + " · " + item.Kind + " · " + item.GeometryValidation + " · handoff=" + item.EligibleForExecutionHandoff));
    public string Decision => "Автор: " + Result.Review.Author + "; причина: " + Result.Review.ReasonCode + "\n" + Result.Review.Comment + "\nДоказательства: " + Result.Review.EvidenceReference;
}
