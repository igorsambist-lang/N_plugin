using System;
using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.ClashAnalysis;

namespace NPlugin.ClashAnalysis.ML;

public sealed class RawModelPrediction
{
    public string Label { get; set; } = "";
    public float[] Scores { get; set; } = Array.Empty<float>();
    public List<string> SlotNames { get; set; } = new List<string>();
}

public sealed class CalibratedPrediction
{
    public string Label { get; set; } = "";
    public Dictionary<string, float> Scores { get; set; } = new Dictionary<string, float>(StringComparer.Ordinal);
    public double Confidence { get; set; }
}

public static class TemperatureScaling
{
    public static CalibrationReport Fit(IEnumerable<RawModelPrediction> predictions, IEnumerable<string> actual)
    {
        var pairs = predictions.Zip(actual, (prediction, label) => new { prediction, label })
            .Where(item => item.prediction.Scores.Length > 0 && item.prediction.Scores.Length == item.prediction.SlotNames.Count &&
                item.prediction.SlotNames.Contains(item.label, StringComparer.Ordinal) && item.prediction.Scores.All(value => !float.IsNaN(value) && !float.IsInfinity(value)))
            .ToList();
        if (pairs.Count == 0) return null;
        var before = pairs.Select(item => Probabilities(item.prediction.Scores, 1)).ToList();
        var bestTemperature = 1.0;
        var bestLoss = double.PositiveInfinity;
        for (var temperature = 0.25; temperature <= 8.0001; temperature += 0.25)
        {
            var loss = LogLoss(pairs.Select(item => item.label).ToList(), pairs.Select(item => Probabilities(item.prediction.Scores, temperature)).ToList(), pairs[0].prediction.SlotNames);
            if (loss < bestLoss) { bestLoss = loss; bestTemperature = temperature; }
        }
        var after = pairs.Select(item => Probabilities(item.prediction.Scores, bestTemperature)).ToList();
        return new CalibrationReport
        {
            Temperature = bestTemperature,
            SampleCount = pairs.Count,
            SlotNames = pairs[0].prediction.SlotNames.ToList(),
            LogLossBefore = LogLoss(pairs.Select(item => item.label).ToList(), before, pairs[0].prediction.SlotNames),
            LogLossAfter = LogLoss(pairs.Select(item => item.label).ToList(), after, pairs[0].prediction.SlotNames),
            BrierBefore = Brier(pairs.Select(item => item.label).ToList(), before, pairs[0].prediction.SlotNames),
            BrierAfter = Brier(pairs.Select(item => item.label).ToList(), after, pairs[0].prediction.SlotNames),
        };
    }

    public static CalibratedPrediction Apply(RawModelPrediction prediction, CalibrationReport calibration)
    {
        var probabilities = Probabilities(prediction.Scores, calibration?.Temperature ?? 1);
        var slots = calibration?.SlotNames?.Count == probabilities.Length ? calibration.SlotNames : prediction.SlotNames;
        var result = new CalibratedPrediction { Label = prediction.Label };
        for (var i = 0; i < probabilities.Length && i < slots.Count; i++) result.Scores[slots[i]] = (float)probabilities[i];
        result.Confidence = probabilities.Length == 0 ? 0 : probabilities.Max();
        return result;
    }

    private static double[] Probabilities(float[] scores, double temperature)
    {
        var isProbability = scores.All(value => value >= 0) && Math.Abs(scores.Sum(value => (double)value) - 1) < 1e-3;
        var logits = scores.Select(value => isProbability ? Math.Log(Math.Max(1e-12, value)) : value).ToArray();
        var maximum = logits.Max();
        var exponential = logits.Select(value => Math.Exp(value / temperature - maximum)).ToArray();
        var sum = exponential.Sum();
        return sum <= 0 || double.IsNaN(sum) ? Array.Empty<double>() : exponential.Select(value => value / sum).ToArray();
    }

    private static double LogLoss(List<string> actual, List<double[]> probabilities, List<string> slots)
    {
        var loss = 0.0;
        for (var i = 0; i < actual.Count; i++)
        {
            var index = slots.IndexOf(actual[i]);
            loss -= Math.Log(Math.Max(1e-12, probabilities[i][index]));
        }
        return loss / actual.Count;
    }

    private static double Brier(List<string> actual, List<double[]> probabilities, List<string> slots)
    {
        var score = 0.0;
        for (var i = 0; i < actual.Count; i++)
            for (var j = 0; j < slots.Count; j++)
            {
                var expected = slots[j] == actual[i] ? 1 : 0;
                score += Math.Pow(expected - probabilities[i][j], 2);
            }
        return score / actual.Count;
    }
}
