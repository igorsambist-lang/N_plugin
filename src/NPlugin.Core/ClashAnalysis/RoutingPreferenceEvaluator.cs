using System;
using System.Collections.Generic;
using System.Linq;

namespace NPlugin.Core.ClashAnalysis;

public sealed class RoutingPreferenceMatchResult
{
    public int RuleCount { get; set; }
    public int RejectedRuleCount { get; set; }
    public int UnevaluatedRuleCount { get; set; }
    public List<RoutingPreferenceRecord> MatchingRules { get; set; } = new List<RoutingPreferenceRecord>();
}

public static class RoutingPreferenceEvaluator
{
    public static RoutingPreferenceMatchResult MatchPrimarySize(IEnumerable<RoutingPreferenceRecord> preferences, string groupType,
        double? nominalDiameterMillimeters) => MatchPrimarySize(preferences, groupType, nominalDiameterMillimeters, null);

    public static RoutingPreferenceMatchResult MatchPrimarySize(IEnumerable<RoutingPreferenceRecord> preferences, string groupType,
        double? nominalDiameterMillimeters, double? routingPrimarySizeMillimeters)
    {
        var primarySizeMillimeters = routingPrimarySizeMillimeters ?? nominalDiameterMillimeters;
        var result = new RoutingPreferenceMatchResult();
        var rules = (preferences ?? Enumerable.Empty<RoutingPreferenceRecord>())
            .Where(item => item != null && string.Equals(item.GroupType, groupType, StringComparison.OrdinalIgnoreCase)).ToList();
        result.RuleCount = rules.Count;
        foreach (var rule in rules)
        {
            if (!rule.CriteriaVerified) { result.UnevaluatedRuleCount++; continue; }
            var rejected = false;
            var unevaluated = false;
            foreach (var criterion in rule.Criteria ?? new List<RoutingCriterionRecord>())
            {
                if (criterion.CriterionType != "PrimarySizeCriterion") { unevaluated = true; continue; }
                if (criterion.RangeSemantics == "None") { rejected = true; continue; }
                if (criterion.RangeSemantics == "All") continue;
                if (criterion.RangeSemantics != "Explicit" || !primarySizeMillimeters.HasValue ||
                    !criterion.MinimumSizeMillimeters.HasValue || !criterion.MaximumSizeMillimeters.HasValue)
                {
                    unevaluated = true;
                    continue;
                }
                if (primarySizeMillimeters.Value < criterion.MinimumSizeMillimeters.Value ||
                    primarySizeMillimeters.Value > criterion.MaximumSizeMillimeters.Value) rejected = true;
            }
            if (!rule.PartId.HasValue || string.IsNullOrWhiteSpace(rule.PartName)) unevaluated = true;
            else if (rule.PartId.Value <= 0) rejected = true;
            if (rejected) result.RejectedRuleCount++;
            else if (unevaluated) result.UnevaluatedRuleCount++;
            else result.MatchingRules.Add(rule);
        }
        return result;
    }
}
