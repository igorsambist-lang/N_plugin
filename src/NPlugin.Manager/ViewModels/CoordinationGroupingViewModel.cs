using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using NPlugin.Core;
using NPlugin.Core.Coordination;
using NPlugin.UI.Infrastructure;

namespace NPlugin.Manager.ViewModels;

public sealed class GroupingTestVm : ViewModelBase
{
    public string TestId { get; set; }
    public string Name { get; set; }
    private bool _selected;
    public bool Selected { get => _selected; set => SetProperty(ref _selected, value); }
}

public sealed class CoordinationGroupingViewModel : ViewModelBase
{
    private readonly CoordinationTask _task;
    private string _previewText = "Предпросмотр использует последний сохранённый прогон этой задачи.";

    public ObservableCollection<GroupingCriterion> Criteria { get; } = new ObservableCollection<GroupingCriterion>();
    public ObservableCollection<GroupingTestVm> Tests { get; } = new ObservableCollection<GroupingTestVm>();
    public Array Kinds => Enum.GetValues(typeof(GroupingCriterionKind));
    public string PreviewText { get => _previewText; private set => SetProperty(ref _previewText, value); }

    public bool Enabled { get => _task.GroupingEnabled; set { _task.GroupingEnabled = value; OnPropertyChanged(); } }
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

    public CoordinationGroupingViewModel(CoordinationTask task)
    {
        _task = task;
        foreach (var criterion in task.Grouping.Criteria ?? new List<GroupingCriterion>()) Criteria.Add(criterion);
        if (string.IsNullOrWhiteSpace(task.Grouping.RunDateText)) task.Grouping.RunDateText = DateTime.Now.ToString("yyyy-MM-dd");
        AddCriterionCommand = new RelayCommand(_ => AddCriterion());
        RemoveCriterionCommand = new RelayCommand(parameter => RemoveCriterion(parameter as GroupingCriterion));
        PreviewCommand = new RelayCommand(_ => Preview());
        RefreshTests();
    }

    public void RefreshTests()
    {
        var selected = new HashSet<string>(_task.Grouping.TestIds ?? new List<string>(), StringComparer.Ordinal);
        Tests.Clear();
        foreach (var test in _task.Tests.Where(test => test.State != ClashPlanState.Excluded))
            Tests.Add(new GroupingTestVm { TestId = test.TestId, Name = test.DisplayName, Selected = selected.Count == 0 || selected.Contains(test.TestId) });
    }

    public void Save()
    {
        if (Criteria.Count == 0) AddCriterion();
        foreach (var criterion in Criteria)
        {
            if (string.IsNullOrWhiteSpace(criterion.CriterionId)) criterion.CriterionId = Guid.NewGuid().ToString("N");
        }
        _task.Grouping.Criteria = Criteria.ToList();
        _task.Grouping.TestIds = Tests.Where(test => test.Selected).Select(test => test.TestId).ToList();
        _task.GroupingEnabled = Enabled;
    }

    private void AddCriterion()
    {
        Criteria.Add(new GroupingCriterion
        {
            CriterionId = Guid.NewGuid().ToString("N"),
            Kind = Criteria.Count == 0 ? GroupingCriterionKind.CategoryAndProperties : GroupingCriterionKind.Level,
            StablePropertyId = "",
        });
    }

    private void RemoveCriterion(GroupingCriterion criterion)
    {
        if (criterion != null) Criteria.Remove(criterion);
    }

    private void Preview()
    {
        Save();
        if (!Directory.Exists(_task.ReportsRoot))
        {
            PreviewText = "Сохранённых прогонов пока нет. Будут созданы группы по выбранным критериям; результаты без ключа попадут в Other при включённом флаге.";
            return;
        }
        var runs = new RunHistoryStore(_task.ReportsRoot).RebuildIndex(_task.ProjectId)
            .Where(run => run.TaskId == _task.TaskId).OrderByDescending(run => run.StartedAtUtc).ToList();
        var latest = runs.FirstOrDefault();
        if (latest == null)
        {
            PreviewText = "Для этой задачи ещё нет результатов. Предпросмотр станет доступен после первого расчёта.";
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
