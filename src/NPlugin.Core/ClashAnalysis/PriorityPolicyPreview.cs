using System;
using System.Collections.Generic;
using System.Linq;

namespace NPlugin.Core.ClashAnalysis;

public sealed class PriorityRulePreview
{
    public string RuleId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public MobilityPolicy Mobility { get; set; }
    public int Rank { get; set; }
    public bool IsEnabled { get; set; }
    public bool IsReleaseLock { get; set; }
    public int MatchCount { get; set; }
    public List<string> Examples { get; set; } = new List<string>();
}

public sealed class PriorityPolicyPreview
{
    public string PolicyId { get; set; } = "";
    public int Version { get; set; }
    public int ElementCount { get; set; }
    public int ConditionalCount { get; set; }
    public int HardLockCount { get; set; }
    public int NoAutoProposalCount { get; set; }
    public int AmbiguousCount { get; set; }
    public List<PriorityRulePreview> Rules { get; set; } = new List<PriorityRulePreview>();
    public List<string> Changes { get; set; } = new List<string>();
    public List<string> UnassignedExamples { get; set; } = new List<string>();
    public List<string> Errors { get; set; } = new List<string>();
    public List<string> Warnings { get; set; } = new List<string>();
}

public static class PriorityPolicyPreviewService
{
    public static PriorityPolicyPreview Evaluate(IEnumerable<AnalyticalResult> results, ClashAnalysisProfile profile,
        ClashAnalysisProfile current = null)
    {
        if (profile?.PriorityPolicy == null) throw new ArgumentNullException(nameof(profile));
        var policy = profile.PriorityPolicy;
        var preview = new PriorityPolicyPreview { PolicyId = policy.PolicyId, Version = policy.Version };
        var suppliedRules = policy.Rules ?? new List<PriorityRule>();
        var rules = suppliedRules.Where(rule => rule != null).ToList();
        Validate(policy, rules, preview);
        if (suppliedRules.Count != rules.Count) preview.Errors.Add("Список правил содержит null.");
        var elements = (results ?? Enumerable.Empty<AnalyticalResult>()).SelectMany(result => new[]
            {
                new { result.ResultId, Side = "A", Element = result.Record.ElementA },
                new { result.ResultId, Side = "B", Element = result.Record.ElementB },
            }).Where(item => item.Element != null).GroupBy(item => item.Element.StableKey(), StringComparer.Ordinal)
            .Select(group => group.First()).ToList();
        preview.ElementCount = elements.Count;
        var resolver = new PriorityPolicyResolver();
        foreach (var item in elements)
        {
            var decision = resolver.Resolve(item.Element, policy);
            if (decision.Mobility == MobilityPolicy.Conditional) preview.ConditionalCount++;
            else if (decision.Mobility == MobilityPolicy.HardLock) preview.HardLockCount++;
            else preview.NoAutoProposalCount++;
            if (decision.IsAmbiguous) preview.AmbiguousCount++;
            var rule = rules.FirstOrDefault(candidate => candidate.RuleId == decision.RuleId);
            var example = item.ResultId + "/" + item.Side + " · " + (item.Element.Identity?.DisplayName ?? item.Element.StableKey()) + " → " + decision.Mobility;
            if (rule != null)
            {
                var rulePreview = preview.Rules.FirstOrDefault(candidate => candidate.RuleId == rule.RuleId);
                if (rulePreview == null) preview.Rules.Add(rulePreview = RulePreview(rule));
                rulePreview.MatchCount++;
                if (rulePreview.Examples.Count < 5) rulePreview.Examples.Add(example);
            }
            else if (decision.RuleId != "known-mep-default" && preview.UnassignedExamples.Count < 10)
                preview.UnassignedExamples.Add(example + " · " + decision.Reason);
        }
        foreach (var rule in rules.Where(rule => preview.Rules.All(item => item.RuleId != rule.RuleId))) preview.Rules.Add(RulePreview(rule));
        preview.Rules = preview.Rules.OrderBy(item => rules.FindIndex(rule => rule.RuleId == item.RuleId)).ToList();
        Compare(current?.PriorityPolicy, policy, preview);
        preview.Warnings.Add("Абсолютные ограничения релиза проверяются кодом до JSON и не снимаются профилем.");
        return preview;
    }

    private static PriorityRulePreview RulePreview(PriorityRule rule) => new PriorityRulePreview
    {
        RuleId = rule.RuleId,
        DisplayName = rule.DisplayName,
        Mobility = rule.Mobility,
        Rank = rule.Rank,
        IsEnabled = rule.IsEnabled,
        IsReleaseLock = rule.IsReleaseLock,
    };

    private static void Validate(PriorityPolicy policy, List<PriorityRule> rules, PriorityPolicyPreview preview)
    {
        if (string.IsNullOrWhiteSpace(policy.PolicyId)) preview.Errors.Add("PolicyId обязателен.");
        if (policy.Version < 1) preview.Errors.Add("PriorityPolicy.Version должен быть ≥ 1.");
        foreach (var rule in rules)
        {
            if (string.IsNullOrWhiteSpace(rule.RuleId)) preview.Errors.Add("Правило без RuleId.");
            if (rule.Rank < 0) preview.Errors.Add(rule.RuleId + ": Rank должен быть ≥ 0.");
            if (rule.MinimumOuterSizeMillimeters < 0 || rule.MaximumOuterSizeMillimeters < 0)
                preview.Errors.Add(rule.RuleId + ": размеры не могут быть отрицательными.");
            if (rule.MinimumOuterSizeMillimeters.HasValue && rule.MaximumOuterSizeMillimeters.HasValue &&
                rule.MinimumOuterSizeMillimeters > rule.MaximumOuterSizeMillimeters)
                preview.Errors.Add(rule.RuleId + ": MinimumOuterSize больше MaximumOuterSize.");
            if (rule.Mobility == MobilityPolicy.Conditional && (rule.AllowedOperations?.Count ?? 0) == 0)
                preview.Warnings.Add(rule.RuleId + ": Conditional без явного списка AllowedOperations.");
        }
        foreach (var group in rules.Where(rule => !string.IsNullOrWhiteSpace(rule.RuleId)).GroupBy(rule => rule.RuleId, StringComparer.Ordinal).Where(group => group.Count() > 1))
            preview.Errors.Add("RuleId повторяется: " + group.Key);
    }

    private static void Compare(PriorityPolicy current, PriorityPolicy next, PriorityPolicyPreview preview)
    {
        if (current == null) return;
        var before = (current.Rules ?? new List<PriorityRule>()).Where(rule => rule != null).GroupBy(rule => rule.RuleId, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First());
        var after = (next.Rules ?? new List<PriorityRule>()).Where(rule => rule != null).GroupBy(rule => rule.RuleId, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First());
        foreach (var rule in after.Values.Where(rule => !before.ContainsKey(rule.RuleId))) preview.Changes.Add("Добавлено: " + rule.RuleId);
        foreach (var rule in before.Values.Where(rule => !after.ContainsKey(rule.RuleId))) preview.Changes.Add("Удалено: " + rule.RuleId);
        foreach (var rule in after.Values.Where(rule => before.ContainsKey(rule.RuleId) && Json.SerializeCompact(before[rule.RuleId]) != Json.SerializeCompact(rule)))
            preview.Changes.Add("Изменено: " + rule.RuleId);
    }
}
