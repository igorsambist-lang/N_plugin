using System;
using System.IO;
using System.Linq;
using NPlugin.Core.ClashAnalysis;
using NPlugin.Core.Coordination;
using Xunit;

namespace NPlugin.Core.Tests;

public class ExceptionReconciliationTests
{
    [Fact]
    public void MatchedApprovedException_RequiresReviewWithoutInheritingApproval()
    {
        var previous = Previous("OLD", "native-1");
        var current = Current("NEW", "native-1");
        current.Results[0].NativeStatusAfter = NativeClashStatus.Approved;
        var root = Path.Combine(Path.GetTempPath(), "NPluginReconcile_" + Guid.NewGuid().ToString("N"));
        try
        {
            var records = new ExceptionReconciliationService().Reconcile(current, previous);

            var record = Assert.Single(records);
            Assert.Equal("MatchedReviewRequired", record.State);
            Assert.Equal("NativeGuid", record.MatchMethod);
            Assert.Equal("NEW", record.CurrentResultId);
            Assert.False(record.AutomaticApprovalInherited);
            Assert.Equal("CONFIRMED_ARTIFACT", record.PreviousReasonCode);
            Assert.Equal(ReviewState.Pending, current.Results[0].Review.State);
            Assert.Equal(ResolutionState.RecheckRequired, current.Results[0].Review.Resolution);
            Assert.Equal(ClashClassification.ActionableReal, current.Results[0].EffectiveClassification);
            Assert.Equal(NativeClashStatus.Approved, current.Results[0].NativeStatusAfter);
            Assert.True(ClashAnalysisReportWriter.IsActive(current.Results[0]));
            var store = new ClashAnalysisStore(root);
            store.SaveReconciliation(current.Manifest, records);
            Assert.True(File.Exists(Path.Combine(store.RunDirectory("P1", "R2", "A2"), "reconciliation.json")));
            Assert.Single(store.Events("P1", "R2", "A2").Where(item => item.Kind == "Reconciliation"));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void SwappedSides_MatchByCanonicalPairAndPoint()
    {
        var previous = Previous("OLD", "");
        var old = previous.Results[0].Record;
        old.Source.NativeGuid = "";
        var current = Current("NEW", "");
        var source = current.Results[0].Record.Source;
        source.NativeGuid = "";
        var a = source.ElementA;
        source.ElementA = source.ElementB;
        source.ElementB = a;
        source.Point = new ClashPointMeters { X = 0.0005 };

        var record = Assert.Single(new ExceptionReconciliationService().Reconcile(current, previous));

        Assert.Equal("CanonicalPairAndPoint", record.MatchMethod);
        Assert.Equal("NEW", record.CurrentResultId);
    }

    [Fact]
    public void AmbiguousOrMissingMatch_IsAuditedWithoutTouchingCurrentReview()
    {
        var previous = Previous("OLD", "native-1");
        var current = Current("NEW", "native-1");
        var second = Current("NEW2", "native-1").Results[0];
        current.Results.Add(second);
        current.Manifest.ResultCount = 2;

        var ambiguous = Assert.Single(new ExceptionReconciliationService().Reconcile(current, previous));
        Assert.Equal("Ambiguous", ambiguous.State);
        Assert.Equal(ResolutionState.Open, current.Results[0].Review.Resolution);

        current.Results.Remove(second);
        current.Results[0].Record.Source.TestId = "OTHER";
        var missing = Assert.Single(new ExceptionReconciliationService().Reconcile(current, previous));
        Assert.Equal("NotFound", missing.State);
        Assert.Equal(ResolutionState.Open, current.Results[0].Review.Resolution);
    }

    [Fact]
    public void ChangedTolerance_IsExplicitlyMarkedAndExistingReviewPreserved()
    {
        var previous = Previous("OLD", "native-1");
        var current = Current("NEW", "native-1");
        current.Results[0].Record.ToleranceMillimeters = 50;
        current.Results[0].Review.State = ReviewState.Confirmed;

        var record = Assert.Single(new ExceptionReconciliationService().Reconcile(current, previous));

        Assert.True(record.TestOrToleranceChanged);
        Assert.Equal("MatchedExistingReviewPreserved", record.State);
        Assert.Equal(ResolutionState.Open, current.Results[0].Review.Resolution);
    }

    private static ClashAnalysisSnapshot Previous(string id, string nativeGuid)
    {
        var snapshot = Snapshot("A1", "R1", id, nativeGuid);
        var result = snapshot.Results[0];
        result.Assessment.Classification = ClashClassification.SuspectedFalsePositive;
        result.Review.State = ReviewState.Confirmed;
        result.Review.Classification = ClashClassification.SuspectedFalsePositive;
        result.Review.Resolution = ResolutionState.AuthorizedException;
        result.Review.SynchronizationState = "Synchronized";
        result.Review.ReasonCode = "CONFIRMED_ARTIFACT";
        result.Review.EvidenceReference = "evidence.json";
        result.Review.Author = "coordinator";
        result.Review.AtUtc = DateTime.UtcNow;
        result.NativeStatusAfter = NativeClashStatus.Approved;
        return snapshot;
    }

    private static ClashAnalysisSnapshot Current(string id, string nativeGuid) => Snapshot("A2", "R2", id, nativeGuid);

    private static ClashAnalysisSnapshot Snapshot(string analysisId, string runId, string resultId, string nativeGuid)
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
                    NativeGuid = nativeGuid,
                    Kind = ClashKind.Hard,
                    ElementA = new ClashElementIdentity { ModelId = "M1", UniqueId = "A" },
                    ElementB = new ClashElementIdentity { ModelId = "M2", UniqueId = "B" },
                    Point = new ClashPointMeters(),
                },
                ToleranceMillimeters = 20,
            },
            Assessment = new ClashAssessment { Classification = ClashClassification.ActionableReal },
        };
        return new ClashAnalysisSnapshot
        {
            Manifest = new ClashAnalysisRunManifest
            {
                ProjectId = "P1",
                SourceRunId = runId,
                AnalysisRunId = analysisId,
                PriorityPolicyId = "policy",
                PriorityPolicyVersion = 1,
                ResultCount = 1,
            },
            Results = { result },
        };
    }
}
