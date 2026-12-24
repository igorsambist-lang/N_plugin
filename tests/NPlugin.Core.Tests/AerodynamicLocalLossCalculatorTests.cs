using System;
using System.Collections.Generic;
using NPlugin.Core.ClashAnalysis;
using Xunit;

namespace NPlugin.Core.Tests;

public class AerodynamicLocalLossCalculatorTests
{
    [Fact]
    public void RectangularDuct_ComputesLocalLossRangeFromCompatibleRules()
    {
        var result = AerodynamicLocalLossCalculator.Evaluate(Duct(), 4, new[] { Rule(0.3), Rule(0.6) });
        var dynamicPressure = 353.0 / 293.0 * Math.Pow(0.2 / 0.15, 2) / 2.0;

        Assert.Equal("Passed", result.State);
        Assert.Equal(0.2 / 0.15, result.VelocityMetersPerSecond.Value, 10);
        Assert.Equal(dynamicPressure, result.DynamicPressurePascals.Value, 10);
        Assert.Equal(4 * 0.3 * dynamicPressure, result.MinimumLocalLossPascals.Value, 10);
        Assert.Equal(4 * 0.6 * dynamicPressure, result.MaximumLocalLossPascals.Value, 10);
    }

    [Fact]
    public void RoundDuct_UsesNominalDiameterArea()
    {
        var target = Duct();
        target.ProfileShape = "Round";
        target.NominalDiameterMillimeters = 400;
        target.FlowCubicMetersPerSecond = 0.1;

        var result = AerodynamicLocalLossCalculator.Evaluate(target, 2, new[] { Rule(0.5) });
        var area = Math.PI * 0.4 * 0.4 / 4.0;
        var expected = 2 * 0.5 * (353.0 / 293.0) * Math.Pow(0.1 / area, 2) / 2.0;

        Assert.Equal("Passed", result.State);
        Assert.Equal(expected, result.MaximumLocalLossPascals.Value, 10);
    }

    [Fact]
    public void MissingFlowTemperatureOrProfile_RemainsNeedsData()
    {
        foreach (var mutate in new Action<AnalysisGeometryElement>[]
        {
            target => { target.FlowCubicMetersPerSecond = null; },
            target => { target.AirTemperatureCelsius = null; },
            target => { target.WidthMillimeters = null; },
        })
        {
            var target = Duct();
            mutate(target);
            var result = AerodynamicLocalLossCalculator.Evaluate(target, 4, new[] { Rule(0.6) });
            Assert.Equal("NeedsData", result.State);
            Assert.Null(result.MaximumLocalLossPascals);
        }
    }

    [Fact]
    public void AnyUnknownLossCoefficient_BlocksNumericResult()
    {
        var unknown = Rule(0.3);
        unknown.LossCoefficientSource = "";

        var result = AerodynamicLocalLossCalculator.Evaluate(Duct(), 4, new[] { unknown, Rule(0.6) });

        Assert.Equal("NeedsData", result.State);
        Assert.Contains("loss coefficient/source", result.MissingData);
        Assert.Null(result.MaximumLocalLossPascals);
    }

    [Fact]
    public void ZeroFittings_ReturnsZeroWithoutInventedInputs()
    {
        var result = AerodynamicLocalLossCalculator.Evaluate(new AnalysisGeometryElement(), 0, Array.Empty<RoutingPreferenceRecord>());

        Assert.Equal("Passed", result.State);
        Assert.Equal(0, result.MinimumLocalLossPascals);
        Assert.Equal(0, result.MaximumLocalLossPascals);
    }

    [Fact]
    public void Candidate_ShowsLocalLossButKeepsFullAerodynamicsNeedsData()
    {
        var target = Duct();
        target.Category = "Воздуховоды";
        target.RoutingPrimarySizeMillimeters = 100;
        target.RoutingPrimarySizeSource = "project-defined";
        target.RoutingPreferencesVerified = true;
        target.RoutingPreferences = new List<RoutingPreferenceRecord> { Rule(0.6) };
        target.RoutingPreferences[0].SupportedAnglesDegrees = new List<double> { 45 };
        target.RoutingPreferences[0].SupportedAnglesSource = "project-declared";
        var candidate = new SolutionCandidate
        {
            RequiredFittingAnglesDegrees = new List<double> { 45 },
            RequiredFittingCount = 4,
        };

        CandidateEngineeringValidator.ApplyReroute(candidate, target);

        Assert.Contains(candidate.ConstraintChecks, item => item.CheckId == "profile-aerodynamics-local-loss" && item.State == "Passed");
        Assert.Contains(candidate.ConstraintChecks, item => item.CheckId == "profile-aerodynamics" && item.State == "NeedsData");
        Assert.True(candidate.CostComponents["local_loss_pa_max"] > 0);
        Assert.False(candidate.EligibleForExecutionHandoff);
    }

    private static AnalysisGeometryElement Duct() => new AnalysisGeometryElement
    {
        ProfileShape = "Rectangular",
        WidthMillimeters = 500,
        HeightMillimeters = 300,
        FlowCubicMetersPerSecond = 0.2,
        FlowSource = "RBS_DUCT_FLOW_PARAM",
        AirTemperatureCelsius = 20,
        AirTemperatureSource = "NPlugin Air Temperature Celsius",
    };

    private static RoutingPreferenceRecord Rule(double coefficient) => new RoutingPreferenceRecord
    {
        GroupType = "Elbows",
        PartId = 42,
        PartName = "Elbow",
        CriteriaVerified = true,
        LossCoefficient = coefficient,
        LossCoefficientSource = "ParameterTypeId.RbsLossCoefficient",
        Criteria = new List<RoutingCriterionRecord>
        {
            new RoutingCriterionRecord { CriterionType = "PrimarySizeCriterion", RangeSemantics = "All" },
        },
    };
}
