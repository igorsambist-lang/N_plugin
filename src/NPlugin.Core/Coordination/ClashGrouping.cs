using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace NPlugin.Core.Coordination;

public sealed class ClashPointMeters
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; }

    public double DistanceTo(ClashPointMeters other)
    {
        if (other == null) return double.PositiveInfinity;
        var x = X - other.X;
        var y = Y - other.Y;
        var z = Z - other.Z;
        return Math.Sqrt(x * x + y * y + z * z);
    }
}

public sealed class ClashElementIdentity
{
    public string ModelId { get; set; } = "";
    public string LinkInstanceId { get; set; } = "";
    public List<string> LinkInstancePath { get; set; } = new List<string>();
    public string UniqueId { get; set; } = "";
    public long? ElementId { get; set; }
    public string StableItemGuid { get; set; } = "";
    public string InstancePath { get; set; } = "";
    public string DisplayName { get; set; } = "";

    public string StableKey()
    {
        var linkPath = LinkInstancePath != null && LinkInstancePath.Count > 0 ? string.Join("/", LinkInstancePath) : LinkInstanceId;
        if (!string.IsNullOrWhiteSpace(StableItemGuid) && !string.Equals(StableItemGuid, Guid.Empty.ToString(), StringComparison.OrdinalIgnoreCase)) return "item:" + StableItemGuid;
        if (!string.IsNullOrWhiteSpace(UniqueId)) return "revit:" + ModelId + ":" + linkPath + ":" + UniqueId;
        if (!string.IsNullOrWhiteSpace(InstancePath)) return "path:" + ModelId + ":" + linkPath + ":" + InstancePath;
        return "unknown:" + ModelId + ":" + linkPath + ":" + (ElementId?.ToString() ?? "");
    }
}

public sealed class ClashResultComment
{
    public string Author { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; }
    public string Text { get; set; } = "";
}

public sealed class ClashResultRecord
{
    public string ProjectId { get; set; } = "";
    public string RunId { get; set; } = "";
    public string SourceRevision { get; set; } = "";
    public string TestId { get; set; } = "";
    public string ResultId { get; set; } = "";
    public string NativeGuid { get; set; } = "";
    public ClashKind Kind { get; set; }
    public NativeClashStatus Status { get; set; }
    public ClashElementIdentity ElementA { get; set; } = new ClashElementIdentity();
    public ClashElementIdentity ElementB { get; set; } = new ClashElementIdentity();
    public ClashPointMeters Point { get; set; }
    public double? DistanceMeters { get; set; }
    public string GroupId { get; set; } = "";
    public bool IsCritical { get; set; }
    public Dictionary<string, string> GroupingValuesA { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> GroupingValuesB { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public List<ClashResultComment> Comments { get; set; } = new List<ClashResultComment>();

    public string NormalizedPairKey()
    {
        var left = ElementA?.StableKey() ?? "";
        var right = ElementB?.StableKey() ?? "";
        return string.CompareOrdinal(left, right) <= 0 ? left + "|" + right : right + "|" + left;
    }
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GroupingCriterionKind
{
    Layer,
    CategoryAndProperties,
    Level,
    GridIntersection,
    Model,
    Section,
    Zone,
    System,
    Category,
    Property,
    Responsible,
    CommonElement,
    Distance,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GroupingPrioritySide
{
    SelectionA,
    SelectionB,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MissingGroupingValuePolicy
{
    WithoutValue,
    LeaveSeparate,
}

public sealed class GroupingCriterion
{
    public string CriterionId { get; set; } = Guid.NewGuid().ToString("N");
    public GroupingCriterionKind Kind { get; set; }
    public string StablePropertyId { get; set; } = "";
    public int LayerLevel { get; set; }
}

public static class ClashGroupingValueKey
{
    public static string Canonical(GroupingCriterion criterion)
    {
        if (criterion == null) return "";
        if (NwcSharedParameterResolver.TryGroupingGuid(criterion.StablePropertyId, out var guid))
            return "property:" + criterion.Kind + ":" + guid.ToString("D");
        switch (criterion.Kind)
        {
            case GroupingCriterionKind.CategoryAndProperties when string.IsNullOrWhiteSpace(criterion.StablePropertyId):
            case GroupingCriterionKind.Category:
                return "builtin:Category";
            case GroupingCriterionKind.Model: return "builtin:Model";
            case GroupingCriterionKind.Section: return "builtin:Section";
            case GroupingCriterionKind.Level: return "builtin:Level";
            case GroupingCriterionKind.GridIntersection: return "builtin:GridIntersection";
            case GroupingCriterionKind.Zone: return "builtin:Zone";
            case GroupingCriterionKind.System: return "builtin:System";
            case GroupingCriterionKind.Responsible: return "builtin:Responsible";
            case GroupingCriterionKind.CommonElement: return "builtin:CommonElement";
            case GroupingCriterionKind.Layer: return "builtin:Layer:" + Math.Max(1, criterion.LayerLevel);
            default: return "";
        }
    }
}

public sealed class ClashGroupRecord
{
    public string GroupId { get; set; } = "";
    public string GroupKey { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string TestId { get; set; } = "";
    public bool IsManualLocked { get; set; }
    public List<string> ResultIds { get; set; } = new List<string>();
}

public sealed class ClashGroupingOptions
{
    public List<string> TestIds { get; set; } = new List<string>();
    public List<GroupingCriterion> Criteria { get; set; } = new List<GroupingCriterion>();
    public GroupingPrioritySide PrioritySide { get; set; }
    public HashSet<NativeClashStatus> IncludedStatuses { get; set; } = new HashSet<NativeClashStatus> { NativeClashStatus.New, NativeClashStatus.Active };
    public bool PreserveExistingGroups { get; set; } = true;
    public bool AppendExistingGroups { get; set; }
    public bool CollectOther { get; set; } = true;
    public MissingGroupingValuePolicy MissingValuePolicy { get; set; }
    public bool IncludeRunDateInName { get; set; }
    public string RunDateText { get; set; } = "";
    public string CustomLabel { get; set; } = "";
    public double ProximityRadiusMeters { get; set; }
    public double MaximumGroupDiameterMeters { get; set; }
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GroupAction
{
    Unchanged,
    Create,
    Append,
    Replace,
    Other,
    Ungrouped,
    RequiresDecision,
}

public sealed class GroupAssignment
{
    public string ResultId { get; set; } = "";
    public string TestId { get; set; } = "";
    public GroupAction Action { get; set; }
    public string CompositeKey { get; set; } = "";
    public string TargetGroupId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public List<string> ResultIds { get; set; } = new List<string>();
    public string Reason { get; set; } = "";
}

public sealed class GroupingPreview
{
    public List<GroupAssignment> Groups { get; set; } = new List<GroupAssignment>();
    public List<string> UntouchedResultIds { get; set; } = new List<string>();
    public List<string> DeletedGroupIds { get; set; } = new List<string>();
    public int Created => Groups.Count(group => group.Action == GroupAction.Create || group.Action == GroupAction.Other);
    public int Appended => Groups.Count(group => group.Action == GroupAction.Append);
    public int Replaced => Groups.Count(group => group.Action == GroupAction.Replace);
    public int OtherCount => Groups.Where(group => group.Action == GroupAction.Other).Sum(group => group.ResultIds.Count);
    public int UngroupedCount => Groups.Where(group => group.Action == GroupAction.Ungrouped).Sum(group => group.ResultIds.Count);
    public int DecisionCount => Groups.Count(group => group.Action == GroupAction.RequiresDecision);
    public bool RequiresBackup => !PreserveExisting && (Replaced > 0 || DeletedGroupIds.Count > 0);
    public bool PreserveExisting { get; set; }
}

public static class ClashGroupPlanner
{
    public static GroupingPreview Preview(IEnumerable<ClashResultRecord> results, IEnumerable<ClashGroupRecord> existingGroups,
        ClashGroupingOptions options)
    {
        if (options == null) throw new ArgumentNullException(nameof(options));
        if (options.AppendExistingGroups && !options.PreserveExistingGroups)
            throw new InvalidOperationException("Пополнение существующих групп доступно только при их сохранении.");
        var allResults = (results ?? Enumerable.Empty<ClashResultRecord>()).ToList();
        var groups = (existingGroups ?? Enumerable.Empty<ClashGroupRecord>()).ToList();
        var selectedTests = new HashSet<string>(options.TestIds ?? new List<string>(), StringComparer.Ordinal);
        var manualResultIds = new HashSet<string>(groups.Where(group => group.IsManualLocked).SelectMany(group => group.ResultIds), StringComparer.Ordinal);
        var eligible = allResults.Where(result =>
        {
            if (!selectedTests.Contains(result.TestId) || !options.IncludedStatuses.Contains(result.Status) || manualResultIds.Contains(result.ResultId))
                return false;
            if (!options.PreserveExistingGroups) return true;
            var membership = groups.Where(group => !group.IsManualLocked && group.ResultIds.Contains(result.ResultId)).ToList();
            if (membership.Count == 0) return true;
            var currentKey = BuildResultGroupKey(result, options);
            return membership.Any(group => group.GroupKey == currentKey);
        }).ToList();
        var preview = new GroupingPreview { PreserveExisting = options.PreserveExistingGroups };
        preview.UntouchedResultIds = allResults.Where(result => !eligible.Contains(result)).Select(result => result.ResultId).ToList();

        foreach (var testGroup in eligible.GroupBy(result => result.TestId))
        {
            var planned = new Dictionary<string, List<ClashResultRecord>>(StringComparer.Ordinal);
            var keys = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var result in testGroup)
            {
                var key = BuildKey(result, options, out var hasValue, out var values);
                if (!hasValue && options.MissingValuePolicy == MissingGroupingValuePolicy.LeaveSeparate)
                {
                    key += "|result:" + result.ResultId;
                    hasValue = true;
                }
                if (!hasValue)
                {
                    if (options.CollectOther) key = "other|" + result.TestId;
                    else
                    {
                        preview.Groups.Add(new GroupAssignment
                        {
                            ResultId = result.ResultId,
                            TestId = result.TestId,
                            Action = GroupAction.Ungrouped,
                            ResultIds = new List<string> { result.ResultId },
                            Reason = "Нет значения критериев группировки.",
                        });
                        continue;
                    }
                }
                if (!planned.TryGetValue(key, out var list)) planned[key] = list = new List<ClashResultRecord>();
                list.Add(result);
                keys[key] = BuildDisplayName(key, values, options, result.TestId);
            }

            foreach (var pair in planned)
            {
                var matching = groups.Where(group => !group.IsManualLocked && group.GroupKey == pair.Key).ToList();
                var containing = matching.FirstOrDefault(group => pair.Value.All(result => group.ResultIds.Contains(result.ResultId)));
                var isOther = pair.Key.StartsWith("other|", StringComparison.Ordinal);
                if (containing != null)
                {
                    preview.Groups.Add(Assignment(GroupAction.Unchanged, pair, containing.GroupId, keys[pair.Key]));
                    continue;
                }
                if (matching.Count > 1 && options.AppendExistingGroups)
                {
                    preview.Groups.Add(Assignment(GroupAction.RequiresDecision, pair, "", keys[pair.Key], "Несколько существующих групп имеют один составной ключ."));
                    continue;
                }
                if (options.PreserveExistingGroups && !options.AppendExistingGroups && matching.Count > 0)
                {
                    var existingMembers = pair.Value.Where(result => matching[0].ResultIds.Contains(result.ResultId)).ToList();
                    var newMembers = pair.Value.Where(result => !matching[0].ResultIds.Contains(result.ResultId)).ToList();
                    if (existingMembers.Count > 0)
                        preview.Groups.Add(Assignment(GroupAction.Unchanged,
                            new KeyValuePair<string, List<ClashResultRecord>>(pair.Key, existingMembers), matching[0].GroupId, keys[pair.Key]));
                    if (newMembers.Count > 0)
                        preview.Groups.Add(Assignment(isOther ? GroupAction.Other : GroupAction.Create,
                            new KeyValuePair<string, List<ClashResultRecord>>(pair.Key, newMembers), "", keys[pair.Key]));
                    continue;
                }
                if (options.PreserveExistingGroups && matching.Count == 1 && options.AppendExistingGroups)
                {
                    preview.Groups.Add(Assignment(isOther ? GroupAction.Other : GroupAction.Append, pair, matching[0].GroupId, keys[pair.Key]));
                    continue;
                }
                if (!options.PreserveExistingGroups && matching.Count > 0)
                {
                    preview.Groups.Add(Assignment(GroupAction.Replace, pair, matching[0].GroupId, keys[pair.Key]));
                    continue;
                }
                preview.Groups.Add(Assignment(isOther ? GroupAction.Other : GroupAction.Create, pair, "", keys[pair.Key]));
            }
        }
        if (!options.PreserveExistingGroups)
        {
            var retained = new HashSet<string>(preview.Groups.Select(group => group.TargetGroupId).Where(id => !string.IsNullOrWhiteSpace(id)), StringComparer.Ordinal);
            preview.DeletedGroupIds = groups.Where(group => !group.IsManualLocked && !retained.Contains(group.GroupId))
                .Select(group => group.GroupId).Distinct(StringComparer.Ordinal).ToList();
        }
        return preview;
    }

    public static string BuildCompositeKey(string testId, GroupingPrioritySide side, IEnumerable<KeyValuePair<string, string>> criteria)
    {
        return testId + "|" + side + "|" + string.Join("|", criteria.Select(pair => pair.Key + "=" + Normalize(pair.Value)));
    }

    public static string BuildResultGroupKey(ClashResultRecord result, ClashGroupingOptions options)
    {
        var key = BuildKey(result, options, out var hasValue, out _);
        if (!hasValue && options.MissingValuePolicy == MissingGroupingValuePolicy.LeaveSeparate)
            return key + "|result:" + result.ResultId;
        if (hasValue) return key;
        return options.CollectOther ? "other|" + result.TestId : "";
    }

    private static string BuildKey(ClashResultRecord result, ClashGroupingOptions options, out bool hasValue, out List<string> values)
    {
        var source = (options.PrioritySide == GroupingPrioritySide.SelectionA ? result.GroupingValuesA : result.GroupingValuesB)
                     ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        hasValue = false;
        values = new List<string>();
        var criteria = new List<KeyValuePair<string, string>>();
        foreach (var criterion in options.Criteria)
        {
            source.TryGetValue(criterion.CriterionId, out var value);
            value = Normalize(value);
            if (value.Length == 0) value = "Без значения";
            else hasValue = true;
            values.Add(value);
            criteria.Add(new KeyValuePair<string, string>(criterion.CriterionId + ":" + criterion.StablePropertyId, value));
        }
        if (options.Criteria.Count == 0) hasValue = false;
        return hasValue ? BuildCompositeKey(result.TestId, options.PrioritySide, criteria) : "";
    }

    private static string BuildDisplayName(string key, List<string> values, ClashGroupingOptions options, string testId)
    {
        var parts = key.StartsWith("other|", StringComparison.Ordinal) ? new List<string> { "Other" } : values.Where(value => value != "Без значения").ToList();
        if (options.IncludeRunDateInName && !string.IsNullOrWhiteSpace(options.RunDateText)) parts.Add(options.RunDateText);
        if (!string.IsNullOrWhiteSpace(options.CustomLabel)) parts.Add(options.CustomLabel);
        return string.Join("_", parts);
    }

    private static GroupAssignment Assignment(GroupAction action, KeyValuePair<string, List<ClashResultRecord>> pair,
        string targetId, string name, string reason = "")
    {
        return new GroupAssignment
        {
            ResultId = pair.Value.First().ResultId,
            TestId = pair.Key.StartsWith("other|", StringComparison.Ordinal) ? pair.Value.First().TestId : pair.Value.First().TestId,
            Action = action,
            CompositeKey = pair.Key,
            TargetGroupId = targetId,
            DisplayName = name,
            ResultIds = pair.Value.Select(result => result.ResultId).ToList(),
            Reason = reason,
        };
    }

    private static string Normalize(string value)
    {
        return string.Join(" ", (value ?? "").Trim().Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
    }
}

public static class ProximityGroupPlanner
{
    public static List<List<ClashResultRecord>> Build(IEnumerable<ClashResultRecord> results, double radiusMeters, double maximumDiameterMeters)
    {
        if (radiusMeters < 0 || maximumDiameterMeters < 0) throw new ArgumentOutOfRangeException(nameof(radiusMeters));
        var remaining = (results ?? Enumerable.Empty<ClashResultRecord>()).Where(result => result.Point != null)
            .OrderBy(result => result.Point.X).ThenBy(result => result.Point.Y).ThenBy(result => result.Point.Z)
            .ThenBy(result => result.ResultId, StringComparer.Ordinal).ToList();
        var groups = new List<List<ClashResultRecord>>();
        while (remaining.Count > 0)
        {
            var seed = remaining[0];
            remaining.RemoveAt(0);
            var group = new List<ClashResultRecord> { seed };
            while (true)
            {
                var candidate = remaining
                    .Where(result => group.Any(member => member.Point.DistanceTo(result.Point) <= radiusMeters))
                    .Where(result => DiameterWith(group, result) <= maximumDiameterMeters)
                    .OrderBy(result => group.Min(member => member.Point.DistanceTo(result.Point)))
                    .ThenBy(result => result.ResultId, StringComparer.Ordinal)
                    .FirstOrDefault();
                if (candidate == null) break;
                group.Add(candidate);
                remaining.Remove(candidate);
            }
            groups.Add(group);
        }
        return groups;
    }

    private static double DiameterWith(IEnumerable<ClashResultRecord> group, ClashResultRecord candidate)
    {
        var all = group.Concat(new[] { candidate }).ToList();
        var maximum = 0.0;
        for (var i = 0; i < all.Count; i++)
            for (var j = i + 1; j < all.Count; j++)
                maximum = Math.Max(maximum, all[i].Point.DistanceTo(all[j].Point));
        return maximum;
    }
}
