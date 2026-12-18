using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;

namespace NPlugin.Core.Coordination;

public sealed class SharedParameterDefinition
{
    public string GroupId { get; set; } = "";
    public string GroupName { get; set; } = "";
    public string Name { get; set; } = "";
    public Guid Guid { get; set; }
    public string DataType { get; set; } = "";
}

public static class SharedParameterFileReader
{
    public static List<SharedParameterDefinition> Read(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            throw new FileNotFoundException("TXT-файл общих параметров Revit не найден.", path);
        return Parse(File.ReadAllLines(path));
    }

    public static List<SharedParameterDefinition> Parse(IEnumerable<string> lines)
    {
        var groups = new Dictionary<string, string>(StringComparer.Ordinal);
        var parameters = new List<SharedParameterDefinition>();
        var seenGuids = new HashSet<Guid>();
        foreach (var rawLine in lines ?? Enumerable.Empty<string>())
        {
            var line = (rawLine ?? "").Trim();
            if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal) || line.StartsWith("*", StringComparison.Ordinal))
                continue;
            var fields = line.Split('\t').Select(field => field.Trim().Trim('"')).ToArray();
            if (fields.Length < 3) continue;
            if (fields[0].Equals("GROUP", StringComparison.OrdinalIgnoreCase))
            {
                groups[fields[1]] = fields[2];
                continue;
            }
            if (!fields[0].Equals("PARAM", StringComparison.OrdinalIgnoreCase) || fields.Length < 4)
                continue;
            if (!Guid.TryParse(fields[1], out var guid))
                throw new InvalidDataException("Некорректный GUID общего параметра: " + fields[1]);
            if (!seenGuids.Add(guid))
                throw new InvalidDataException("GUID общего параметра повторяется: " + guid.ToString());
            var groupId = fields.Length > 5 ? fields[5] : "";
            parameters.Add(new SharedParameterDefinition
            {
                Guid = guid,
                Name = fields[2],
                DataType = fields[3],
                GroupId = groupId,
                GroupName = groups.TryGetValue(groupId, out var groupName) ? groupName : "",
            });
        }
        return parameters;
    }
}

public static class NwcSharedParameterResolver
{
    public const string GroupingPrefix = "guid:";

    public static bool TryGroupingGuid(string propertyId, out Guid guid)
    {
        guid = Guid.Empty;
        return propertyId != null && propertyId.StartsWith(GroupingPrefix, StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParse(propertyId.Substring(GroupingPrefix.Length), out guid);
    }

    public static List<NwcPropertyValue> Resolve(IList<NwcPropertyValue> properties, string guid, string path, string name)
    {
        var explicitGuid = properties.Where(property => string.Equals(property.ParameterGuid, guid, StringComparison.OrdinalIgnoreCase)).ToList();
        if (explicitGuid.Count > 0) return explicitGuid;
        var candidates = properties.Where(property => string.IsNullOrWhiteSpace(property.ParameterGuid));
        if (!string.IsNullOrWhiteSpace(path))
            return candidates.Where(property => property.CategoryStableId + "|" + property.PropertyStableId == path).ToList();
        if (string.IsNullOrWhiteSpace(name)) return new List<NwcPropertyValue>();
        var matches = candidates.Where(property => string.Equals(property.PropertyDisplayName, name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(property.PropertyStableId, name, StringComparison.OrdinalIgnoreCase)).ToList();
        return matches.Select(property => property.CategoryStableId + "|" + property.PropertyStableId).Distinct().Take(2).Count() == 1
            ? matches : new List<NwcPropertyValue>();
    }
}

public sealed class NwcPropertyValue
{
    public string CategoryStableId { get; set; } = "";
    public string CategoryDisplayName { get; set; } = "";
    public string PropertyStableId { get; set; } = "";
    public string PropertyDisplayName { get; set; } = "";
    public string ParameterGuid { get; set; } = "";
    public string Value { get; set; }
    public string ValueKind { get; set; } = "String";
    public bool IsTypeProperty { get; set; }
}

public sealed class NwcElementRecord
{
    public string StableElementKey { get; set; } = "";
    public string ModelId { get; set; } = "";
    public string RevitUniqueId { get; set; } = "";
    public long? ElementId { get; set; }
    public string CategoryStableId { get; set; } = "";
    public string CategoryDisplayName { get; set; } = "";
    public List<string> ExamplePath { get; set; } = new List<string>();
    public List<NwcPropertyValue> Properties { get; set; } = new List<NwcPropertyValue>();
}

public sealed class NwcModelAnalysis
{
    public string ModelId { get; set; } = "";
    public string RepresentationId { get; set; } = "";
    public string SourceSha256 { get; set; } = "";
    public string ExporterLanguage { get; set; } = "";
    public List<NwcElementRecord> Elements { get; set; } = new List<NwcElementRecord>();
}

public sealed class CategoryAnalysisRow
{
    public string StableCategoryId { get; set; } = "";
    public string LocalizedName { get; set; } = "";
    public int ElementCount { get; set; }
    public bool KnownInCatalog { get; set; }
    public List<string> Examples { get; set; } = new List<string>();
}

public sealed class ParameterValueAnalysis
{
    public string Value { get; set; } = "";
    public string State { get; set; } = "Normal";
    public int Count { get; set; }
    public bool RequiresDecision { get; set; } = true;
}

public sealed class ParameterNormalizationSettings
{
    public bool TrimWhitespace { get; set; } = true;
    public bool IgnoreCase { get; set; }
    public bool CollapseWhitespace { get; set; }
    public Dictionary<string, string> MergeValues { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);

    public string Normalize(string value)
    {
        var result = value ?? "";
        if (TrimWhitespace) result = result.Trim();
        if (CollapseWhitespace) result = string.Join(" ", result.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
        foreach (var pair in MergeValues)
            if (string.Equals(result, pair.Key, IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                result = pair.Value ?? "";
        return IgnoreCase ? result.ToUpperInvariant() : result;
    }
}

public static class NwcCompositionAnalyzer
{
    public static List<CategoryAnalysisRow> Categories(NwcModelAnalysis analysis, ISet<string> knownCategoryIds = null)
    {
        return (analysis?.Elements ?? new List<NwcElementRecord>())
            .GroupBy(element => (element.CategoryStableId ?? "") + "\u001f" + (element.CategoryDisplayName ?? ""))
            .Select(group => new CategoryAnalysisRow
            {
                StableCategoryId = group.First().CategoryStableId ?? "",
                LocalizedName = group.First().CategoryDisplayName ?? "",
                ElementCount = group.Count(),
                KnownInCatalog = knownCategoryIds != null && knownCategoryIds.Contains(group.First().CategoryStableId ?? ""),
                Examples = group.Take(5).Select(element => !string.IsNullOrWhiteSpace(element.RevitUniqueId)
                    ? element.RevitUniqueId
                    : element.ElementId?.ToString(CultureInfo.InvariantCulture) ?? element.StableElementKey).ToList(),
            })
            .OrderBy(row => row.LocalizedName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static List<ParameterValueAnalysis> ParameterValues(NwcModelAnalysis analysis, Guid parameterGuid,
        ParameterNormalizationSettings normalization, ISet<string> previouslyAssignedValues = null)
    {
        if (analysis == null) throw new ArgumentNullException(nameof(analysis));
        normalization = normalization ?? new ParameterNormalizationSettings();
        var key = parameterGuid.ToString("D");
        var buckets = new Dictionary<string, ParameterValueAnalysis>(StringComparer.Ordinal);
        foreach (var element in analysis.Elements)
        {
            var properties = element.Properties.Where(property => string.Equals(property.ParameterGuid, key, StringComparison.OrdinalIgnoreCase)).ToList();
            string value;
            string state;
            if (properties.Count == 0)
            {
                value = "";
                state = "Missing";
            }
            else if (properties.Select(property => normalization.Normalize(property.Value)).Distinct(StringComparer.Ordinal).Count() > 1)
            {
                value = "";
                state = "Ambiguous";
            }
            else
            {
                value = normalization.Normalize(properties[0].Value);
                state = value.Length == 0 ? "Empty" : "Normal";
            }

            var bucketKey = state + "\u001f" + value;
            if (!buckets.TryGetValue(bucketKey, out var bucket))
            {
                bucket = new ParameterValueAnalysis { State = state, Value = value };
                buckets[bucketKey] = bucket;
            }
            bucket.Count++;
        }

        foreach (var bucket in buckets.Values)
            bucket.RequiresDecision = bucket.State != "Normal" || previouslyAssignedValues == null ||
                                      !previouslyAssignedValues.Contains(bucket.State + "\u001f" + bucket.Value);
        return buckets.Values.OrderBy(row => row.State).ThenBy(row => row.Value, StringComparer.Ordinal).ToList();
    }
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ExclusionOperator
{
    Equal,
    NotEqual,
    GreaterThan,
    GreaterThanOrEqual,
    LessThan,
    LessThanOrEqual,
    Between,
    Contains,
    StartsWith,
    IsEmpty,
    IsMissing,
    InList,
    IsPresent,
}

public sealed class ExclusionCondition
{
    public string CategoryStableId { get; set; } = "";
    public string PropertyStableId { get; set; } = "";
    public string ParameterGuid { get; set; } = "";
    public string CategoryDisplayName { get; set; } = "";
    public string PropertyDisplayName { get; set; } = "";
    public int? NavisworksMatchFlags { get; set; }
    public bool Negate { get; set; }
    public bool CompareNumeric { get; set; }
    public ExclusionOperator Operator { get; set; } = ExclusionOperator.Equal;
    public string Value { get; set; } = "";
    public string SecondValue { get; set; } = "";
    public LengthUnit Unit { get; set; } = LengthUnit.Millimeters;
    public bool IgnoreCase { get; set; } = true;
    public List<string> Values { get; set; } = new List<string>();
}

public sealed class ExclusionNode
{
    public string LogicalOperator { get; set; } = "And";
    public ExclusionCondition Condition { get; set; }
    public List<ExclusionNode> Children { get; set; } = new List<ExclusionNode>();
}

public sealed class ExclusionRule
{
    public string RuleId { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Scope { get; set; } = "Project";
    public string TemplateFolder { get; set; } = "";
    public string SourceSetId { get; set; } = "";
    public string SectionCode { get; set; } = "";
    public string ModelId { get; set; } = "";
    public string TestId { get; set; } = "";
    public string Side { get; set; } = "";
    public bool IsEnabled { get; set; }
    public bool IsCriticalPair { get; set; }
    public List<ClashKind> AppliesToKinds { get; set; } = new List<ClashKind> { ClashKind.Hard, ClashKind.HardConservative, ClashKind.Clearance };
    public ExclusionNode Root { get; set; } = new ExclusionNode();
}

public sealed class ExclusionPreview
{
    public int Total { get; set; }
    public int Excluded { get; set; }
    public int Remaining => Total - Excluded;
    public double ExcludedShare => Total == 0 ? 0 : (double)Excluded / Total;
    public List<string> SampleElementIds { get; set; } = new List<string>();
    public Dictionary<string, int> RuleMatches { get; set; } = new Dictionary<string, int>();
}

public static class ExclusionEvaluator
{
    public static bool Matches(NwcElementRecord element, ExclusionNode node,
        Func<NwcElementRecord, string, List<NwcPropertyValue>> resolveParameter = null)
    {
        if (node == null) return false;
        if (node.Condition != null) return Matches(element, node.Condition, resolveParameter) != node.Condition.Negate;
        var children = node.Children ?? new List<ExclusionNode>();
        if (children.Count == 0) return false;
        if (string.Equals(node.LogicalOperator, "Or", StringComparison.OrdinalIgnoreCase)) return children.Any(child => Matches(element, child, resolveParameter));
        if (string.Equals(node.LogicalOperator, "Not", StringComparison.OrdinalIgnoreCase))
            return !children.All(child => Matches(element, child, resolveParameter));
        return children.All(child => Matches(element, child, resolveParameter));
    }

    public static ExclusionPreview Preview(IEnumerable<NwcElementRecord> elements, IEnumerable<ExclusionRule> rules,
        Func<NwcElementRecord, string, List<NwcPropertyValue>> resolveParameter = null)
    {
        var list = (elements ?? Enumerable.Empty<NwcElementRecord>()).ToList();
        var activeRules = (rules ?? Enumerable.Empty<ExclusionRule>()).Where(rule => rule.IsEnabled && !rule.IsCriticalPair).ToList();
        var preview = new ExclusionPreview { Total = list.Count };
        foreach (var element in list)
        {
            var excluded = false;
            foreach (var rule in activeRules)
            {
                if (!Matches(element, rule.Root, resolveParameter)) continue;
                excluded = true;
                preview.RuleMatches.TryGetValue(rule.RuleId, out var count);
                preview.RuleMatches[rule.RuleId] = count + 1;
            }
            if (!excluded) continue;
            preview.Excluded++;
            if (preview.SampleElementIds.Count < 20)
                preview.SampleElementIds.Add(element.StableElementKey);
        }
        return preview;
    }

    private static bool Matches(NwcElementRecord element, ExclusionCondition condition,
        Func<NwcElementRecord, string, List<NwcPropertyValue>> resolveParameter)
    {
        var properties = !string.IsNullOrWhiteSpace(condition.ParameterGuid) && resolveParameter != null
            ? resolveParameter(element, condition.ParameterGuid)
            : FindProperties(element, condition);
        if (condition.Operator == ExclusionOperator.IsMissing) return properties.Count == 0;
        if (condition.Operator == ExclusionOperator.IsPresent) return properties.Count > 0;
        if (properties.Count == 0) return false;
        if (condition.Operator == ExclusionOperator.IsEmpty) return properties.Any(property => string.IsNullOrEmpty(property.Value));
        if (properties.Any(property => property.Value == null)) return false;

        if (IsNumeric(condition.Operator) || condition.CompareNumeric &&
            (condition.Operator == ExclusionOperator.Equal || condition.Operator == ExclusionOperator.NotEqual))
        {
            if (!TryGetNumber(properties, condition.Unit, out var actual)) return false;
            if (!TryParseLength(condition.Value, condition.Unit, out var expected)) return false;
            switch (condition.Operator)
            {
                case ExclusionOperator.GreaterThan: return actual > expected;
                case ExclusionOperator.GreaterThanOrEqual: return actual >= expected;
                case ExclusionOperator.LessThan: return actual < expected - 1e-9;
                case ExclusionOperator.LessThanOrEqual: return actual <= expected;
                case ExclusionOperator.Between:
                    return TryParseLength(condition.SecondValue, condition.Unit, out var second) && actual >= expected && actual <= second;
                case ExclusionOperator.Equal: return Math.Abs(actual - expected) < 1e-9;
                case ExclusionOperator.NotEqual: return Math.Abs(actual - expected) >= 1e-9;
                default: return false;
            }
        }

        var comparison = condition.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        switch (condition.Operator)
        {
            case ExclusionOperator.Equal: return properties.Any(property => string.Equals(property.Value, condition.Value, comparison));
            case ExclusionOperator.NotEqual: return properties.All(property => !string.Equals(property.Value, condition.Value, comparison));
            case ExclusionOperator.Contains: return properties.Any(property => property.Value.IndexOf(condition.Value ?? "", comparison) >= 0);
            case ExclusionOperator.StartsWith: return properties.Any(property => property.Value.StartsWith(condition.Value ?? "", comparison));
            case ExclusionOperator.InList: return properties.Any(property => condition.Values.Any(value => string.Equals(property.Value, value, comparison)));
            default: return false;
        }
    }

    private static bool MatchesProperty(NwcPropertyValue property, ExclusionCondition condition)
    {
        if (!condition.NavisworksMatchFlags.HasValue)
            return property.CategoryStableId == condition.CategoryStableId && property.PropertyStableId == condition.PropertyStableId;

        var flags = condition.NavisworksMatchFlags.Value;
        bool Match(string actual, string expected) => string.Equals(actual, expected, StringComparison.Ordinal);
        return ((flags & 1) != 0 || Match(property.CategoryDisplayName, condition.CategoryDisplayName)) &&
            ((flags & 2) != 0 || Match(property.CategoryStableId, condition.CategoryStableId)) &&
            ((flags & 4) != 0 || Match(property.PropertyDisplayName, condition.PropertyDisplayName)) &&
            ((flags & 8) != 0 || Match(property.PropertyStableId, condition.PropertyStableId));
    }

    public static bool HasProperty(NwcElementRecord element, ExclusionCondition condition)
        => FindProperties(element, condition).Count > 0;

    private static List<NwcPropertyValue> FindProperties(NwcElementRecord element, ExclusionCondition condition)
    {
        if (!string.IsNullOrWhiteSpace(condition.ParameterGuid))
            return element.Properties.Where(property => string.Equals(property.ParameterGuid, condition.ParameterGuid, StringComparison.OrdinalIgnoreCase)).ToList();

        var exact = element.Properties.Where(property => MatchesProperty(property, condition)).ToList();
        if (exact.Count != 0 || condition.NavisworksMatchFlags.HasValue ||
            condition.CategoryStableId != "LcRevitData" || condition.PropertyStableId != "DN") return exact;

        // The nominal diameter used by the DN preset is called «Ду» in Russian Revit families.
        return element.Properties.Where(property => property.CategoryStableId == "LcRevitData_Element" &&
            string.Equals(property.PropertyDisplayName, "Ду", StringComparison.OrdinalIgnoreCase) &&
            property.ValueKind == "DoubleLength").ToList();
    }

    private static bool IsNumeric(ExclusionOperator op)
    {
        return op == ExclusionOperator.GreaterThan || op == ExclusionOperator.GreaterThanOrEqual || op == ExclusionOperator.LessThan ||
               op == ExclusionOperator.LessThanOrEqual || op == ExclusionOperator.Between;
    }

    private static bool TryGetNumber(IEnumerable<NwcPropertyValue> properties, LengthUnit unit, out double actual)
    {
        var values = new List<double>();
        foreach (var property in properties)
        {
            var propertyUnit = property.ValueKind == "DoubleLength" ? LengthUnit.Meters : unit;
            if (!TryParseLength(property.Value, propertyUnit, out var value)) continue;
            values.Add(value);
        }
        if (values.Count == 0 || values.Distinct().Count() > 1)
        {
            actual = 0;
            return false;
        }
        actual = values[0];
        return true;
    }

    private static bool TryParseLength(string text, LengthUnit unit, out double value)
    {
        var normalized = (text ?? "").Trim().ToLowerInvariant();
        if (normalized.EndsWith("мм", StringComparison.Ordinal) || normalized.EndsWith("mm", StringComparison.Ordinal)) unit = LengthUnit.Millimeters;
        else if (normalized.EndsWith("м", StringComparison.Ordinal) || normalized.EndsWith("m", StringComparison.Ordinal)) unit = LengthUnit.Meters;
        normalized = normalized.TrimEnd('m', 'м').Trim().Replace(',', '.');
        if (!double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out value) || double.IsNaN(value) || double.IsInfinity(value))
            return false;
        if (unit == LengthUnit.Millimeters) value /= 1000.0;
        return true;
    }
}
