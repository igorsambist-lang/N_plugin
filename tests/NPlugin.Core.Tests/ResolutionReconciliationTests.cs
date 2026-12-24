using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NPlugin.Core;
using NPlugin.Core.ClashAnalysis;
using NPlugin.Core.Coordination;
using Xunit;

namespace NPlugin.Core.Tests;

public class ResolutionReconciliationTests
{
    [Fact]
    public void PlannedActionPlusMatchedNativeResolved_BecomesVerifiedResolvedAndLeavesActiveQueue()
    {
        var previous = Previous("OLD");
        var current = Current("NEW", NativeClashStatus.Resolved);
        var root = Path.Combine(Path.GetTempPath(), "NPluginResolved_" + Guid.NewGuid().ToString("N"));
        try
        {
            var records = new ResolutionReconciliationService().Reconcile(current, previous);
            var record = Assert.Single(records);
            Assert.Equal("VerifiedResolved", record.State);
            Assert.True(record.NativeResolvedConfirmed);
            Assert.Equal("candidate-1", record.PreviousCandidateId);
            var result = current.Results[0];
            Assert.Equal(ReviewState.Confirmed, result.Review.State);
            Assert.Equal(ResolutionState.VerifiedResolved, result.Review.Resolution);
            Assert.Equal("NATIVE_RESOLVED_MATCHED", result.Review.ReasonCode);
            Assert.False(ClashAnalysisReportWriter.IsActive(result));
            Assert.False(ClashAnalysisReportWriter.IsAuthorizedException(result));
            Assert.True(ClashAnalysisReportWriter.IsVerifiedResolved(result));

            var store = new ClashAnalysisStore(root);
            store.SaveResolutionReconciliation(current.Manifest, records);
            Assert.True(File.Exists(Path.Combine(store.RunDirectory("P1", "R2", "A2"), "resolution-reconciliation.json")));
            Assert.Single(store.Events("P1", "R2", "A2").Where(item => item.Kind == "ResolutionReconciliation"));
            var report = Path.Combine(store.RunDirectory("P1", "R2", "A2"), "report");
            ClashAnalysisReportWriter.Write(current, report);
            Assert.Empty(Json.Deserialize<ClashAnalysisSnapshot>(File.ReadAllText(Path.Combine(report, "active.json"))).Results);
            Assert.Empty(Json.Deserialize<List<AnalyticalResult>>(File.ReadAllText(Path.Combine(report, "authorized-exceptions.json"))));
            Assert.Single(Json.Deserialize<List<AnalyticalResult>>(File.ReadAllText(Path.Combine(report, "resolved-results.json"))));
            Assert.Equal(1, Json.Deserialize<ClashPilotReport>(File.ReadAllText(Path.Combine(report, "pilot.json"))).VerifiedResolvedResults);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void CurrentActive_DoesNotBecomeVerifiedResolved()
    {
        var current = Current("NEW", NativeClashStatus.Active);
        var record = Assert.Single(new ResolutionReconciliationService().Reconcile(current, Previous("OLD")));
        Assert.Equal("NotResolved", record.State);
        Assert.False(record.NativeResolvedConfirmed);
        Assert.Equal(ResolutionState.Open, current.Results[0].Review.Resolution);
        Assert.True(ClashAnalysisReportWriter.IsActive(current.Results[0]));
    }

    [Fact]
    public void ResolvedWithChangedTolerance_RequiresReviewInsteadOfVerified()
    {
        var current = Current("NEW", NativeClashStatus.Resolved);
        current.Results[0].Record.ToleranceMillimeters = 50;
        var record = Assert.Single(new ResolutionReconciliationService().Reconcile(current, Previous("OLD")));
        Assert.Equal("ResolvedChangedNeedsReview", record.State);
        Assert.True(record.TestOrToleranceChanged);
        Assert.Equal(ResolutionState.RecheckRequired, current.Results[0].Review.Resolution);
        Assert.True(ClashAnalysisReportWriter.IsActive(current.Results[0]));
    }

    [Fact]
    public void AmbiguousResolved_DoesNotChangeCurrentReview()
    {
        var current = Current("NEW", NativeClashStatus.Resolved);
        current.Results.Add(Current("NEW2", NativeClashStatus.Resolved).Results[0]);
        var record = Assert.Single(new ResolutionReconciliationService().Reconcile(current, Previous("OLD")));
        Assert.Equal("Ambiguous", record.State);
        Assert.All(current.Results, item => Assert.Equal(ResolutionState.Open, item.Review.Resolution));
    }

    [Fact]
    public void ExistingCoordinatorReview_IsPreservedEvenWhenNativeResolved()
    {
        var current = Current("NEW", NativeClashStatus.Resolved);
        current.Results[0].Review.State = ReviewState.Confirmed;
        var record = Assert.Single(new ResolutionReconciliationService().Reconcile(current, Previous("OLD")));
        Assert.Equal("MatchedExistingReviewPreserved", record.State);
        Assert.Equal(ResolutionState.Open, current.Results[0].Review.Resolution);
    }

    private static ClashAnalysisSnapshot Previous(string id)
    {
        var snapshot = Snapshot("A1", "R1", id, NativeClashStatus.Reviewed);
        var result = snapshot.Results[0];
        result.Review.State = ReviewState.Confirmed;
        result.Review.Classification = ClashClassification.ActionableReal;
        result.Review.Severity = ClashSeverity.High;
        result.Review.Resolution = ResolutionState.ActionPlanned;
        result.Review.SelectedCandidateId = "candidate-1";
        result.Review.Comment = "Approved virtual candidate";
        result.Review.EvidenceReference = "candidate.json";
        result.Review.Author = "coordinator";
        result.Review.AtUtc = DateTime.UtcNow;
        return snapshot;
    }

    private static ClashAnalysisSnapshot Current(string id, NativeClashStatus status) => Snapshot("A2", "R2", id, status);

    private static ClashAnalysisSnapshot Snapshot(string analysisId, string runId, string resultId, NativeClashStatus status)
    {
        var result = new AnalyticalResult
        {
            ResultId = resultId,
            Record = new ClashRecord
            {
                Source = new ClashResultRecord
                {
                    ResultId = resultId,
                    ProjectId = "P1",
                    RunId = runId,
                    TestId = "T1",
                    NativeGuid = "native-1",
                    Kind = ClashKind.Hard,
                    Status = status,
                    ElementA = new ClashElementIdentity { ModelId = "M1", UniqueId = "A" },
                    ElementB = new ClashElementIdentity { ModelId = "M2", UniqueId = "B" },
                    Point = new ClashPointMeters(),
                },
                ToleranceMillimeters = 20,
            },
            Assessment = new ClashAssessment { Classification = ClashClassification.ActionableReal },
            NativeStatusBefore = status,
            NativeStatusAfter = status,
        };
        return new ClashAnalysisSnapshot
        {
            Manifest = new ClashAnalysisRunManifest { ProjectId = "P1", SourceRunId = runId, AnalysisRunId = analysisId, ResultCount = 1 },
            Results = { result },
        };
    }
}
