using System.Collections.Generic;
using System.Linq;
using NPlugin.Core;
using NPlugin.Core.ClashAnalysis;
using NPlugin.Core.Coordination;
using Xunit;

namespace NPlugin.Core.Tests;

public class PriorityPolicyPreviewTests
{
    [Fact]
    public void Preview_CountsActualRuleDecisionsAndExamples()
    {
        var results = new[]
        {
            Result("C1", Element("beam", "Балки", "КР"), Element("duct-1", "Воздуховоды", "ОВ", 100)),
            Result("C2", Element("gravity", "Трубы", "ВК", 110, true), Element("duct-2", "Воздуховоды", "ОВ", 150)),
        };

        var preview = PriorityPolicyPreviewService.Evaluate(results, PriorityPolicyResolver.DefaultProfile(), PriorityPolicyResolver.DefaultProfile());

        Assert.Equal(4, preview.ElementCount);
        Assert.Equal(2, preview.HardLockCount);
        Assert.Equal(2, preview.ConditionalCount);
        Assert.Equal(1, preview.Rules.Single(item => item.RuleId == "release-structure").MatchCount);
        Assert.Equal(1, preview.Rules.Single(item => item.RuleId == "release-gravity").MatchCount);
        Assert.Equal(2, preview.Rules.Single(item => item.RuleId == "small-branches").MatchCount);
        Assert.NotEmpty(preview.Rules.Single(item => item.RuleId == "small-branches").Examples);
        Assert.Empty(preview.Changes);
    }

    [Fact]
    public void Preview_SameSpecificityRankConflict_IsVisibleAndNotMovable()
    {
        var profile = PriorityPolicyResolver.DefaultProfile();
        profile.PriorityPolicy.Rules.Add(new PriorityRule { RuleId = "custom-a", CategoryContains = "Воздуховоды", Mobility = MobilityPolicy.Conditional, Rank = 7, MinimumOuterSizeMillimeters = 0 });
        profile.PriorityPolicy.Rules.Add(new PriorityRule { RuleId = "custom-b", CategoryContains = "Воздуховоды", Mobility = MobilityPolicy.Conditional, Rank = 8, MinimumOuterSizeMillimeters = 0 });
        var result = Result("C1", Element("duct", "Воздуховоды", "ОВ", 100), Element("beam", "Балки", "КР"));

        var preview = PriorityPolicyPreviewService.Evaluate(new[] { result }, profile);

        Assert.Equal(1, preview.AmbiguousCount);
        Assert.Contains(preview.UnassignedExamples, item => item.Contains("conflicting-rules") || item.Contains("Противоречат ранги"));
        Assert.Equal(1, preview.NoAutoProposalCount);
    }

    [Fact]
    public void Preview_ReportsValidationErrorsAndRuleDiffWithoutCrashingOnDuplicates()
    {
        var current = PriorityPolicyResolver.DefaultProfile();
        var next = Json.Deserialize<ClashAnalysisProfile>(Json.Serialize(current));
        next.PriorityPolicy.Rules.Single(item => item.RuleId == "small-branches").Rank = 6;
        var invalid = new PriorityRule
        {
            RuleId = "invalid-range",
            CategoryContains = "Трубы",
            MinimumOuterSizeMillimeters = 200,
            MaximumOuterSizeMillimeters = 100,
        };
        next.PriorityPolicy.Rules.Add(invalid);
        next.PriorityPolicy.Rules.Add(invalid);

        var preview = PriorityPolicyPreviewService.Evaluate(new AnalyticalResult[0], next, current);

        Assert.Contains(preview.Errors, item => item.Contains("повторяется"));
        Assert.Contains(preview.Errors, item => item.Contains("MinimumOuterSize"));
        Assert.Contains(preview.Changes, item => item == "Изменено: small-branches");
        Assert.Contains(preview.Changes, item => item == "Добавлено: invalid-range");
    }

    private static AnalyticalResult Result(string id, ClashElementAnalysis a, ClashElementAnalysis b) => new AnalyticalResult
    {
        ResultId = id,
        Record = new ClashRecord { Source = new ClashResultRecord { ResultId = id }, ElementA = a, ElementB = b },
    };

    private static ClashElementAnalysis Element(string id, string category, string discipline, double? size = null, bool? gravity = null) => new ClashElementAnalysis
    {
        Identity = new ClashElementIdentity { ModelId = "M1", UniqueId = id, DisplayName = id },
        Category = category,
        Discipline = discipline,
        SourceSection = discipline,
        OuterDiameterMillimeters = size,
        IsGravityFlow = gravity,
    };
}
