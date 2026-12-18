using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using NPlugin.Core;
using NPlugin.Core.Coordination;
using NPlugin.Manager.Services;
using NPlugin.UI.Infrastructure;

namespace NPlugin.Manager.ViewModels;

public sealed class GroupingTestVm : ViewModelBase
{
    public string TestId { get; set; }
    public string Name { get; set; }
    private bool _selected;
    public bool Selected { get => _selected; set => SetProperty(ref _selected, value); }
}

public sealed class GroupingCriterionVm : ViewModelBase
{
    public GroupingCriterion Model { get; }

    public GroupingCriterionVm(GroupingCriterion model) => Model = model;

    public GroupingCriterionKind Kind
    {
        get => Model.Kind;
        set
        {
            if (Model.Kind == value) return;
            Model.Kind = value;
            if (UsesLayer && Model.LayerLevel <= 0) Model.LayerLevel = 1;
            if (!UsesParameter) Model.StablePropertyId = "";
            OnPropertyChanged(nameof(ParameterOptionId));
            OnPropertyChanged();
            OnPropertyChanged(nameof(UsesParameter));
            OnPropertyChanged(nameof(UsesLayer));
            OnPropertyChanged(nameof(Model));
            OnPropertyChanged(nameof(AutomaticCriterion));
            OnPropertyChanged(nameof(CriterionHint));
        }
    }

    public bool UsesParameter => Kind == GroupingCriterionKind.Property || Kind == GroupingCriterionKind.CategoryAndProperties;
    public bool UsesLayer => Kind == GroupingCriterionKind.Layer;
    public bool AutomaticCriterion => !UsesParameter && !UsesLayer;
    public string CriterionHint => Kind switch
    {
        GroupingCriterionKind.Level => "Уровень объекта из NWC",
        GroupingCriterionKind.GridIntersection => "Свойство «Пересечение осей» из NWC, если оно выгружено",
        GroupingCriterionKind.Category => "Категория объекта из NWC",
        GroupingCriterionKind.Model => "Модель объекта",
        GroupingCriterionKind.Section => "Раздел со шага «Версия и модели»",
        _ => "Значение берётся из модели или результата проверки",
    };
    public IEnumerable<int> LayerLevels => Enumerable.Range(1, 8);

    public string ParameterOptionId
    {
        get => string.IsNullOrWhiteSpace(Model.StablePropertyId) && Kind == GroupingCriterionKind.CategoryAndProperties
            ? "none" : Model.StablePropertyId;
        set
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var property = value == "none" ? "" : value;
            if (Model.StablePropertyId == property) return;
            Model.StablePropertyId = property;
            OnPropertyChanged(nameof(Model));
        }
    }
}

public sealed class CoordinationGroupingViewModel : ViewModelBase
{
    private readonly CoordinationTask _task;
    private string _previewText;

    public ObservableCollection<GroupingCriterionVm> Criteria { get; } = new ObservableCollection<GroupingCriterionVm>();
    public ObservableCollection<CoordinationParameterOption> ParameterOptions { get; } = new ObservableCollection<CoordinationParameterOption>();
    public ObservableCollection<GroupingTestVm> Tests { get; } = new ObservableCollection<GroupingTestVm>();
    public Dictionary<GroupingCriterionKind, string> Kinds { get; } = new Dictionary<GroupingCriterionKind, string>
    {
        [GroupingCriterionKind.Layer] = "Слой", [GroupingCriterionKind.CategoryAndProperties] = "Категория и свойства",
        [GroupingCriterionKind.Level] = "Уровень", [GroupingCriterionKind.GridIntersection] = "Пересечение осей",
        [GroupingCriterionKind.Model] = "Модель", [GroupingCriterionKind.Section] = "Раздел",
        [GroupingCriterionKind.Zone] = "Зона", [GroupingCriterionKind.System] = "Система",
        [GroupingCriterionKind.Category] = "Категория", [GroupingCriterionKind.Property] = "Свойство",
        [GroupingCriterionKind.Responsible] = "Ответственный", [GroupingCriterionKind.CommonElement] = "Общий элемент",
        [GroupingCriterionKind.Distance] = "Расстояние",
    };
    public string PreviewText { get => _previewText; private set => SetProperty(ref _previewText, value); }

    public bool Enabled { get => _task.GroupingEnabled; set { if (_task.GroupingEnabled == value) return; _task.GroupingEnabled = value; OnPropertyChanged(); ShowConfigurationPreview(); } }
    public bool PriorityA { get => _task.Grouping.PrioritySide == GroupingPrioritySide.SelectionA; set { if (value) _task.Grouping.PrioritySide = GroupingPrioritySide.SelectionA; OnPropertyChanged(); OnPropertyChanged(nameof(PriorityB)); } }
    public bool PriorityB { get => _task.Grouping.PrioritySide == GroupingPrioritySide.SelectionB; set { if (value) _task.Grouping.PrioritySide = GroupingPrioritySide.SelectionB; OnPropertyChanged(); OnPropertyChanged(nameof(PriorityA)); } }
    public bool IncludeRunDate { get => _task.Grouping.IncludeRunDateInName; set { _task.Grouping.IncludeRunDateInName = value; OnPropertyChanged(); } }
    public string RunDateText { get => _task.Grouping.RunDateText; set { _task.Grouping.RunDateText = value; OnPropertyChanged(); } }
    public string CustomLabel { get => _task.Grouping.CustomLabel; set { _task.Grouping.CustomLabel = value; OnPropertyChanged(); } }
    public bool Preserve { get => _task.Grouping.PreserveExistingGroups; set { _task.Grouping.PreserveExistingGroups = value; if (!value) _task.Grouping.AppendExistingGroups = false; OnPropertyChanged(); OnPropertyChanged(nameof(Append)); } }
    public bool Append { get => _task.Grouping.AppendExistingGroups; set { _task.Grouping.AppendExistingGroups = value && Preserve; OnPropertyChanged(); } }
    public bool Other { get => _task.Grouping.CollectOther; set { _task.Grouping.CollectOther = value; OnPropertyChanged(); } }
    public bool IncludeNew { get => Has(NativeClashStatus.New); set => Set(NativeClashStatus.New, value); }
    public bool IncludeActive { get => Has(NativeClashStatus.Active); set => Set(NativeClashStatus.Active, value); }
    public bool IncludeReviewed { get => Has(NativeClashStatus.Reviewed); set => Set(NativeClashStatus.Reviewed, value); }
    public bool IncludeApproved { get => Has(NativeClashStatus.Approved); set => Set(NativeClashStatus.Approved, value); }
    public bool IncludeResolved { get => Has(NativeClashStatus.Resolved); set => Set(NativeClashStatus.Resolved, value); }

    public RelayCommand AddCriterionCommand { get; }
    public RelayCommand RemoveCriterionCommand { get; }
    public RelayCommand PreviewCommand { get; }
    public RelayCommand SelectAllCommand { get; }

    public CoordinationGroupingViewModel(CoordinationTask task)
    {
        _task = task;
        foreach (var criterion in task.Grouping.Criteria ?? new List<GroupingCriterion>()) RegisterCriterion(criterion);
        SetSharedParameters(task.SharedParameters);
        if (string.IsNullOrWhiteSpace(task.Grouping.RunDateText)) task.Grouping.RunDateText = DateTime.Now.ToString("yyyy-MM-dd");
        AddCriterionCommand = new RelayCommand(_ => { AddCriterion(); Enabled = true; });
        RemoveCriterionCommand = new RelayCommand(parameter => RemoveCriterion(parameter as GroupingCriterionVm));
        PreviewCommand = new RelayCommand(_ => Preview());
        SelectAllCommand = new RelayCommand(_ =>
        {
            foreach (var test in Tests) test.Selected = true;
            Enabled = true;
            ShowConfigurationPreview();
        });
        if (Criteria.Count == 0) AddCriterion();
        RefreshTests();
    }

    public void RefreshTests()
    {
        var selected = new HashSet<string>(_task.Grouping.TestIds ?? new List<string>(), StringComparer.Ordinal);
        Tests.Clear();
        foreach (var test in _task.Tests.Where(test => test.State != ClashPlanState.Excluded))
        {
            var item = new GroupingTestVm { TestId = test.TestId, Name = test.DisplayName, Selected = selected.Count == 0 || selected.Contains(test.TestId) };
            item.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(GroupingTestVm.Selected)) Enabled = true;
            };
            Tests.Add(item);
        }
        ShowConfigurationPreview();
    }

    private void ShowConfigurationPreview()
    {
        var criteria = Criteria.Select(item =>
        {
            var label = Kinds.TryGetValue(item.Kind, out var translated) ? translated : item.Kind.ToString();
            var option = ParameterOptions.FirstOrDefault(entry => entry.Id == item.Model.StablePropertyId);
            return item.UsesParameter && option != null ? label + " · " + option.Label : label;
        }).ToList();
        var selected = Tests.Where(item => item.Selected).ToList();
        var nameParts = new List<string>();
        nameParts.AddRange(criteria.Select(label => "[" + label + "]"));
        if (IncludeRunDate && !string.IsNullOrWhiteSpace(RunDateText)) nameParts.Add(RunDateText);
        if (!string.IsNullOrWhiteSpace(CustomLabel)) nameParts.Add(CustomLabel);
        var lines = new List<string>
        {
            Enabled ? "Группировка включена" : "Группировка выключена и при запуске не выполняется",
            "Сторона " + (PriorityA ? "А" : "Б"),
            criteria.Count == 0 ? "Критерии не заданы" : string.Join(" → ", criteria),
            "Шаблон имени  " + string.Join("_", nameParts),
            selected.Count == 0 ? "Выбранных проверок нет" : "Выбрано проверок  " + selected.Count,
        };
        lines.AddRange(selected.Select(item => "• " + item.Name));
        lines.Add("Число и состав групп появятся после расчёта коллизий.");
        PreviewText = string.Join(Environment.NewLine, lines);
    }

    public void Save()
    {
        if (Criteria.Count == 0) AddCriterion();
        foreach (var item in Criteria)
        {
            if (string.IsNullOrWhiteSpace(item.Model.CriterionId)) item.Model.CriterionId = Guid.NewGuid().ToString("N");
        }
        _task.Grouping.Criteria = Criteria.Select(item => item.Model).ToList();
        _task.Grouping.TestIds = Tests.Where(test => test.Selected).Select(test => test.TestId).ToList();
        _task.GroupingEnabled = Enabled;
    }

    public void SetSharedParameters(IEnumerable<SharedParameterDefinition> definitions)
    {
        ParameterOptions.Clear();
        ParameterOptions.Add(new CoordinationParameterOption { Id = "none", Label = "Без дополнительного свойства" });
        foreach (var option in CoordinationParameterOption.Create(definitions)) ParameterOptions.Add(option);
    }

    private void AddCriterion()
    {
        RegisterCriterion(new GroupingCriterion
        {
            Kind = Criteria.Count == 0 ? GroupingCriterionKind.CategoryAndProperties : GroupingCriterionKind.Level,
        });
    }

    private void RegisterCriterion(GroupingCriterion criterion)
    {
        var item = new GroupingCriterionVm(criterion);
        item.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(GroupingCriterionVm.Kind) || args.PropertyName == nameof(GroupingCriterionVm.Model))
                Enabled = true;
        };
        Criteria.Add(item);
    }

    private void RemoveCriterion(GroupingCriterionVm criterion)
    {
        if (criterion != null) Criteria.Remove(criterion);
    }

    private void Preview()
    {
        Save();
        if (string.IsNullOrWhiteSpace(_task.ReportsRoot))
        {
            ShowConfigurationPreview();
            return;
        }
        var runs = CoordinationStorage.ReadHistory(_task);
        var latest = runs.FirstOrDefault();
        if (latest == null)
        {
            ShowConfigurationPreview();
            return;
        }
        var previousCriteria = latest.GroupingCriteria ?? new List<GroupingCriterion>();
        var results = latest.Results.Select(result => RemapCriteria(result, previousCriteria)).ToList();
        var groups = RunHistoryStore.RestoreGroupMetadata(runs);
        if (groups.Count == 0)
        {
            groups = results.Where(result => !string.IsNullOrWhiteSpace(result.GroupId))
                .GroupBy(result => result.TestId + "|" + result.GroupId)
                .Select(group => new ClashGroupRecord
                {
                    GroupId = group.First().GroupId,
                    DisplayName = group.First().GroupId,
                    TestId = group.First().TestId,
                    ResultIds = group.Select(result => result.ResultId).ToList(),
                }).ToList();
        }
        foreach (var group in groups.Where(group => !group.IsManualLocked && string.IsNullOrWhiteSpace(group.GroupKey)))
        {
            var keys = results.Where(result => result.TestId == group.TestId && group.ResultIds.Contains(result.ResultId))
                .Select(result => ClashGroupPlanner.BuildResultGroupKey(result, _task.Grouping))
                .Where(key => !string.IsNullOrWhiteSpace(key)).Distinct(StringComparer.Ordinal).ToList();
            if (keys.Count == 1) group.GroupKey = keys[0];
        }
        var preview = ClashGroupPlanner.Preview(results, groups, _task.Grouping);
        var selectedTests = new HashSet<string>(_task.Grouping.TestIds ?? new List<string>(), StringComparer.Ordinal);
        var eligible = results.Where(result => selectedTests.Contains(result.TestId) && _task.Grouping.IncludedStatuses.Contains(result.Status)).ToList();
        var missingValues = eligible.Count(result =>
        {
            var values = _task.Grouping.PrioritySide == GroupingPrioritySide.SelectionA ? result.GroupingValuesA : result.GroupingValuesB;
            return _task.Grouping.Criteria.Any(criterion => values == null || !values.ContainsKey(criterion.CriterionId));
        });
        var unchanged = preview.Groups.Where(group => group.Action == GroupAction.Unchanged).Sum(group => group.ResultIds.Count);
        var lines = new List<string>
        {
            $"Прогон {latest.RunId}: исходных результатов {results.Count}; существующих групп NWF {groups.Count}.",
            $"Новых групп: {preview.Created}; пополняется: {preview.Appended}; заменяется: {preview.Replaced}; удаляется старых: {preview.DeletedGroupIds.Count}; без изменений результатов: {unchanged}.",
            $"Other: {preview.OtherCount}; без группы: {preview.UngroupedCount}; не затрагивается результатов: {preview.UntouchedResultIds.Count}.",
        };
        if (missingValues > 0)
            lines.Add($"Нет сохранённых значений критериев у результатов: {missingValues}. Для них показан прогноз Other/без группы; Manage вычислит значения при следующем прогоне.");
        if (preview.RequiresBackup) lines.Add("Для замены существующих групп потребуется резервная копия NWF.");
        lines.AddRange(preview.Groups.Take(12).Select(group =>
            $"{ActionName(group.Action)}: {(string.IsNullOrWhiteSpace(group.DisplayName) ? group.ResultId : group.DisplayName)} — {group.ResultIds.Count}"));
        PreviewText = string.Join(Environment.NewLine, lines);
    }

    private ClashResultRecord RemapCriteria(ClashResultRecord source, IList<GroupingCriterion> previousCriteria)
    {
        var result = Json.Deserialize<ClashResultRecord>(Json.Serialize(source));
        result.GroupingValuesA = RemapValues(source.GroupingValuesA, previousCriteria);
        result.GroupingValuesB = RemapValues(source.GroupingValuesB, previousCriteria);
        return result;
    }

    private Dictionary<string, string> RemapValues(Dictionary<string, string> values, IList<GroupingCriterion> previousCriteria)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        values = values ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var criterion in _task.Grouping.Criteria)
        {
            if (previousCriteria.Count == 0 && values.TryGetValue(criterion.CriterionId, out var legacy))
                result[criterion.CriterionId] = legacy;
            if (previousCriteria.Count > 0)
            {
                var previous = previousCriteria.FirstOrDefault(item => SameCriterion(item, criterion) && values.ContainsKey(item.CriterionId));
                if (previous != null) result[criterion.CriterionId] = values[previous.CriterionId];
            }
            if (result.ContainsKey(criterion.CriterionId)) continue;
            var canonical = ClashGroupingValueKey.Canonical(criterion);
            if (!string.IsNullOrWhiteSpace(canonical) && values.TryGetValue(canonical, out var saved))
                result[criterion.CriterionId] = saved;
        }
        return result;
    }

    private static bool SameCriterion(GroupingCriterion left, GroupingCriterion right)
    {
        return left.Kind == right.Kind && left.LayerLevel == right.LayerLevel &&
               string.Equals(left.StablePropertyId, right.StablePropertyId, StringComparison.Ordinal);
    }

    private static string ActionName(GroupAction action)
    {
        switch (action)
        {
            case GroupAction.Unchanged: return "Без изменений";
            case GroupAction.Append: return "Пополнение";
            case GroupAction.Replace: return "Замена";
            case GroupAction.Other: return "Other";
            case GroupAction.Ungrouped: return "Без группы";
            case GroupAction.RequiresDecision: return "Требуется решение";
            default: return "Новая группа";
        }
    }

    private bool Has(NativeClashStatus status) => _task.Grouping.IncludedStatuses.Contains(status);
    private void Set(NativeClashStatus status, bool value)
    {
        if (value) _task.Grouping.IncludedStatuses.Add(status);
        else _task.Grouping.IncludedStatuses.Remove(status);
        OnPropertyChanged();
    }
}
