using System.Collections.Generic;
using NPlugin.Core.ClashAnalysis;
using Xunit;

namespace NPlugin.Core.Tests;

public class AerodynamicCriticalPathEvaluatorTests
{
    [Fact]
    public void VerifiedBaseline_AddsLocalAndFrictionRange()
    {
        var target = Target();
        target.SystemCriticalPathPressureLossPascals = 1200;

        var result = AerodynamicCriticalPathEvaluator.Evaluate(target, 10, 20);

        Assert.Equal("Passed", result.State);
        Assert.Equal(1200, result.BaselinePressureLossPascals);
        Assert.Equal(1210, result.MinimumUpdatedPressureLossPascals);
        Assert.Equal(1220, result.MaximumUpdatedPressureLossPascals);
    }

    [Fact]
    public void MissingBaselineVerificationOrAddedLoss_RemainsNeedsData()
    {
        var unverified = Target();
        unverified.SystemCriticalPathVerified = false;
        Assert.Equal("NeedsData", AerodynamicCriticalPathEvaluator.Evaluate(unverified, 10, 20).State);

        var withoutSource = Target();
        withoutSource.SystemCriticalPathSource = "";
        Assert.Equal("NeedsData", AerodynamicCriticalPathEvaluator.Evaluate(withoutSource, 10, 20).State);

        Assert.Equal("NeedsData", AerodynamicCriticalPathEvaluator.Evaluate(Target(), null, 20).State);
    }

    [Fact]
    public void NegativeBaseline_IsRejected()
    {
        var target = Target();
        target.SystemCriticalPathPressureLossPascals = -1;

        var result = AerodynamicCriticalPathEvaluator.Evaluate(target, 10, 20);

        Assert.Equal("NeedsData", result.State);
        Assert.Contains("baseline", result.MissingData);
    }

    [Fact]
    public void Candidate_UsesRevitBaselineAsApproximateSystemScenario()
    {
        var target = Target();
        target.RoutingPrimarySizeMillimeters = 100;
        target.RoutingPrimarySizeSource = "project-defined";
        target.RoutingPreferencesVerified = true;
        target.RoutingPreferences = new List<RoutingPreferenceRecord> { Rule() };
        var candidate = new SolutionCandidate
        {
            RequiredFittingAnglesDegrees = new List<double> { 45 },
            RequiredFittingCount = 4,
            AddedLengthMillimeters = 250,
        };

        CandidateEngineeringValidator.ApplyReroute(candidate, target);

        Assert.Contains(candidate.ConstraintChecks, item => item.CheckId == "profile-aerodynamics-critical-path" && item.State == "Passed");
        Assert.Contains(candidate.ConstraintChecks, item => item.CheckId == "profile-aerodynamics" && item.State == "Approximate");
        Assert.Equal(1200 + candidate.CostComponents["added_pressure_loss_pa_max"], candidate.CostComponents["critical_path_pressure_loss_pa_max"], 8);
        Assert.False(candidate.EligibleForExecutionHandoff);
    }

    private static AnalysisGeometryElement Target() => new AnalysisGeometryElement
    {
        Category = "Воздуховоды",
        ProfileShape = "Rectangular",
        WidthMillimeters = 500,
        HeightMillimeters = 300,
        FlowCubicMetersPerSecond = 0.2,
        FlowSource = "RBS_DUCT_FLOW_PARAM",
        AirTemperatureCelsius = 20,
        AirTemperatureSource = "NPlugin Air Temperature Celsius",
        RoughnessMillimeters = 0.09,
        RoughnessSource = "DuctType roughness",
        IsFlexibleDuct = false,
        SystemCriticalPathVerified = true,
        SystemCriticalPathPressureLossPascals = 1200,
        SystemCriticalPathSource = "MEPSystem.GetCriticalPathSectionNumbers",
    };

    private static RoutingPreferenceRecord Rule() => new RoutingPreferenceRecord
    {
        GroupType = "Elbows",
        PartId = 42,
        PartName = "Elbow",
        CriteriaVerified = true,
        SupportedAnglesDegrees = new List<double> { 45 },
        SupportedAnglesSource = "project-declared",
        LossCoefficient = 0.6,
        LossCoefficientSource = "ParameterTypeId.RbsLossCoefficient",
        Criteria = new List<RoutingCriterionRecord>
        {
            new RoutingCriterionRecord { CriterionType = "PrimarySizeCriterion", RangeSemantics = "All" },
        },
    };
}
