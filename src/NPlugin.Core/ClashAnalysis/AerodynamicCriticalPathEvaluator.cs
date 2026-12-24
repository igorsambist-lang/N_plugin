using System;
using System.Collections.Generic;

namespace NPlugin.Core.ClashAnalysis;

public sealed class AerodynamicCriticalPathResult
{
    public string State { get; set; } = "NeedsData";
    public string MissingData { get; set; } = "";
    public double? BaselinePressureLossPascals { get; set; }
    public double? MinimumUpdatedPressureLossPascals { get; set; }
    public double? MaximumUpdatedPressureLossPascals { get; set; }
}

public static class AerodynamicCriticalPathEvaluator
{
    public static AerodynamicCriticalPathResult Evaluate(AnalysisGeometryElement target, double? minimumAddedPascals, double? maximumAddedPascals)
    {
        if (target == null) throw new ArgumentNullException(nameof(target));
        var result = new AerodynamicCriticalPathResult();
        var missing = new List<string>();
        if (!target.SystemCriticalPathVerified || string.IsNullOrWhiteSpace(target.SystemCriticalPathSource)) missing.Add("verified critical path/source");
        if (!target.SystemCriticalPathPressureLossPascals.HasValue || target.SystemCriticalPathPressureLossPascals.Value < 0) missing.Add("baseline pressure loss");
        if (!minimumAddedPascals.HasValue || !maximumAddedPascals.HasValue || minimumAddedPascals.Value < 0 || maximumAddedPascals.Value < minimumAddedPascals.Value)
            missing.Add("added local+friction loss");
        if (missing.Count > 0)
        {
            result.MissingData = string.Join(", ", missing);
            return result;
        }
        var minimum = target.SystemCriticalPathPressureLossPascals.Value + minimumAddedPascals.Value;
        var maximum = target.SystemCriticalPathPressureLossPascals.Value + maximumAddedPascals.Value;
        if (double.IsNaN(minimum) || double.IsNaN(maximum) || double.IsInfinity(minimum) || double.IsInfinity(maximum))
        {
            result.MissingData = "non-finite calculation input";
            return result;
        }
        result.State = "Passed";
        result.BaselinePressureLossPascals = target.SystemCriticalPathPressureLossPascals;
        result.MinimumUpdatedPressureLossPascals = minimum;
        result.MaximumUpdatedPressureLossPascals = maximum;
        return result;
    }
}
