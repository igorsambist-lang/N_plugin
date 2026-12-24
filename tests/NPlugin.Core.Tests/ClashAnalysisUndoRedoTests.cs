using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NPlugin.Core;
using NPlugin.Core.ClashAnalysis;
using NPlugin.Core.Coordination;
using Xunit;

namespace NPlugin.Core.Tests;

public class ClashAnalysisUndoRedoTests
{
    [Fact]
    public void UndoRedo_RestoresReviewWithNewActionIdsAndCheckpointAudit()
    {
        var root = Path.Combine(Path.GetTempPath(), "NPluginUndo_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ClashAnalysisStore(root);
            var snapshot = Snapshot();
            snapshot.Results[0].Assessment.Classification = ClashClassification.ActionableReal;
            store.Create(snapshot, PriorityPolicyResolver.DefaultProfile(), "{}", "");
            var original = Action("ConfirmClassification");
            original.Classification = ClashClassification.ActionableReal;
            var confirmed = new ClashReviewService(store).Apply("P1", "R1", "A1", original);

            var undone = store.Undo("P1", "R1", "A1", Revisions(confirmed), "coordinator");

            var pending = undone.Results[0];
            Assert.Equal(ReviewState.Pending, pending.Review.State);
            Assert.Equal(ResolutionState.Open, pending.Review.Resolution);
            Assert.Equal(2, pending.Revision);
            Assert.Equal(NativeClashStatus.New, pending.NativeStatusAfter);
            var undoEvent = store.Events("P1", "R1", "A1").Last();
            Assert.Equal("Undo", undoEvent.Kind);
            Assert.Equal(original.ActionId, undoEvent.PayloadJson.Contains(original.ActionId) ? original.ActionId : "");
            Assert.NotEmpty(undoEvent.Before);

            var redone = store.Redo("P1", "R1", "A1", Revisions(undone), "coordinator");
            var result = redone.Results[0];
            Assert.Equal(ReviewState.Confirmed, result.Review.State);
            Assert.Equal(3, result.Revision);
            var redoEvent = store.Events("P1", "R1", "A1").Last();
            var action = Json.Deserialize<ReviewAction>(redoEvent.PayloadJson);
            Assert.Equal(original.ActionId, action.RedoOfActionId);
            Assert.NotEqual(original.ActionId, action.ActionId);

            var undoneAgain = store.Undo("P1", "R1", "A1", Revisions(redone), "coordinator");
            Assert.Equal(ReviewState.Pending, undoneAgain.Results[0].Review.State);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void UndoRedo_OpeningCandidate_RemovesAndRestoresCandidate()
    {
        var root = Path.Combine(Path.GetTempPath(), "NPluginUndo_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ClashAnalysisStore(root);
            var snapshot = Snapshot();
            store.Create(snapshot, PriorityPolicyResolver.DefaultProfile(), "{}", "");
            var requested = new ClashReviewService(store).Apply("P1", "R1", "A1", Action("RequestOpening"));
            Assert.Single(requested.Results[0].Candidates);

            var undone = store.Undo("P1", "R1", "A1", Revisions(requested), "coordinator");
            Assert.Empty(undone.Results[0].Candidates);
            var redone = store.Redo("P1", "R1", "A1", Revisions(undone), "coordinator");
            Assert.Single(redone.Results[0].Candidates);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void UndoRedo_RejectsStaleRevisionAndRedoAfterAnotherAction()
    {
        var root = Path.Combine(Path.GetTempPath(), "NPluginUndo_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ClashAnalysisStore(root);
            var snapshot = Snapshot();
            store.Create(snapshot, PriorityPolicyResolver.DefaultProfile(), "{}", "");
            var confirmed = new ClashReviewService(store).Apply("P1", "R1", "A1", Action("ConfirmReal"));
            var stale = Revisions(confirmed);
            stale["C1"] = 0;
            Assert.Throws<InvalidDataException>(() => store.Undo("P1", "R1", "A1", stale, "coordinator"));
            Assert.Throws<InvalidOperationException>(() => store.Redo("P1", "R1", "A1", Revisions(confirmed), "coordinator"));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private static ReviewAction Action(string kind) => new ReviewAction
    {
        Kind = kind,
        Classification = kind == "RequestOpening" ? ClashClassification.PlannedOpening : ClashClassification.ActionableReal,
        ResultIds = new List<string> { "C1" },
        ExpectedRevisions = new Dictionary<string, int> { ["C1"] = 0 },
        Author = "coordinator",
        Scope = "Result",
        Comment = "synthetic action",
        ReasonCode = "SYNTHETIC",
        EvidenceReference = "evidence.json",
    };

    private static Dictionary<string, int> Revisions(ClashAnalysisSnapshot snapshot) => snapshot.Results.ToDictionary(item => item.ResultId, item => item.Revision);

    private static ClashAnalysisSnapshot Snapshot() => new ClashAnalysisSnapshot
    {
        Manifest = new ClashAnalysisRunManifest
        {
            ProjectId = "P1",
            SourceRunId = "R1",
            AnalysisRunId = "A1",
            ResultCount = 1,
            PublicationAllowed = true,
        },
        Results = new List<AnalyticalResult>
        {
            new AnalyticalResult
            {
                ResultId = "C1",
                Record = new ClashRecord
                {
                    Source = new ClashResultRecord { ResultId = "C1", ProjectId = "P1", RunId = "R1", Kind = ClashKind.Hard, Status = NativeClashStatus.New },
                    ElementA = new ClashElementAnalysis(),
                    ElementB = new ClashElementAnalysis { Identity = new ClashElementIdentity { ModelId = "M2", UniqueId = "host-1" } },
                    Opening = new OpeningEvidence { IsExpected = true, HostStableKey = "revit:M2::host-1", Reference = "opening-evidence.json", ResponsibleDiscipline = "КР" },
                },
                NativeStatusAfter = NativeClashStatus.New,
            },
        },
    };
}
