using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.ClashAnalysis;
using Xunit;

namespace NPlugin.Core.Tests;

public class RoutingPreferenceEvaluatorTests
{
    [Fact]
    public void ExplicitPrimarySize_UsesInclusiveMillimeterRange()
    {
        var rules = new[] { Rule("Explicit", 50, 150) };

        Assert.Single(RoutingPreferenceEvaluator.MatchPrimarySize(rules, "Elbows", 50).MatchingRules);
        Assert.Single(RoutingPreferenceEvaluator.MatchPrimarySize(rules, "Elbows", 150).MatchingRules);
        var outside = RoutingPreferenceEvaluator.MatchPrimarySize(rules, "Elbows", 150.01);
        Assert.Empty(outside.MatchingRules);
        Assert.Equal(1, outside.RejectedRuleCount);
    }

    [Fact]
    public void MissingDiameterOrUnknownCriterion_RemainsUnevaluated()
    {
        var missing = RoutingPreferenceEvaluator.MatchPrimarySize(new[] { Rule("Explicit", 50, 150) }, "Elbows", null);
        Assert.Equal(1, missing.UnevaluatedRuleCount);
        Assert.Empty(missing.MatchingRules);

        var unknown = Rule("Unknown", null, null);
        unknown.Criteria[0].CriterionType = "FutureCriterion";
        var result = RoutingPreferenceEvaluator.MatchPrimarySize(new[] { unknown }, "Elbows", 100);
        Assert.Equal(1, result.UnevaluatedRuleCount);
        Assert.Empty(result.MatchingRules);
    }

    [Fact]
    public void AllNoneAndUnconditionalRules_HaveDifferentSemantics()
    {
        Assert.Single(RoutingPreferenceEvaluator.MatchPrimarySize(new[] { Rule("All", null, null) }, "Elbows", null).MatchingRules);
        Assert.Equal(1, RoutingPreferenceEvaluator.MatchPrimarySize(new[] { Rule("None", null, null) }, "Elbows", 100).RejectedRuleCount);
        var unconditional = Rule("All", null, null);
        unconditional.Criteria.Clear();
        Assert.Single(RoutingPreferenceEvaluator.MatchPrimarySize(new[] { unconditional }, "Elbows", null).MatchingRules);
    }

    [Fact]
    public void SizeMatch_DoesNotApproveAngleGeometryOrDisciplineCalculation()
    {
        var target = new AnalysisGeometryElement
        {
            Category = "Трубы",
            RoutingPreferencesVerified = true,
            NominalDiameterMillimeters = 100,
            RoutingPreferences = new List<RoutingPreferenceRecord> { Rule("Explicit", 50, 150) },
            PreferredFittingTypes = new List<string> { "Elbow" },
        };
        var candidate = new SolutionCandidate();
        CandidateEngineeringValidator.ApplyReroute(candidate, target);

        Assert.Contains(candidate.ConstraintChecks, item => item.CheckId == "routing-size-rules" && item.State == "Passed");
        Assert.Contains(candidate.ConstraintChecks, item => item.CheckId == "fitting-angle" && item.State == "NeedsData");
        Assert.Contains(candidate.ConstraintChecks, item => item.CheckId == "fitting-geometry" && item.State == "NeedsData");
        Assert.Contains(candidate.ConstraintChecks, item => item.CheckId == "profile-hydraulics" && item.State == "NeedsData");
        Assert.False(candidate.EligibleForExecutionHandoff);
    }

    [Fact]
    public void RectangularProjectMapping_MatchesPrimarySizeWithoutInventedDiameter()
    {
        var target = RectangularTarget(400, "NPlugin Routing Primary Size; project-defined mapping");
        target.RoutingPreferences = new List<RoutingPreferenceRecord> { Rule("Explicit", 350, 450) };
        var candidate = new SolutionCandidate();

        CandidateEngineeringValidator.ApplyReroute(candidate, target);

        var check = Assert.Single(candidate.ConstraintChecks, item => item.CheckId == "routing-size-rules");
        Assert.Equal("Passed", check.State);
        Assert.Contains("Rectangular 500×300", check.Details);
        Assert.Contains("project-defined", check.Details);
        Assert.Single(candidate.RequiredFittings);
        Assert.False(candidate.EligibleForExecutionHandoff);
    }

    [Fact]
    public void RectangularWithoutProjectMapping_RemainsNeedsData()
    {
        var target = RectangularTarget(null, "");
        var candidate = new SolutionCandidate();

        CandidateEngineeringValidator.ApplyReroute(candidate, target);

        Assert.Contains(candidate.ConstraintChecks, item => item.CheckId == "routing-size-rules" && item.State == "NeedsData");
        Assert.Empty(candidate.RequiredFittings);
        Assert.False(candidate.EligibleForExecutionHandoff);
    }

    [Fact]
    public void UnsourcedPrimarySize_CannotApproveRectangularRule()
    {
        var target = RectangularTarget(100, "");
        var candidate = new SolutionCandidate();

        CandidateEngineeringValidator.ApplyReroute(candidate, target);

        Assert.Contains(candidate.ConstraintChecks, item => item.CheckId == "routing-size-rules" && item.State == "NeedsData");
        Assert.Empty(candidate.RequiredFittings);
    }

    [Fact]
    public void RectangularProjectMappingOutsideRange_FailsSizeRule()
    {
        var target = RectangularTarget(500, "NPlugin Routing Primary Size; project-defined mapping");
        var candidate = new SolutionCandidate();

        CandidateEngineeringValidator.ApplyReroute(candidate, target);

        Assert.Contains(candidate.ConstraintChecks, item => item.CheckId == "routing-size-rules" && item.State == "Failed");
        Assert.Contains(candidate.RejectionReasons, item => item.Contains("Primary Size"));
        Assert.Empty(candidate.RequiredFittings);
    }

    [Fact]
    public void DeclaredFittingAngle_PassesOnlyWithVerifiedSource()
    {
        var target = RectangularTarget(100, "project-defined size");
        target.RoutingPreferences[0].SupportedAnglesDegrees = new List<double> { 45, 90 };
        target.RoutingPreferences[0].SupportedAnglesSource = "NPlugin Supported Angles on MEPPartId";
        var candidate = new SolutionCandidate { RequiredFittingAnglesDegrees = new List<double> { 45 } };

        CandidateEngineeringValidator.ApplyReroute(candidate, target);

        Assert.Contains(candidate.ConstraintChecks, item => item.CheckId == "fitting-angle" && item.State == "Passed");
        Assert.Contains(candidate.ConstraintChecks, item => item.CheckId == "fitting-geometry" && item.State == "NeedsData");
        Assert.False(candidate.EligibleForExecutionHandoff);
    }

    [Fact]
    public void UnsupportedFittingAngle_RejectsCandidateDespiteSizeMatch()
    {
        var target = RectangularTarget(100, "project-defined size");
        target.RoutingPreferences[0].SupportedAnglesDegrees = new List<double> { 45, 90 };
        target.RoutingPreferences[0].SupportedAnglesSource = "NPlugin Supported Angles on MEPPartId";
        var candidate = new SolutionCandidate { RequiredFittingAnglesDegrees = new List<double> { 30 } };

        CandidateEngineeringValidator.ApplyReroute(candidate, target);

        Assert.Contains(candidate.ConstraintChecks, item => item.CheckId == "fitting-angle" && item.State == "Failed");
        Assert.Contains(candidate.RejectionReasons, item => item.Contains("угол"));
    }

    [Fact]
    public void UnsourcedFittingAngleList_RemainsNeedsData()
    {
        var target = RectangularTarget(100, "project-defined size");
        target.RoutingPreferences[0].SupportedAnglesDegrees = new List<double> { 45 };
        var candidate = new SolutionCandidate { RequiredFittingAnglesDegrees = new List<double> { 45 } };

        CandidateEngineeringValidator.ApplyReroute(candidate, target);

        Assert.Contains(candidate.ConstraintChecks, item => item.CheckId == "fitting-angle" && item.State == "NeedsData");
    }

    [Fact]
    public void MultipleTurnAngles_RequireOneRuleToSupportEveryAngle()
    {
        var target = RectangularTarget(100, "project-defined size");
        target.RoutingPreferences[0].SupportedAnglesDegrees = new List<double> { 45 };
        target.RoutingPreferences[0].SupportedAnglesSource = "NPlugin Supported Angles on MEPPartId";
        var candidate = new SolutionCandidate { RequiredFittingAnglesDegrees = new List<double> { 45, 90 } };

        CandidateEngineeringValidator.ApplyReroute(candidate, target);
        Assert.Contains(candidate.ConstraintChecks, item => item.CheckId == "fitting-angle" && item.State == "Failed");

        target.RoutingPreferences[0].SupportedAnglesDegrees.Add(90);
        var compatible = new SolutionCandidate { RequiredFittingAnglesDegrees = new List<double> { 45, 90 } };
        CandidateEngineeringValidator.ApplyReroute(compatible, target);
        Assert.Contains(compatible.ConstraintChecks, item => item.CheckId == "fitting-angle" && item.State == "Passed");
    }

    [Fact]
    public void StraightCenterline_DoesNotRequireFictitiousElbow()
    {
        var target = RectangularTarget(100, "project-defined size");
        var candidate = new SolutionCandidate
        {
            ProposedCenterline = new List<ClashPointMillimeters> { new ClashPointMillimeters(), new ClashPointMillimeters { X = 1000 } },
        };

        CandidateEngineeringValidator.ApplyReroute(candidate, target);

        Assert.Contains(candidate.ConstraintChecks, item => item.CheckId == "fitting-angle" && item.State == "Passed");
        Assert.Contains(candidate.ConstraintChecks, item => item.CheckId == "routing-size-rules" && item.State == "NotEvaluated");
        Assert.Empty(candidate.RequiredFittings);
    }

    private static AnalysisGeometryElement RectangularTarget(double? primarySize, string source) => new AnalysisGeometryElement
    {
        Category = "Воздуховоды",
        ProfileShape = "Rectangular",
        WidthMillimeters = 500,
        HeightMillimeters = 300,
        RoutingPrimarySizeMillimeters = primarySize,
        RoutingPrimarySizeSource = source,
        RoutingPreferencesVerified = true,
        RoutingPreferences = new List<RoutingPreferenceRecord> { Rule("Explicit", 50, 150) },
        PreferredFittingTypes = new List<string> { "Elbow" },
    };

    private static RoutingPreferenceRecord Rule(string semantics, double? minimum, double? maximum) => new RoutingPreferenceRecord
    {
        GroupType = "Elbows",
        PartId = 42,
        PartName = "Elbow",
        CriteriaVerified = true,
        Criteria = new List<RoutingCriterionRecord>
        {
            new RoutingCriterionRecord
            {
                CriterionType = "PrimarySizeCriterion",
                RangeSemantics = semantics,
                MinimumSizeMillimeters = minimum,
                MaximumSizeMillimeters = maximum,
            },
        },
    };
}
