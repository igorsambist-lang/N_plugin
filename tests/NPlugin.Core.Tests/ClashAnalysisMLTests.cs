using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NPlugin.Core.ClashAnalysis;
using NPlugin.Core.Coordination;
using NPlugin.ClashAnalysis.ML;
using Xunit;

namespace NPlugin.Core.Tests;

public class ClashAnalysisMLTests
{
    [Fact]
    public void Dataset_UsesExplicitLabelsAndPreventsProblemLeakage()
    {
        var snapshots = Snapshots(12);
        var rejected = snapshots[0].Results[0];
        rejected.Review.State = ReviewState.Rejected;
        rejected.Review.Classification = null;
        rejected.Review.Resolution = ResolutionState.Open;
        var pending = Snapshots(1)[0];
        pending.Results[0].Review.Classification = null;
        pending.Results[0].Review.AtUtc = null;
        pending.Results[0].Review.State = ReviewState.Pending;
        pending.Results[0].Assessment.Classification = ClashClassification.NeedsReview;
        snapshots.Add(pending);

        var dataset = LearningDatasetBuilder.Build(snapshots);
        var split = LearningDatasetSplitter.Split(dataset);

        Assert.Equal(11, dataset.Rows.Count);
        Assert.Single(dataset.ActiveLearningQueue);
        LearningDatasetSplitter.Validate(split);
        var train = split.Train.Select(row => row.ProblemKey).ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain(split.Test, row => train.Contains(row.ProblemKey));
        Assert.DoesNotContain(split.Validation, row => train.Contains(row.ProblemKey));
    }

    [Fact]
    public void Dataset_SameProblemAcrossRuns_IsLatestSingleLabelAndCannotSplit()
    {
        var snapshot = Snapshots(1)[0];
        var second = Snapshots(1)[0];
        second.Manifest.AnalysisRunId = "A2";
        second.Results[0].Review.AtUtc = snapshot.Results[0].Review.AtUtc.Value.AddDays(1);
        second.Results[0].Review.Classification = ClashClassification.ActionableReal;
        var dataset = LearningDatasetBuilder.Build(new[] { snapshot, second });

        Assert.Single(dataset.Rows);
        Assert.Equal(ClashClassification.ActionableReal, dataset.Rows[0].Classification);
        Assert.Throws<InvalidOperationException>(() => LearningDatasetSplitter.Split(dataset));
    }

    [Fact]
    public void MlNet_TrainsTwoCandidatesRegistersShadowPredictsAndRollsBack()
    {
        var root = Path.Combine(Path.GetTempPath(), "NPluginML_" + Guid.NewGuid().ToString("N"));
        try
        {
            var snapshots = Snapshots(60);
            var dataset = LearningDatasetBuilder.Build(snapshots);
            var registry = new LocalModelRegistry(Path.Combine(root, "models"));
            var service = new MlNetTrainingService(registry);

            var trained = service.Train(dataset, "P1", "test-coordinator");
            var severity = service.TrainSeverity(dataset, "P1", "test-coordinator");

            Assert.Contains(trained.Manifest.Algorithm, new[] { "SdcaMaximumEntropy", "LightGBM" });
            Assert.Equal("Severity", severity.Manifest.Target);
            Assert.NotNull(trained.Manifest.Calibration);
            Assert.True(trained.Manifest.Calibration.SampleCount > 0);
            Assert.True(trained.Manifest.Calibration.SlotNames.Count > 0);
            Assert.Equal("Shadow", trained.Manifest.Mode);
            Assert.False(trained.Manifest.Approved);
            Assert.False(trained.Manifest.ProductionAllowed);
            Assert.True(trained.Manifest.IsCalibrated);
            Assert.True(File.Exists(Path.Combine(trained.Directory, "model.zip")));
            Assert.True(File.Exists(Path.Combine(trained.Directory, "schema.json")));
            Assert.True(trained.Manifest.TestMetrics.Count > 0);
            Assert.True(trained.Manifest.RuleBaselineTestMetrics.Count > 0);
            var transfer = service.EvaluateTransfer("P1", trained.Manifest.ModelId, trained.Manifest.Version, dataset, "P2");
            Assert.True(transfer.Metrics.Count > 0);
            Assert.Equal("P2", transfer.TargetProjectId);
            Assert.Equal(dataset.DatasetHash, transfer.DatasetHash);
            registry.ActivateShadow("P1", trained.Manifest.ModelId, trained.Manifest.Version);
            registry.ActivateShadow("P1", severity.Manifest.ModelId, severity.Manifest.Version, "test-coordinator", "Severity");

            var classifier = new MlNetShadowClassifier(registry);
            var prediction = classifier.Predict("P1", dataset.Rows[0].Features);
            Assert.NotNull(prediction);
            Assert.Equal(trained.Manifest.ModelId, prediction.ModelId);
            Assert.True(prediction.IsCalibrated);
            Assert.NotNull(prediction.CalibratedConfidence);
            Assert.NotNull(prediction.PredictedSeverity);
            Assert.NotNull(trained.Manifest.ConfidenceThreshold);
            Assert.Contains("production rules unchanged", prediction.DecisionBasis);
            Assert.Equal(ClashClassification.ActionableReal, snapshots[0].Results[0].Assessment.Classification);
            var ood = classifier.Predict("P1", new FeatureSnapshot
            {
                Numeric = new Dictionary<string, double>(dataset.Rows[0].Features.Numeric),
                Categorical = new Dictionary<string, string> { ["category_pair"] = "unseen-category" },
            });
            Assert.True(ood.OutOfDistribution);
            Assert.True(ood.RequiresReview);

            registry.RollbackShadow("P1");
            Assert.Null(new MlNetShadowClassifier(registry).Predict("P1", dataset.Rows[0].Features));
            Assert.True(File.Exists(Path.Combine(root, "models", "P1", "shadow-history.jsonl")));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private static List<ClashAnalysisSnapshot> Snapshots(int count)
    {
        var result = new List<ClashAnalysisSnapshot>();
        for (var i = 0; i < count; i++)
        {
            var classification = i % 2 == 0 ? ClashClassification.ActionableReal : ClashClassification.IntentionalAllowed;
            var elementA = new ClashElementAnalysis { Identity = new ClashElementIdentity { ModelId = "M1", UniqueId = "a" + i }, Category = i % 2 == 0 ? "Воздуховоды" : "Фасонные детали", System = "S" };
            var elementB = new ClashElementAnalysis { Identity = new ClashElementIdentity { ModelId = "M2", UniqueId = "b" + i }, Category = "Балки", System = "КР" };
            result.Add(new ClashAnalysisSnapshot
            {
                Manifest = new ClashAnalysisRunManifest { ProjectId = i % 3 == 0 ? "P2" : "P1", AnalysisRunId = "A" + i },
                Results = new List<AnalyticalResult>
                {
                    new AnalyticalResult
                    {
                        ResultId = "C" + i,
                        Record = new ClashRecord
                        {
                            Source = new ClashResultRecord { ResultId = "C" + i, TestId = "T", Kind = ClashKind.Hard },
                            ElementA = elementA,
                            ElementB = elementB,
                            PointMillimeters = new ClashPointMillimeters { X = i * 1000 },
                        },
                        Assessment = new ClashAssessment
                        {
                            Classification = ClashClassification.ActionableReal,
                            Features = new FeatureSnapshot
                            {
                                Numeric = new Dictionary<string, double> { ["contact_depth"] = i % 2 == 0 ? 10 : -10 },
                                Categorical = new Dictionary<string, string> { ["category_pair"] = elementA.Category + "|" + elementB.Category },
                            },
                        },
                        Review = new CoordinatorReview
                        {
                            State = ReviewState.Confirmed,
                            Classification = classification,
                            Severity = (ClashSeverity)(i % 3),
                            Author = "coordinator",
                            AtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddHours(i),
                        },
                    },
                },
            });
        }
        return result;
    }
}
