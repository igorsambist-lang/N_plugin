using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.ML;
using Microsoft.ML.Data;
using NPlugin.Core;
using NPlugin.Core.ClashAnalysis;

namespace NPlugin.ClashAnalysis.ML;

public sealed class ModelTrainingResult
{
    public ClashModelManifest Manifest { get; set; } = new ClashModelManifest();
    public string Directory { get; set; } = "";
}

public sealed class MlNetTrainingService
{
    private readonly LocalModelRegistry _registry;
    public MlNetTrainingService(LocalModelRegistry registry) { _registry = registry ?? throw new ArgumentNullException(nameof(registry)); }

    public ModelTrainingResult Train(LearningDataset dataset, string projectId, string author) => TrainTarget(dataset, projectId, author, "Classification");

    public ModelTrainingResult TrainSeverity(LearningDataset dataset, string projectId, string author) => TrainTarget(dataset, projectId, author, "Severity");

    public TransferEvaluationReport EvaluateTransfer(string sourceProjectId, string modelId, int version, LearningDataset targetDataset,
        string targetProjectId, string target = "Classification")
    {
        if (targetDataset == null) throw new ArgumentNullException(nameof(targetDataset));
        var model = _registry.LoadModel(sourceProjectId, modelId, version);
        if (model.Manifest.Target != target) throw new InvalidDataException("Target модели не совпадает с оценкой.");
        var rows = targetDataset.Rows.Where(row => row.ProjectId == targetProjectId).ToList();
        var actual = rows.Select(row => target == "Severity" ? row.Severity.ToString() : row.Classification.ToString()).ToList();
        var predictions = rows.Select(row => MlNetModelRunner.Predict(model.Transformer, model.Vectorizer, row.Features)).ToList();
        var metrics = ClassificationMetricsCalculator.Calculate(actual, predictions.Select(item => item.Label));
        if (model.Manifest.Calibration != null)
        {
            var coverage = predictions.Select(item => TemperatureScaling.Apply(item, model.Manifest.Calibration).Confidence >= (model.Manifest.ConfidenceThreshold ?? 0)).ToList();
            metrics.Coverage = coverage.Count == 0 ? 0 : coverage.Count(value => value) / (double)coverage.Count;
            metrics.AbstentionRate = 1 - metrics.Coverage;
            metrics.Calibration = model.Manifest.Calibration.Method;
        }
        return new TransferEvaluationReport
        {
            SourceProjectId = sourceProjectId,
            TargetProjectId = targetProjectId,
            ModelId = modelId,
            ModelVersion = version,
            Target = target,
            DatasetHash = targetDataset.DatasetHash,
            Metrics = metrics,
        };
    }

    private ModelTrainingResult TrainTarget(LearningDataset dataset, string projectId, string author, string target)
    {
        if (dataset == null) throw new ArgumentNullException(nameof(dataset));
        if (string.IsNullOrWhiteSpace(author)) throw new ArgumentNullException(nameof(author));
        var split = LearningDatasetSplitter.Split(dataset);
        var vectorizer = MlFeatureVectorizer.Fit(split.Train);
        var train = Inputs(split.Train, vectorizer, target);
        if (train.Select(item => item.Label).Distinct(StringComparer.Ordinal).Count() < 2)
            throw new InvalidOperationException("Нужны как минимум два класса " + target + " в train; редкие случаи остаются в очереди разметки.");
        var logistic = TrainCandidate("SdcaMaximumEntropy", train, split, vectorizer, 42, false, target);
        var forest = TrainCandidate("LightGBM", train, split, vectorizer, 42, true, target);
        var selected = forest.Manifest.ValidationMetrics.MacroF1 > logistic.Manifest.ValidationMetrics.MacroF1 ? forest : logistic;
        selected.Manifest.ProjectId = projectId;
        selected.Manifest.Author = author;
        selected.Manifest.Target = target;
        selected.Manifest.DatasetHash = dataset.DatasetHash;
        selected.Manifest.FeatureSchemaVersion = dataset.FeatureSchemaVersion;
        var rawValidation = RawPredictions(selected.Transformer, split.Validation, vectorizer, target);
        var calibration = TemperatureScaling.Fit(rawValidation.Select(item => item.Prediction), rawValidation.Select(item => item.Actual));
        selected.Manifest.Calibration = calibration;
        selected.Manifest.IsCalibrated = calibration != null;
        if (calibration != null)
            selected.Manifest.ConfidenceThreshold = ConfidenceThreshold(rawValidation, calibration);
        selected.Manifest.TestMetrics = Evaluate(selected.Transformer, split.Test, vectorizer, target, calibration, selected.Manifest.ConfidenceThreshold);
        selected.Manifest.RuleBaselineTestMetrics = ClassificationMetricsCalculator.Calculate(
            split.Test.Select(item => target == "Severity" ? item.RuleSeverity.ToString() : item.RuleClassification.ToString()),
            split.Test.Select(item => target == "Severity" ? item.Severity.ToString() : item.Classification.ToString()));
        selected.Manifest.Mode = "Shadow";
        selected.Manifest.Approved = false;
        selected.Manifest.ProductionAllowed = false;
        return _registry.Register(selected.Transformer, LoadInputs(train, vectorizer), selected.Manifest, vectorizer.Schema, dataset);
    }

    private static Candidate TrainCandidate(string algorithm, List<MlInput> train, LearningDatasetSplit split, MlFeatureVectorizer vectorizer,
        int seed, bool forest, string target)
    {
        var ml = new MLContext(seed);
        var data = LoadInputs(train, vectorizer);
        IEstimator<ITransformer> trainer = forest
            ? ml.MulticlassClassification.Trainers.LightGbm(labelColumnName: "LabelKey")
            : ml.MulticlassClassification.Trainers.SdcaMaximumEntropy(labelColumnName: "LabelKey");
        var pipeline = ml.Transforms.Conversion.MapValueToKey("LabelKey", "Label")
            .Append(trainer)
            .Append(ml.Transforms.Conversion.MapKeyToValue("PredictedLabel"));
        ITransformer transformer = pipeline.Fit(data);
        return new Candidate
        {
            Transformer = transformer,
            Manifest = new ClashModelManifest
            {
                Algorithm = algorithm,
                Seed = seed,
                ValidationMetrics = Evaluate(transformer, split.Validation, vectorizer, target, null, null),
                Hyperparameters = new Dictionary<string, string>
                {
                    ["trainer"] = algorithm,
                    ["features"] = "numeric+missing+one-hot+unknown; vocabulary fitted on train only",
                },
            },
        };
    }

    private static ClassificationMetrics Evaluate(ITransformer transformer, List<LearningDatasetRow> rows, MlFeatureVectorizer vectorizer,
        string target, CalibrationReport calibration, double? threshold)
    {
        var raw = RawPredictions(transformer, rows, vectorizer, target);
        var actual = raw.Select(item => item.Actual).ToList();
        var predicted = raw.Select(item => item.Prediction.Label).ToList();
        var metrics = ClassificationMetricsCalculator.Calculate(actual, predicted);
        if (calibration != null)
        {
            metrics.Calibration = calibration.Method;
            var coverage = raw.Select(item => TemperatureScaling.Apply(item.Prediction, calibration).Confidence >= (threshold ?? 0)).ToList();
            metrics.Coverage = coverage.Count == 0 ? 0 : coverage.Count(value => value) / (double)coverage.Count;
            metrics.AbstentionRate = 1 - metrics.Coverage;
        }
        return metrics;
    }

    private static List<RawPredictionWithLabel> RawPredictions(ITransformer transformer, IEnumerable<LearningDatasetRow> rows,
        MlFeatureVectorizer vectorizer, string target)
    {
        return rows.Select(row => new RawPredictionWithLabel
        {
            Actual = target == "Severity" ? row.Severity.ToString() : row.Classification.ToString(),
            Prediction = MlNetModelRunner.Predict(transformer, vectorizer, row.Features),
        }).ToList();
    }

    private static double ConfidenceThreshold(IEnumerable<RawPredictionWithLabel> rows, CalibrationReport calibration)
    {
        var values = rows.Select(item => TemperatureScaling.Apply(item.Prediction, calibration).Confidence).OrderBy(value => value).ToList();
        return values.Count == 0 ? 0 : values[Math.Min(values.Count - 1, (int)Math.Floor(values.Count * 0.1))];
    }

    private static IDataView LoadInputs(List<MlInput> rows, MlFeatureVectorizer vectorizer)
    {
        var definition = SchemaDefinition.Create(typeof(MlInput));
        definition["Features"].ColumnType = new VectorDataViewType(NumberDataViewType.Single, vectorizer.VectorLength);
        return new MLContext(42).Data.LoadFromEnumerable(rows, definition);
    }

    private static List<MlInput> Inputs(IEnumerable<LearningDatasetRow> rows, MlFeatureVectorizer vectorizer, string target = "Classification")
    {
        return rows.Select(row => new MlInput
        {
            Label = target == "Severity" ? row.Severity.ToString() : row.Classification.ToString(),
            Features = vectorizer.Vectorize(row.Features),
        }).ToList();
    }

    private sealed class Candidate
    {
        public ITransformer Transformer { get; set; }
        public ClashModelManifest Manifest { get; set; }
    }

    private sealed class RawPredictionWithLabel
    {
        public string Actual { get; set; }
        public RawModelPrediction Prediction { get; set; }
    }
}

public sealed class LocalModelRegistry
{
    private readonly string _root;
    public LocalModelRegistry(string root) { _root = root ?? throw new ArgumentNullException(nameof(root)); }
    public static string DefaultRoot => Path.Combine(Paths.BaseDir, "clash-analysis-models");

    public ModelTrainingResult Register(ITransformer transformer, IDataView trainingSchema, ClashModelManifest manifest,
        MlFeatureSchema schema, LearningDataset dataset)
    {
        if (transformer == null || manifest == null || schema == null) throw new ArgumentNullException(nameof(manifest));
        manifest.Version = NextVersion(manifest.ProjectId, manifest.ModelId);
        manifest.ProductionAllowed = false;
        manifest.Approved = false;
        manifest.Mode = "Shadow";
        var directory = Path.Combine(_root, Safe(manifest.ProjectId), manifest.ModelId + "-v" + manifest.Version);
        Directory.CreateDirectory(directory);
        using (var stream = File.Create(Path.Combine(directory, "model.zip")))
            new MLContext(manifest.Seed).Model.Save(transformer, trainingSchema.Schema, stream);
        File.WriteAllText(Path.Combine(directory, "schema.json"), Json.Serialize(schema));
        File.WriteAllText(Path.Combine(directory, "manifest.json"), Json.Serialize(manifest));
        File.WriteAllText(Path.Combine(directory, "dataset.jsonl"), string.Join("\n", dataset.Rows.Select(Json.SerializeCompact)) + "\n");
        File.WriteAllText(Path.Combine(directory, "active-learning-queue.json"), Json.Serialize(dataset.ActiveLearningQueue));
        return new ModelTrainingResult { Manifest = manifest, Directory = directory };
    }

    public void ActivateShadow(string projectId, string modelId, int version, string author = "", string target = "Classification")
    {
        var manifest = LoadManifest(projectId, modelId, version);
        if (manifest.ProductionAllowed || manifest.Target != target) throw new InvalidOperationException("Shadow target не совпадает с моделью.");
        var directory = Path.Combine(_root, Safe(projectId));
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, ShadowFile(target)), Json.Serialize(new ModelReference { ModelId = modelId, Version = version }));
        AuditShadow(projectId, "Activate", modelId, version, author, target);
    }

    public void RollbackShadow(string projectId, string author = "", string target = null)
    {
        var directory = Path.Combine(_root, Safe(projectId));
        foreach (var current in target == null ? new[] { "Classification", "Severity" } : new[] { target })
        {
            var path = Path.Combine(directory, ShadowFile(current));
            if (File.Exists(path)) File.Delete(path);
        }
        AuditShadow(projectId, "Rollback", "", 0, author, target ?? "All");
    }

    private void AuditShadow(string projectId, string action, string modelId, int version, string author, string target)
    {
        var directory = Path.Combine(_root, Safe(projectId));
        Directory.CreateDirectory(directory);
        File.AppendAllText(Path.Combine(directory, "shadow-history.jsonl"), Json.SerializeCompact(new
        {
            AtUtc = DateTime.UtcNow,
            Action = action,
            ModelId = modelId,
            Version = version,
            Author = author ?? "",
            Target = target,
        }) + "\n");
    }

    public LoadedShadowModel LoadShadow(string projectId, string target = "Classification")
    {
        var path = Path.Combine(_root, Safe(projectId), ShadowFile(target));
        if (!File.Exists(path)) return null;
        var reference = Json.Deserialize<ModelReference>(File.ReadAllText(path));
        return LoadModel(projectId, reference.ModelId, reference.Version);
    }

    public LoadedShadowModel LoadModel(string projectId, string modelId, int version)
    {
        var directory = Path.Combine(_root, Safe(projectId), modelId + "-v" + version);
        var manifest = LoadManifest(projectId, modelId, version);
        if (manifest.ProductionAllowed) throw new InvalidDataException("Shadow registry содержит недопустимый production flag.");
        var ml = new MLContext(manifest.Seed);
        var transformer = ml.Model.Load(Path.Combine(directory, "model.zip"), out _);
        var schema = Json.Deserialize<MlFeatureSchema>(File.ReadAllText(Path.Combine(directory, "schema.json")));
        return new LoadedShadowModel { Manifest = manifest, Transformer = transformer, Vectorizer = new MlFeatureVectorizer(schema) };
    }

    private static string ShadowFile(string target) => target == "Severity" ? "shadow-severity.json" : "shadow.json";

    private ClashModelManifest LoadManifest(string projectId, string modelId, int version)
    {
        var path = Path.Combine(_root, Safe(projectId), modelId + "-v" + version, "manifest.json");
        return Json.Deserialize<ClashModelManifest>(File.ReadAllText(path)) ?? throw new InvalidDataException("Model manifest отсутствует.");
    }

    private int NextVersion(string projectId, string modelId)
    {
        var directory = Path.Combine(_root, Safe(projectId));
        if (!Directory.Exists(directory)) return 1;
        return Directory.GetDirectories(directory, modelId + "-v*").Select(Path.GetFileName)
            .Select(name => int.TryParse(name.Substring(name.LastIndexOf("-v", StringComparison.Ordinal) + 2), out var version) ? version : 0)
            .DefaultIfEmpty(0).Max() + 1;
    }

    private static string Safe(string value) => string.Join("_", (value ?? "").Split(Path.GetInvalidFileNameChars()));

    private sealed class ModelReference
    {
        public string ModelId { get; set; } = "";
        public int Version { get; set; }
    }
}

public sealed class LoadedShadowModel
{
    public ClashModelManifest Manifest { get; set; }
    public ITransformer Transformer { get; set; }
    public MlFeatureVectorizer Vectorizer { get; set; }
}
