using System;
using System.Collections.Generic;
using System.Linq;
using NPlugin.Core;
using NPlugin.Core.ClashAnalysis;

namespace NPlugin.ClashAnalysis.ML;

public static class LearningDatasetBuilder
{
    public static LearningDataset Build(IEnumerable<ClashAnalysisSnapshot> snapshots)
    {
        var rows = new List<LearningDatasetRow>();
        var queue = new List<ActiveLearningItem>();
        foreach (var snapshot in snapshots ?? Enumerable.Empty<ClashAnalysisSnapshot>())
            foreach (var result in snapshot.Results)
            {
                var review = result.Review;
                if (!result.IsStale && (review?.Classification == null || review.AtUtc == null || string.IsNullOrWhiteSpace(review.Author)) &&
                    (result.Assessment.Classification == ClashClassification.NeedsReview || review?.State == ReviewState.Pending || review?.State == ReviewState.Conflict))
                    queue.Add(new ActiveLearningItem
                    {
                        ProjectId = snapshot.Manifest.ProjectId,
                        AnalysisRunId = snapshot.Manifest.AnalysisRunId,
                        ResultId = result.ResultId,
                        Reason = result.Assessment.Classification == ClashClassification.NeedsReview ? "NeedsReview or ambiguous case" : "Missing explicit coordinator label",
                        Features = result.Assessment.Features,
                    });
                if (result.IsStale || review?.Classification == null || review.AtUtc == null || string.IsNullOrWhiteSpace(review.Author) ||
                    review.State != ReviewState.Confirmed && review.State != ReviewState.Edited) continue;
                var point = result.Record.PointMillimeters;
                var pointKey = point == null ? "missing" : $"{point.X:0.###}|{point.Y:0.###}|{point.Z:0.###}";
                rows.Add(new LearningDatasetRow
                {
                    ProjectId = snapshot.Manifest.ProjectId,
                    ProblemKey = result.Record.CanonicalPairKey() + "|" + pointKey,
                    AnalysisRunId = snapshot.Manifest.AnalysisRunId,
                    ResultId = result.ResultId,
                    LabelledAtUtc = review.AtUtc.Value,
                    Features = Json.Deserialize<FeatureSnapshot>(Json.Serialize(result.Assessment.Features)),
                    Classification = review.Classification.Value,
                    RuleClassification = result.Assessment.Classification,
                    RuleSeverity = result.Assessment.Severity,
                    Severity = review.Severity ?? result.Assessment.Severity,
                    CandidateOutcome = review.Resolution.ToString(),
                });
            }
        rows = rows.GroupBy(row => row.ProjectId + "|" + row.ProblemKey, StringComparer.Ordinal)
            .Select(group => group.OrderByDescending(row => row.LabelledAtUtc).ThenByDescending(row => row.AnalysisRunId, StringComparer.Ordinal).First())
            .OrderBy(row => row.LabelledAtUtc).ThenBy(row => row.ProjectId, StringComparer.Ordinal).ThenBy(row => row.ProblemKey, StringComparer.Ordinal).ToList();
        var dataset = new LearningDataset
        {
            Rows = rows,
            FeatureSchemaVersion = rows.FirstOrDefault()?.Features.SchemaVersion ?? "1.0",
            ActiveLearningQueue = queue.GroupBy(item => item.ProjectId + "|" + item.AnalysisRunId + "|" + item.ResultId, StringComparer.Ordinal)
                .Select(group => group.First()).ToList(),
        };
        dataset.DatasetHash = ClashAnalysisHash.Text(Json.SerializeCompact(rows));
        return dataset;
    }
}

public static class LearningDatasetSplitter
{
    public static LearningDatasetSplit Split(LearningDataset dataset)
    {
        if (dataset == null) throw new ArgumentNullException(nameof(dataset));
        var groups = dataset.Rows.GroupBy(row => row.ProjectId + "|" + row.ProblemKey, StringComparer.Ordinal)
            .Select(group => new
            {
                Key = group.Key,
                At = group.Max(row => row.LabelledAtUtc),
                ProjectId = group.First().ProjectId,
                Rows = group.ToList(),
            }).OrderBy(group => group.At).ThenBy(group => group.Key, StringComparer.Ordinal).ToList();
        if (groups.Count < 3) throw new InvalidOperationException("Для независимых train/validation/test нужны минимум три устойчивые проблемы; добавьте разметку.");
        var testCount = Math.Max(1, (int)Math.Floor(groups.Count * 0.15));
        var validationCount = Math.Max(1, (int)Math.Floor(groups.Count * 0.15));
        var trainCount = groups.Count - testCount - validationCount;
        var split = new LearningDatasetSplit
        {
            Train = groups.Take(trainCount).SelectMany(group => group.Rows).ToList(),
            Validation = groups.Skip(trainCount).Take(validationCount).SelectMany(group => group.Rows).ToList(),
            Test = groups.Skip(trainCount + validationCount).Take(testCount).SelectMany(group => group.Rows).ToList(),
        };
        Validate(split);
        return split;
    }

    public static void Validate(LearningDatasetSplit split)
    {
        var train = Keys(split.Train);
        var validation = Keys(split.Validation);
        var test = Keys(split.Test);
        if (train.Count == 0 || validation.Count == 0 || test.Count == 0) throw new InvalidOperationException("Один из наборов пуст.");
        if (train.Overlaps(validation) || train.Overlaps(test) || validation.Overlaps(test))
            throw new InvalidOperationException("Утечка датасета: ProblemKey пересекается между train/validation/test.");
    }

    private static HashSet<string> Keys(IEnumerable<LearningDatasetRow> rows) => new HashSet<string>(rows.Select(row => row.ProjectId + "|" + row.ProblemKey), StringComparer.Ordinal);
}
