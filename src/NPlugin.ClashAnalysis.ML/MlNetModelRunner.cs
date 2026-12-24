using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.ML;
using Microsoft.ML.Data;
using NPlugin.Core.ClashAnalysis;

namespace NPlugin.ClashAnalysis.ML;

public static class MlNetModelRunner
{
    public static RawModelPrediction Predict(ITransformer transformer, MlFeatureVectorizer vectorizer, FeatureSnapshot features)
    {
        var ml = new MLContext(42);
        var input = MlInputData.Single(vectorizer, features);
        var transformed = transformer.Transform(input);
        var prediction = ml.Data.CreateEnumerable<MlPrediction>(transformed, false).Single();
        var result = new RawModelPrediction { Label = prediction.PredictedLabel ?? "", Scores = prediction.Score ?? Array.Empty<float>() };
        var scoreColumn = transformed.Schema.GetColumnOrNull("Score");
        if (scoreColumn != null)
        {
            var slots = new VBuffer<ReadOnlyMemory<char>>();
            scoreColumn.Value.Annotations.GetValue("SlotNames", ref slots);
            if (slots.Length == result.Scores.Length)
                result.SlotNames = slots.DenseValues().Select(value => value.ToString()).ToList();
        }
        return result;
    }
}
