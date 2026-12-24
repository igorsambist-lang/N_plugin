using System;
using System.Collections.Generic;
using System.Linq;

namespace NPlugin.Core.ClashAnalysis;

public sealed class FittingAngleMatchResult
{
    public int RuleCount { get; set; }
    public int RejectedRuleCount { get; set; }
    public int UnevaluatedRuleCount { get; set; }
    public List<RoutingPreferenceRecord> MatchingRules { get; set; } = new List<RoutingPreferenceRecord>();
}

public static class FittingAngleEvaluator
{
    public static FittingAngleMatchResult Match(IEnumerable<RoutingPreferenceRecord> sizeMatchingRules, IEnumerable<double> requiredAnglesDegrees)
    {
        var result = new FittingAngleMatchResult();
        var rules = (sizeMatchingRules ?? Enumerable.Empty<RoutingPreferenceRecord>()).Where(item => item != null).ToList();
        var angles = (requiredAnglesDegrees ?? Enumerable.Empty<double>()).Distinct().ToList();
        result.RuleCount = rules.Count;
        if (angles.Any(angle => double.IsNaN(angle) || double.IsInfinity(angle) || angle <= 0 || angle > 90))
        {
            result.UnevaluatedRuleCount = rules.Count;
            return result;
        }
        foreach (var rule in rules)
        {
            if (string.IsNullOrWhiteSpace(rule.SupportedAnglesSource) || rule.SupportedAnglesDegrees == null || rule.SupportedAnglesDegrees.Count == 0)
            {
                result.UnevaluatedRuleCount++;
                continue;
            }
            var matches = angles.All(required => rule.SupportedAnglesDegrees.Any(supported => Math.Abs(supported - required) <= 0.000001));
            if (matches) result.MatchingRules.Add(rule);
            else result.RejectedRuleCount++;
        }
        return result;
    }
}
