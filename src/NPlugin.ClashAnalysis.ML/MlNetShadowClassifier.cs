using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.ML;
using NPlugin.Core.ClashAnalysis;

namespace NPlugin.ClashAnalysis.ML;

public sealed class MlNetShadowClassifier : IShadowClassifier
{
    private readonly LocalModelRegistry _registry;
    private readonly Dictionary<string, LoadedShadowModel> _models = new Dictionary<string, LoadedShadowModel>(StringComparer.Ordinal);
    private readonly object _gate = new object();

    public MlNetShadowClassifier(LocalModelRegistry registry) { _registry = registry ?? throw new ArgumentNullException(nameof(registry)); }

    public ShadowPrediction Predict(string projectId, FeatureSnapshot features)
    {
        var model = Load(projectId, "Classification");
        if (model == null) return null;
        try
        {
            var raw = MlNetModelRunner.Predict(model.Transformer, model.Vectorizer, features);
            var calibrated = TemperatureScaling.Apply(raw, model.Manifest.Calibration);
            var ood = model.Vectorizer.IsOutOfDistribution(features);
            var confidence = model.Manifest.IsCalibrated ? calibrated.Confidence : (double?)null;
            var requiresReview = ood || confidence.HasValue && model.Manifest.ConfidenceThreshold.HasValue && confidence.Value < model.Manifest.ConfidenceThreshold.Value;
            var result = new ShadowPrediction
            {
                ModelId = model.Manifest.ModelId,
                ModelVersion = model.Manifest.Version,
                PredictedClassification = Enum.Parse<ClashClassification>(raw.Label),
                Scores = calibrated.Scores,
                IsCalibrated = model.Manifest.IsCalibrated,
                CalibratedConfidence = confidence,
                OutOfDistribution = ood,
                RequiresReview = requiresReview,
                DecisionBasis = "Shadow only; production rules unchanged",
            };
            var severity = Load(projectId, "Severity");
            if (severity != null)
            {
                var rawSeverity = MlNetModelRunner.Predict(severity.Transformer, severity.Vectorizer, features);
                if (Enum.TryParse<ClashSeverity>(rawSeverity.Label, out var severityValue)) result.PredictedSeverity = severityValue;
                var severityOod = severity.Vectorizer.IsOutOfDistribution(features);
                result.OutOfDistribution |= severityOod;
                result.RequiresReview |= severityOod;
            }
            return result;
        }
        catch (Exception ex)
        {
            return new ShadowPrediction
            {
                ModelId = model.Manifest.ModelId,
                ModelVersion = model.Manifest.Version,
                PredictedClassification = ClashClassification.NeedsReview,
                RequiresReview = true,
                DecisionBasis = "Shadow inference failed: " + ex.Message,
                IsCalibrated = false,
            };
        }
    }

    private LoadedShadowModel Load(string projectId, string target)
    {
        var key = projectId + "|" + target;
        lock (_gate)
        {
            if (!_models.TryGetValue(key, out var model))
            {
                model = _registry.LoadShadow(projectId, target);
                _models[key] = model;
            }
            return model;
        }
    }
}
