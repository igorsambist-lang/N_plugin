using System;
using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.ClashAnalysis;

namespace NPlugin.ClashAnalysis.ML;

public static class ClassificationMetricsCalculator
{
    public static ClassificationMetrics Calculate(IEnumerable<string> actual, IEnumerable<string> predicted)
    {
        var left = (actual ?? Enumerable.Empty<string>()).ToList();
        var right = (predicted ?? Enumerable.Empty<string>()).ToList();
        if (left.Count != right.Count) throw new ArgumentException("Actual/predicted count mismatch.");
        var labels = left.Concat(right).Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToList();
        var metrics = new ClassificationMetrics { Count = left.Count, Coverage = left.Count == 0 ? 0 : 1, AbstentionRate = 0, Calibration = "NotCalibrated" };
        if (left.Count > 0) metrics.Accuracy = left.Zip(right, (a, b) => a == b).Count(value => value) / (double)left.Count;
        foreach (var label in labels)
        {
            var tp = left.Zip(right, (a, b) => a == label && b == label).Count(value => value);
            var fp = left.Zip(right, (a, b) => a != label && b == label).Count(value => value);
            var fn = left.Zip(right, (a, b) => a == label && b != label).Count(value => value);
            var precision = tp + fp == 0 ? 0 : tp / (double)(tp + fp);
            var recall = tp + fn == 0 ? 0 : tp / (double)(tp + fn);
            metrics.PerClass.Add(new ClassMetric
            {
                Label = label,
                TruePositive = tp,
                FalsePositive = fp,
                FalseNegative = fn,
                Precision = precision,
                Recall = recall,
                F1 = precision + recall == 0 ? 0 : 2 * precision * recall / (precision + recall),
            });
        }
        metrics.MacroF1 = metrics.PerClass.Count == 0 ? 0 : metrics.PerClass.Average(item => item.F1);
        for (var i = 0; i < left.Count; i++) metrics.ConfusionMatrix[left[i] + "|" + right[i]] = metrics.ConfusionMatrix.TryGetValue(left[i] + "|" + right[i], out var count) ? count + 1 : 1;
        return metrics;
    }
}
