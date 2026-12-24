using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NPlugin.Core.ClashAnalysis;
using NPlugin.Core.Coordination;
using Xunit;

namespace NPlugin.Core.Tests;

public class ClashAnalysisBulkSelectionTests
{
    [Fact]
    public void FixedReviewList_ExcludesStaleAndConflictWithoutChangingThem()
    {
        var root = Path.Combine(Path.GetTempPath(), "NPluginBulk_" + Guid.NewGuid().ToString("N"));
        try
        {
            var stale = Result("C2");
            stale.IsStale = true;
            stale.Review.State = ReviewState.Stale;
            var conflict = Result("C3");
            conflict.Review.State = ReviewState.Conflict;
            var snapshot = Snapshot(Result("C1"), stale, conflict, Result("C4"));
            var store = new ClashAnalysisStore(root);
            store.Create(snapshot, PriorityPolicyResolver.DefaultProfile(), "{}", "");
            var selected = ClashBulkSelection.Editable(snapshot.Results);
            Assert.Equal(new[] { "C1", "C4" }, selected.Select(item => item.ResultId).ToArray());
            var action = new ReviewAction
            {
                Kind = "ConfirmClassification",
                Classification = ClashClassification.ActionableReal,
                Severity = ClashSeverity.High,
                ResultIds = selected.Select(item => item.ResultId).ToList(),
                ExpectedRevisions = selected.ToDictionary(item => item.ResultId, item => item.Revision),
                Author = "coordinator",
                Scope = "Result",
            };

            var updated = new ClashReviewService(store).Apply("P1", "R1", "A1", action);

            Assert.Equal(1, updated.Results.Single(item => item.ResultId == "C1").Revision);
            Assert.Equal(1, updated.Results.Single(item => item.ResultId == "C4").Revision);
            Assert.Equal(0, updated.Results.Single(item => item.ResultId == "C2").Revision);
            Assert.Equal(0, updated.Results.Single(item => item.ResultId == "C3").Revision);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void PendingPublication_ContainsOnlyCompleteConfirmedExceptions()
    {
        var valid = Exception("C1");
        var synchronized = Exception("C2");
        synchronized.Review.SynchronizationState = "Synchronized";
        synchronized.NativeStatusAfter = NativeClashStatus.Approved;
        var missingEvidence = Exception("C3");
        missingEvidence.Review.EvidenceReference = "";
        var stale = Exception("C4");
        stale.IsStale = true;
        var wrongClass = Exception("C5");
        wrongClass.Review.Classification = ClashClassification.ActionableReal;
        var open = Exception("C6");
        open.Review.Resolution = ResolutionState.Open;

        var selected = ClashBulkSelection.PendingPublication(new[] { valid, synchronized, missingEvidence, stale, wrongClass, open });

        Assert.Equal("C1", Assert.Single(selected).ResultId);
        var preview = ClashPublicationPlanner.CreatePreview(Snapshot(valid), selected.Select(item => item.ResultId), "working.nwf", "hash");
        Assert.Equal("C1", Assert.Single(preview.Items).ResultId);
    }

    private static AnalyticalResult Exception(string id)
    {
        var result = Result(id);
        result.Record.Source.NativeGuid = Guid.NewGuid().ToString();
        result.Assessment.Classification = ClashClassification.SuspectedFalsePositive;
        result.Review.State = ReviewState.Confirmed;
        result.Review.Classification = ClashClassification.SuspectedFalsePositive;
        result.Review.Resolution = ResolutionState.AuthorizedException;
        result.Review.SynchronizationState = "PendingSync";
        result.Review.ReasonCode = "CONFIRMED_ARTIFACT";
        result.Review.Comment = "Verified synthetic evidence";
        result.Review.EvidenceReference = "evidence.json";
        result.Review.Author = "coordinator";
        result.Review.AtUtc = DateTime.UtcNow;
        return result;
    }

    private static AnalyticalResult Result(string id) => new AnalyticalResult
    {
        ResultId = id,
        Record = new ClashRecord
        {
            Source = new ClashResultRecord { ResultId = id, ProjectId = "P1", RunId = "R1" },
            ElementA = new ClashElementAnalysis(),
            ElementB = new ClashElementAnalysis(),
        },
    };

    private static ClashAnalysisSnapshot Snapshot(params AnalyticalResult[] results) => new ClashAnalysisSnapshot
    {
        Manifest = new ClashAnalysisRunManifest
        {
            ProjectId = "P1",
            SourceRunId = "R1",
            AnalysisRunId = "A1",
            ResultCount = results.Length,
            PublicationAllowed = true,
            SourceSnapshotSha256 = "source-hash",
        },
        Results = results.ToList(),
    };
}
