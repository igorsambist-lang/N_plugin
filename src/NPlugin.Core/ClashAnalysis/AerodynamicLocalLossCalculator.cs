using System;
using System.Collections.Generic;
using System.Linq;

namespace NPlugin.Core.ClashAnalysis;

public sealed class AerodynamicLocalLossResult
{
    public string State { get; set; } = "NeedsData";
    public string MissingData { get; set; } = "";
    public int FittingCount { get; set; }
    public int CompatibleRuleCount { get; set; }
    public double? VelocityMetersPerSecond { get; set; }
    public double? DynamicPressurePascals { get; set; }
    public double? MinimumLocalLossPascals { get; set; }
    public double? MaximumLocalLossPascals { get; set; }
}

public static class AerodynamicLocalLossCalculator
{
    public static AerodynamicLocalLossResult Evaluate(AnalysisGeometryElement target, int fittingCount,
        IEnumerable<RoutingPreferenceRecord> compatibleRules)
    {
        if (target == null) throw new ArgumentNullException(nameof(target));
        var result = new AerodynamicLocalLossResult { FittingCount = fittingCount };
        var rules = (compatibleRules ?? Enumerable.Empty<RoutingPreferenceRecord>()).Where(item => item != null).ToList();
        result.CompatibleRuleCount = rules.Count;
        if (fittingCount == 0)
        {
            result.State = "Passed";
            result.MinimumLocalLossPascals = 0;
            result.MaximumLocalLossPascals = 0;
            return result;
        }
        var missing = new List<string>();
        if (fittingCount < 0) missing.Add("fittingCount");
        if (!target.FlowCubicMetersPerSecond.HasValue || target.FlowCubicMetersPerSecond.Value <= 0 || string.IsNullOrWhiteSpace(target.FlowSource)) missing.Add("flow/source");
        if (!target.AirTemperatureCelsius.HasValue || target.AirTemperatureCelsius.Value <= -273.15 || string.IsNullOrWhiteSpace(target.AirTemperatureSource)) missing.Add("temperature/source");
        var areaSquareMeters = AerodynamicSectionMetrics.AreaSquareMeters(target);
        if (!areaSquareMeters.HasValue) missing.Add("profile area");
        if (rules.Count == 0) missing.Add("size+angle compatible rules");
        if (rules.Any(rule => !rule.LossCoefficient.HasValue || rule.LossCoefficient.Value < 0 || string.IsNullOrWhiteSpace(rule.LossCoefficientSource)))
            missing.Add("loss coefficient/source");
        if (missing.Count > 0)
        {
            result.MissingData = string.Join(", ", missing.Distinct(StringComparer.Ordinal));
            return result;
        }

        var velocity = target.FlowCubicMetersPerSecond.Value / areaSquareMeters.Value;
        var density = 353.0 / (273.0 + target.AirTemperatureCelsius.Value);
        var dynamicPressure = density * velocity * velocity / 2.0;
        var losses = rules.Select(rule => fittingCount * rule.LossCoefficient.Value * dynamicPressure).ToList();
        if (double.IsNaN(dynamicPressure) || double.IsInfinity(dynamicPressure) || losses.Any(value => double.IsNaN(value) || double.IsInfinity(value)))
        {
            result.MissingData = "non-finite calculation input";
            return result;
        }
        result.State = "Passed";
        result.VelocityMetersPerSecond = velocity;
        result.DynamicPressurePascals = dynamicPressure;
        result.MinimumLocalLossPascals = losses.Min();
        result.MaximumLocalLossPascals = losses.Max();
        return result;
    }

}
