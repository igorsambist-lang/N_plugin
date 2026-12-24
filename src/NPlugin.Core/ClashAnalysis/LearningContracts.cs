using System;
using System.Collections.Generic;

namespace NPlugin.Core.ClashAnalysis;

public sealed class LearningDataset
{
    public string SchemaVersion { get; set; } = "1.0";
    public string FeatureSchemaVersion { get; set; } = "1.0";
    public string DatasetHash { get; set; } = "";
    public List<LearningDatasetRow> Rows { get; set; } = new List<LearningDatasetRow>();
    public List<ActiveLearningItem> ActiveLearningQueue { get; set; } = new List<ActiveLearningItem>();
}

public sealed class ActiveLearningItem
{
    public string ProjectId { get; set; } = "";
    public string AnalysisRunId { get; set; } = "";
    public string ResultId { get; set; } = "";
    public string Reason { get; set; } = "";
    public FeatureSnapshot Features { get; set; } = new FeatureSnapshot();
}

public sealed class LearningDatasetRow
{
    public string ProjectId { get; set; } = "";
    public string ProblemKey { get; set; } = "";
    public string AnalysisRunId { get; set; } = "";
    public string ResultId { get; set; } = "";
    public DateTime LabelledAtUtc { get; set; }
    public FeatureSnapshot Features { get; set; } = new FeatureSnapshot();
    public ClashClassification Classification { get; set; }
    public ClashClassification RuleClassification { get; set; }
    public ClashSeverity RuleSeverity { get; set; }
    public ClashSeverity Severity { get; set; }
    public string CandidateOutcome { get; set; } = "";
}

public sealed class LearningDatasetSplit
{
    public List<LearningDatasetRow> Train { get; set; } = new List<LearningDatasetRow>();
    public List<LearningDatasetRow> Validation { get; set; } = new List<LearningDatasetRow>();
    public List<LearningDatasetRow> Test { get; set; } = new List<LearningDatasetRow>();
}

public sealed class ClassMetric
{
    public string Label { get; set; } = "";
    public int TruePositive { get; set; }
    public int FalsePositive { get; set; }
    public int FalseNegative { get; set; }
    public double Precision { get; set; }
    public double Recall { get; set; }
    public double F1 { get; set; }
}

public sealed class ClassificationMetrics
{
    public int Count { get; set; }
    public double Accuracy { get; set; }
    public double MacroF1 { get; set; }
    public double Coverage { get; set; }
    public double AbstentionRate { get; set; }
    public string Calibration { get; set; } = "NotCalibrated";
    public Dictionary<string, int> ConfusionMatrix { get; set; } = new Dictionary<string, int>(StringComparer.Ordinal);
    public List<ClassMetric> PerClass { get; set; } = new List<ClassMetric>();
}

public sealed class CalibrationReport
{
    public string Method { get; set; } = "TemperatureScaling-v1";
    public double Temperature { get; set; } = 1;
    public int SampleCount { get; set; }
    public double LogLossBefore { get; set; }
    public double LogLossAfter { get; set; }
    public double BrierBefore { get; set; }
    public double BrierAfter { get; set; }
    public List<string> SlotNames { get; set; } = new List<string>();
}

public sealed class ClashModelManifest
{
    public string ModelId { get; set; } = Guid.NewGuid().ToString("N");
    public int Version { get; set; } = 1;
    public string ProjectId { get; set; } = "";
    public string Algorithm { get; set; } = "";
    public string Target { get; set; } = "Classification";
    public CalibrationReport Calibration { get; set; }
    public double? ConfidenceThreshold { get; set; }
    public string FeatureSchemaVersion { get; set; } = "1.0";
    public string DatasetHash { get; set; } = "";
    public int Seed { get; set; } = 42;
    public Dictionary<string, string> Hyperparameters { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
    public ClassificationMetrics ValidationMetrics { get; set; } = new ClassificationMetrics();
    public ClassificationMetrics TestMetrics { get; set; } = new ClassificationMetrics();
    public ClassificationMetrics RuleBaselineTestMetrics { get; set; } = new ClassificationMetrics();
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public string Author { get; set; } = "";
    public bool Approved { get; set; }
    public bool ProductionAllowed { get; set; }
    public bool IsCalibrated { get; set; }
    public string Mode { get; set; } = "Shadow";
}

public sealed class ShadowPrediction
{
    public string ModelId { get; set; } = "";
    public int ModelVersion { get; set; }
    public ClashClassification PredictedClassification { get; set; }
    public ClashSeverity? PredictedSeverity { get; set; }
    public bool RequiresReview { get; set; }
    public bool OutOfDistribution { get; set; }
    public Dictionary<string, float> Scores { get; set; } = new Dictionary<string, float>(StringComparer.Ordinal);
    public bool IsCalibrated { get; set; }
    public double? CalibratedConfidence { get; set; }
    public string DecisionBasis { get; set; } = "Shadow only; production rules unchanged";
}

public sealed class TransferEvaluationReport
{
    public string SourceProjectId { get; set; } = "";
    public string TargetProjectId { get; set; } = "";
    public string ModelId { get; set; } = "";
    public int ModelVersion { get; set; }
    public string Target { get; set; } = "Classification";
    public string DatasetHash { get; set; } = "";
    public ClassificationMetrics Metrics { get; set; } = new ClassificationMetrics();
    public DateTime EvaluatedAtUtc { get; set; } = DateTime.UtcNow;
}

public interface IShadowClassifier
{
    ShadowPrediction Predict(string projectId, FeatureSnapshot features);
}
