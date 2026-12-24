using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.ML;
using Microsoft.ML.Data;
using NPlugin.Core.ClashAnalysis;

namespace NPlugin.ClashAnalysis.ML;

public sealed class MlFeatureSchema
{
    public string SchemaVersion { get; set; } = "1.0";
    public List<string> NumericNames { get; set; } = new List<string>();
    public List<string> CategoricalNames { get; set; } = new List<string>();
    public Dictionary<string, List<string>> Vocabulary { get; set; } = new Dictionary<string, List<string>>(StringComparer.Ordinal);
}

public sealed class MlFeatureVectorizer
{
    private readonly MlFeatureSchema _schema;
    public MlFeatureVectorizer(MlFeatureSchema schema) { _schema = schema ?? throw new ArgumentNullException(nameof(schema)); }
    public MlFeatureSchema Schema => _schema;
    public int VectorLength => _schema.NumericNames.Count * 2 + _schema.CategoricalNames.Sum(name => _schema.Vocabulary[name].Count + 2);

    public static MlFeatureVectorizer Fit(IEnumerable<LearningDatasetRow> rows)
    {
        var list = (rows ?? Enumerable.Empty<LearningDatasetRow>()).ToList();
        var schema = new MlFeatureSchema
        {
            NumericNames = list.SelectMany(row => row.Features.Numeric.Keys).Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToList(),
            CategoricalNames = list.SelectMany(row => row.Features.Categorical.Keys).Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToList(),
        };
        foreach (var name in schema.CategoricalNames)
            schema.Vocabulary[name] = list.Select(row => row.Features.Categorical.TryGetValue(name, out var value) ? value ?? "" : "")
                .Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToList();
        return new MlFeatureVectorizer(schema);
    }

    public bool IsOutOfDistribution(FeatureSnapshot features)
    {
        if (features?.Categorical == null) return true;
        return _schema.CategoricalNames.Any(name => features.Categorical.TryGetValue(name, out var value) &&
            !string.IsNullOrWhiteSpace(value) && !_schema.Vocabulary[name].Contains(value));
    }

    public float[] Vectorize(FeatureSnapshot features)
    {
        features = features ?? new FeatureSnapshot();
        var values = new List<float>();
        foreach (var name in _schema.NumericNames)
        {
            values.Add(features.Numeric.TryGetValue(name, out var value) ? (float)value : 0);
            values.Add(features.Numeric.ContainsKey(name) ? 0 : 1);
        }
        foreach (var name in _schema.CategoricalNames)
        {
            var value = features.Categorical.TryGetValue(name, out var current) ? current ?? "" : "";
            foreach (var known in _schema.Vocabulary[name]) values.Add(value == known ? 1 : 0);
            values.Add(string.IsNullOrWhiteSpace(value) ? 1 : 0);
            var unknown = !string.IsNullOrWhiteSpace(value) && !_schema.Vocabulary[name].Contains(value);
            values.Add(unknown ? 1 : 0);
        }
        return values.ToArray();
    }
}

public sealed class MlInput
{
    [ColumnName("Features")]
    public float[] Features { get; set; }
    [ColumnName("Label")]
    public string Label { get; set; }
}

public sealed class MlPrediction
{
    public string PredictedLabel { get; set; }
    public float[] Score { get; set; }
}

public static class MlInputData
{
    public static IDataView Single(MlFeatureVectorizer vectorizer, FeatureSnapshot features)
    {
        var definition = SchemaDefinition.Create(typeof(MlInput));
        definition["Features"].ColumnType = new VectorDataViewType(NumberDataViewType.Single, vectorizer.VectorLength);
        return new MLContext().Data.LoadFromEnumerable(new[]
        {
            new MlInput { Features = vectorizer.Vectorize(features) },
        }, definition);
    }
}
