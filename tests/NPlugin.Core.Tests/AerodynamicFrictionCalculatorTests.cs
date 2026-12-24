using System;
using System.Collections.Generic;
using NPlugin.Core.ClashAnalysis;
using Xunit;

namespace NPlugin.Core.Tests;

public class AerodynamicFrictionCalculatorTests
{
    [Fact]
    public void RigidRectangularDuct_ComputesAddedFrictionInSiUnits()
    {
        var result = AerodynamicFrictionCalculator.Evaluate(Duct(), 250);
        var velocity = 0.2 / 0.15;
        var hydraulicDiameter = 2.0 * 0.5 * 0.3 / (0.5 + 0.3);
        var reynolds = velocity * hydraulicDiameter / 1.506E-05;
        var roughness = 0.09 / 1000.0;
        var beta = reynolds * roughness / hydraulicDiameter;
        double perMeter;
        if (beta <= 10)
            perMeter = 55.8446 * velocity * velocity / (hydraulicDiameter * Math.Pow(reynolds, 0.25) * 293.0);
        else if (beta <= 500)
            perMeter = 19.415 * Math.Pow(roughness / hydraulicDiameter + 68.0 / reynolds, 0.25) * velocity * velocity / (hydraulicDiameter * 293.0);
        else
            perMeter = 19.415 * Math.Pow(roughness / hydraulicDiameter, 0.25) * velocity * velocity / (hydraulicDiameter * 293.0);

        Assert.Equal("Passed", result.State);
        Assert.Equal(reynolds, result.ReynoldsNumber.Value, 5);
        Assert.Equal(perMeter, result.FrictionPascalsPerMeter.Value, 8);
        Assert.Equal(perMeter * 0.25, result.AddedFrictionPascals.Value, 8);
    }

    [Fact]
    public void FlexibleDuct_UsesDocumentedFlexibleFormulaWithoutRoughness()
    {
        var target = Duct();
        target.IsFlexibleDuct = true;
        target.RoughnessMillimeters = null;
        target.RoughnessSource = "";

        var result = AerodynamicFrictionCalculator.Evaluate(target, 250);
        var hydraulicDiameter = 2.0 * 0.5 * 0.3 / (0.5 + 0.3);
        var expected = 0.05 * Math.Pow(0.2 / 0.15, 2) * (353.0 / 293.0) / hydraulicDiameter * 0.25;

        Assert.Equal("Passed", result.State);
        Assert.Equal(expected, result.AddedFrictionPascals.Value, 8);
    }

    [Fact]
    public void ZeroAddedLength_ReturnsZeroWithoutOtherInputs()
    {
        var result = AerodynamicFrictionCalculator.Evaluate(new AnalysisGeometryElement(), 0);

        Assert.Equal("Passed", result.State);
        Assert.Equal(0, result.AddedFrictionPascals);
    }

    [Fact]
    public void MissingRoughnessOrTemperatureSource_RemainsNeedsData()
    {
        foreach (var mutate in new Action<AnalysisGeometryElement>[]
        {
            target => { target.RoughnessMillimeters = null; },
            target => { target.AirTemperatureSource = ""; },
        })
        {
            var target = Duct();
            mutate(target);
            var result = AerodynamicFrictionCalculator.Evaluate(target, 250);
            Assert.Equal("NeedsData", result.State);
            Assert.Null(result.AddedFrictionPascals);
        }
    }

    [Fact]
    public void TemperatureOutsideViscosityTable_IsNotExtrapolated()
    {
        var target = Duct();
        target.AirTemperatureCelsius = 500;

        var result = AerodynamicFrictionCalculator.Evaluate(target, 250);

        Assert.Equal("NeedsData", result.State);
        Assert.Contains("viscosity range", result.MissingData);
    }

    [Fact]
    public void Candidate_SumsLocalLossAndFrictionWithoutOpeningFullHandoff()
    {
        var target = Duct();
        target.Category = "Воздуховоды";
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

        Assert.Contains(candidate.ConstraintChecks, item => item.CheckId == "profile-aerodynamics-added-friction" && item.State == "Passed");
        var expected = candidate.CostComponents["local_loss_pa_max"] + candidate.CostComponents["added_friction_pa"];
        Assert.Equal(expected, candidate.CostComponents["added_pressure_loss_pa_max"], 8);
        Assert.Contains(candidate.ConstraintChecks, item => item.CheckId == "profile-aerodynamics" && item.State == "NeedsData");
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
        RoughnessMillimeters = 0.09,
        RoughnessSource = "DuctType roughness",
        IsFlexibleDuct = false,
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
