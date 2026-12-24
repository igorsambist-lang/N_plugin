using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NPlugin.Core;
using NPlugin.Core.ClashAnalysis;
using NPlugin.Core.Coordination;
using Xunit;

namespace NPlugin.Core.Tests;

public class ClashAnalysisWorkflowTests
{
    [Fact]
    public void CompleteRun_AnalysisReviewPublicationAndReports_AreSeparate()
    {
        using var fixture = new Fixture();
        var snapshot = fixture.Analyze();

        Assert.Equal(ClashAnalysisState.ReadyForReview, snapshot.Manifest.State);
        Assert.True(snapshot.Manifest.PublicationAllowed);
        Assert.Equal("Rules; ML not trained", snapshot.Manifest.DecisionBasis);
        Assert.Single(snapshot.Results);
        Assert.True(File.Exists(Path.Combine(fixture.AnalysisDirectory(snapshot), "policy.snapshot.json")));
        Assert.True(File.Exists(Path.Combine(fixture.AnalysisDirectory(snapshot), "learning-data-index.json")));
        Assert.Contains("JsonlReference", File.ReadAllText(Path.Combine(fixture.AnalysisDirectory(snapshot), "records.json")));
        Assert.True(File.Exists(Path.Combine(fixture.AnalysisDirectory(snapshot), "records.jsonl")));

        var result = snapshot.Results[0];
        var confirm = Action(snapshot, result, "ConfirmClassification");
        confirm.Classification = ClashClassification.SuspectedFalsePositive;
        confirm.Severity = ClashSeverity.Medium;
        confirm.Comment = "Требуется проверка представления связи";
        var reviewed = fixture.Reviews.Apply(snapshot.Manifest.ProjectId, snapshot.Manifest.SourceRunId, snapshot.Manifest.AnalysisRunId, confirm);
        Assert.Equal(1, reviewed.Results[0].Revision);
        Assert.Equal(NativeClashStatus.New, reviewed.Results[0].NativeStatusAfter);

        var repeated = fixture.Reviews.Apply(snapshot.Manifest.ProjectId, snapshot.Manifest.SourceRunId, snapshot.Manifest.AnalysisRunId, confirm);
        Assert.Equal(1, repeated.Results[0].Revision);

        var authorize = Action(reviewed, reviewed.Results[0], "AuthorizeException");
        authorize.Classification = ClashClassification.SuspectedFalsePositive;
        authorize.ReasonCode = "DUPLICATE_LINK_PRESENTATION";
        authorize.Comment = "Подтверждён артефакт представления, элементы RVT не удаляются.";
        authorize.EvidenceReference = "review/evidence-01.json";
        authorize.Scope = "Result";
        var authorized = fixture.Reviews.Apply(reviewed.Manifest.ProjectId, reviewed.Manifest.SourceRunId, reviewed.Manifest.AnalysisRunId, authorize);
        var preview = ClashPublicationPlanner.CreatePreview(authorized, new[] { authorized.Results[0].ResultId }, fixture.WorkingNwf, ClashAnalysisHash.File(fixture.WorkingNwf));

        var item = Assert.Single(preview.Items);
        Assert.Equal(NativeClashStatus.Approved, item.StatusAfter);
        Assert.Equal(NativeClashStatus.New, item.StatusBefore);
        Assert.Equal(authorized.Results[0].Revision, preview.ExpectedRevisions[item.ResultId]);
        Assert.Contains("DUPLICATE_LINK_PRESENTATION", item.Comment);
        Assert.True(ClashAnalysisReportWriter.IsActive(authorized.Results[0]));

        var sync = new StatusSynchronizationRecord
        {
            ResultId = item.ResultId,
            ResponseId = item.ResponseId,
            State = "Synchronized",
            StatusBefore = NativeClashStatus.New,
            StatusAfter = NativeClashStatus.Approved,
            NwfSha256Before = preview.WorkingNwfSha256,
            NwfSha256After = preview.WorkingNwfSha256,
        };
        var published = fixture.Store.RecordSynchronization(authorized.Manifest.ProjectId, authorized.Manifest.SourceRunId, authorized.Manifest.AnalysisRunId,
            new[] { sync }, preview.ExpectedRevisions, "publish-1", "coordinator");
        Assert.Equal(ClashAnalysisState.Published, published.Manifest.State);
        Assert.Equal(NativeClashStatus.Approved, published.Results[0].NativeStatusAfter);
        Assert.False(ClashAnalysisReportWriter.IsActive(published.Results[0]));

        var reportDirectory = Path.Combine(fixture.AnalysisDirectory(published), "report");
        ClashAnalysisReportWriter.Write(published, reportDirectory);
        var active = Json.Deserialize<ActiveExport>(File.ReadAllText(Path.Combine(reportDirectory, "active.json")));
        Assert.Empty(active.Results);
        Assert.Contains("JsonlSelection", File.ReadAllText(Path.Combine(reportDirectory, "active.json")));
        Assert.False(File.Exists(Path.Combine(reportDirectory, "active-results.jsonl")));
        Assert.Single(Json.Deserialize<List<AnalyticalResult>>(File.ReadAllText(Path.Combine(reportDirectory, "authorized-exceptions.json"))));
        Assert.Contains("DUPLICATE_LINK_PRESENTATION", File.ReadAllText(Path.Combine(fixture.AnalysisDirectory(published), "records.jsonl")));
        Assert.False(File.Exists(Path.Combine(reportDirectory, "master-results.jsonl")));
        var pilot = Json.Deserialize<ClashPilotReport>(File.ReadAllText(Path.Combine(reportDirectory, "pilot.json")));
        Assert.Equal(1, pilot.SourceResults);
        Assert.Equal(0, pilot.ActiveResults);
        Assert.Equal(1, pilot.AuthorizedExceptions);
        Assert.Equal(2, fixture.Store.Events(published.Manifest.ProjectId, published.Manifest.SourceRunId, published.Manifest.AnalysisRunId)
            .Count(item => item.Kind == "ConfirmClassification" || item.Kind == "AuthorizeException"));

        var reset = Action(published, published.Results[0], "Reset");
        reset.Comment = "Условия изменились";
        var reopened = fixture.Reviews.Apply(published.Manifest.ProjectId, published.Manifest.SourceRunId, published.Manifest.AnalysisRunId, reset);
        Assert.Equal(ResolutionState.RecheckRequired, reopened.Results[0].Review.Resolution);
        Assert.Equal("PendingSync", reopened.Results[0].Review.SynchronizationState);
        Assert.Equal(NativeClashStatus.Approved, reopened.Results[0].NativeStatusAfter);
        Assert.True(ClashAnalysisReportWriter.IsActive(reopened.Results[0]));
    }

    [Fact]
    public void RepeatAnalysis_HasNewAnalysisRunIdWithoutPollutingStageOneHistory()
    {
        using var fixture = new Fixture();
        var first = fixture.Analyze();
        var second = fixture.Analyze();

        Assert.NotEqual(first.Manifest.AnalysisRunId, second.Manifest.AnalysisRunId);
        Assert.Equal(2, fixture.Store.List(fixture.Task.ProjectId, fixture.Source.RunId).Count);
        Assert.Single(new RunHistoryStore(fixture.Root).RebuildIndex(fixture.Task.ProjectId));
    }

    [Fact]
    public void OptimisticConcurrency_RejectsStaleRevisionAndReusedActionId()
    {
        using var fixture = new Fixture();
        var snapshot = fixture.Analyze();
        var first = Action(snapshot, snapshot.Results[0], "Defer");
        first.Comment = "Первый координатор";
        fixture.Reviews.Apply(snapshot.Manifest.ProjectId, snapshot.Manifest.SourceRunId, snapshot.Manifest.AnalysisRunId, first);

        var stale = Action(snapshot, snapshot.Results[0], "Defer");
        stale.Comment = "Второй координатор со старой ревизией";
        Assert.Throws<InvalidDataException>(() => fixture.Reviews.Apply(snapshot.Manifest.ProjectId, snapshot.Manifest.SourceRunId, snapshot.Manifest.AnalysisRunId, stale));

        var reused = Action(snapshot, snapshot.Results[0], "Defer");
        reused.ActionId = first.ActionId;
        reused.Comment = "Другое содержимое";
        Assert.Throws<InvalidDataException>(() => fixture.Reviews.Apply(snapshot.Manifest.ProjectId, snapshot.Manifest.SourceRunId, snapshot.Manifest.AnalysisRunId, reused));
    }

    [Fact]
    public void RejectedCandidate_DoesNotBecomeFalsePositiveLabel()
    {
        using var fixture = new Fixture();
        var snapshot = fixture.Analyze();
        var result = snapshot.Results[0];
        result.Candidates.Add(new SolutionCandidate { CandidateId = "C1", GeometryValidation = ProposalValidation.Approximate });
        fixture.Store.Save(snapshot);
        var reject = Action(snapshot, result, "RejectCandidate");
        reject.CandidateId = "C1";
        reject.ReasonCode = "NEW_COLLISION";
        reject.Comment = "Маршрут создаёт новый конфликт";

        var reviewed = fixture.Reviews.Apply(snapshot.Manifest.ProjectId, snapshot.Manifest.SourceRunId, snapshot.Manifest.AnalysisRunId, reject);

        Assert.Equal(ReviewState.Rejected, reviewed.Results[0].Review.State);
        Assert.NotEqual(ClashClassification.SuspectedFalsePositive, reviewed.Results[0].EffectiveClassification);
        Assert.Equal(ResolutionState.Open, reviewed.Results[0].Review.Resolution);
    }

    [Fact]
    public void PublicationPreview_SupportsFixedMultipleExceptionIds()
    {
        using var fixture = new Fixture();
        var snapshot = fixture.Analyze();
        var first = snapshot.Results[0];
        var second = Json.Deserialize<AnalyticalResult>(Json.Serialize(first));
        second.ResultId = "C2";
        second.Record.Source.ResultId = "C2";
        second.Record.Source.NativeGuid = Guid.NewGuid().ToString();
        second.Record.ElementA.Identity.UniqueId = "duct-2";
        second.Record.ElementB.Identity.UniqueId = "beam-2";
        second.Review = new CoordinatorReview();
        snapshot.Results.Add(second);
        snapshot.Manifest.ResultCount = 2;
        fixture.Store.Save(snapshot);
        foreach (var result in snapshot.Results)
        {
            var action = Action(snapshot, result, "AuthorizeException");
            action.Classification = ClashClassification.SuspectedFalsePositive;
            action.ReasonCode = "VERIFIED_ARTIFACT";
            action.Comment = "Проверено";
            action.EvidenceReference = "proof";
            snapshot = fixture.Reviews.Apply(snapshot.Manifest.ProjectId, snapshot.Manifest.SourceRunId, snapshot.Manifest.AnalysisRunId, action);
        }

        var preview = ClashPublicationPlanner.CreatePreview(snapshot, snapshot.Results.Select(item => item.ResultId), fixture.WorkingNwf, ClashAnalysisHash.File(fixture.WorkingNwf));

        Assert.Equal(2, preview.Items.Count);
        Assert.Equal(2, preview.ExpectedRevisions.Count);
        Assert.Equal(preview.Items.Select(item => item.ResultId).OrderBy(id => id), snapshot.Results.Select(item => item.ResultId).OrderBy(id => id));
    }

    [Fact]
    public void ManualSplitAndMerge_PreserveSourceGroupsAndInvalidatePlans()
    {
        using var fixture = new Fixture();
        var snapshot = fixture.Analyze();
        var first = snapshot.Results[0];
        var second = Json.Deserialize<AnalyticalResult>(Json.Serialize(first));
        second.ResultId = "C2";
        second.Record.Source.ResultId = "C2";
        second.Record.Source.NativeGuid = Guid.NewGuid().ToString();
        second.Record.ElementA.Identity.UniqueId = "duct-2";
        second.Record.ElementB.Identity.UniqueId = "beam-2";
        second.Review = new CoordinatorReview();
        second.Revision = 0;
        snapshot.Results.Add(second);
        snapshot.Manifest.ResultCount = 2;
        snapshot.Groups.Clear();
        first.AnalyticalGroupId = "G1";
        second.AnalyticalGroupId = "G1";
        snapshot.Groups.Add(new AnalyticalGroup { GroupId = "G1", ResultIds = new List<string> { first.ResultId, second.ResultId }, SourceGroupIds = new List<string> { "SOURCE" } });
        snapshot.GroupPlans.Add(new GroupCompatibilityPlan { PlanId = "old", GroupId = "G1", State = "Compatible", SourceSnapshotSha256 = snapshot.Manifest.SourceSnapshotSha256 });
        fixture.Store.Save(snapshot);
        var split = Action(snapshot, first, "SplitGroup");

        var separated = fixture.Reviews.Apply(snapshot.Manifest.ProjectId, snapshot.Manifest.SourceRunId, snapshot.Manifest.AnalysisRunId, split);

        Assert.Equal(2, separated.Groups.Count);
        Assert.Empty(separated.GroupPlans);
        var manual = separated.Groups.Single(group => group.GroupId.StartsWith("MANUAL-"));
        Assert.True(manual.IsManuallyEdited);
        Assert.Equal("SOURCE", manual.SourceGroupIds.Single());
        Assert.Equal(manual.GroupId, separated.Results.Single(item => item.ResultId == first.ResultId).AnalyticalGroupId);

        var merge = Action(separated, separated.Results.Single(item => item.ResultId == first.ResultId), "MergeGroups");
        merge.CandidateId = "G1";
        var merged = fixture.Reviews.Apply(separated.Manifest.ProjectId, separated.Manifest.SourceRunId, separated.Manifest.AnalysisRunId, merge);

        var group = Assert.Single(merged.Groups);
        Assert.Equal(2, group.ResultIds.Count);
        Assert.All(merged.Results, item => Assert.Equal("G1", item.AnalyticalGroupId));
        Assert.Equal(2, merged.Results.Single(item => item.ResultId == first.ResultId).Revision);
    }

    [Fact]
    public void CompatibleGroup_ApprovalPlansActionsWithoutResolvingNativeClash()
    {
        using var fixture = new Fixture();
        var snapshot = fixture.Analyze();
        var result = snapshot.Results[0];
        result.Candidates.Add(new SolutionCandidate { CandidateId = "C-group", GeometryValidation = ProposalValidation.Approximate, SourceRevisionHash = snapshot.Manifest.SourceSnapshotSha256 });
        snapshot.Groups.Add(new AnalyticalGroup { GroupId = "G1", ResultIds = new List<string> { result.ResultId } });
        snapshot.GroupPlans.Add(new GroupCompatibilityPlan
        {
            PlanId = "plan-1",
            GroupId = "G1",
            State = "Compatible",
            SourceSnapshotSha256 = snapshot.Manifest.SourceSnapshotSha256,
            Selections = new List<GroupCandidateSelection> { new GroupCandidateSelection { ResultId = result.ResultId, CandidateId = "C-group" } },
        });
        fixture.Store.Save(snapshot);
        var action = Action(snapshot, result, "ApproveGroup");
        action.CandidateId = "plan-1";

        var reviewed = fixture.Reviews.Apply(snapshot.Manifest.ProjectId, snapshot.Manifest.SourceRunId, snapshot.Manifest.AnalysisRunId, action);

        Assert.Equal(ResolutionState.ActionPlanned, reviewed.Results[0].Review.Resolution);
        Assert.Equal("C-group", reviewed.Results[0].Review.SelectedCandidateId);
        Assert.Equal(NativeClashStatus.New, reviewed.Results[0].NativeStatusAfter);
        Assert.False(reviewed.Results[0].Candidates[0].EligibleForExecutionHandoff);
    }

    [Fact]
    public void OpeningRequest_RemainsRequestedAndNeverApprovedAutomatically()
    {
        using var fixture = new Fixture();
        var snapshot = fixture.Analyze();
        var result = snapshot.Results[0];
        result.Assessment.Classification = ClashClassification.PlannedOpening;
        result.Record.Opening = new OpeningEvidence
        {
            IsExpected = true,
            Reference = "KR-17",
            HostStableKey = result.Record.ElementB.StableKey(),
            ResponsibleDiscipline = "КР",
            RequiredWidthMillimeters = 500,
            RequiredHeightMillimeters = 400,
        };
        fixture.Store.Save(snapshot);
        var action = Action(snapshot, result, "RequestOpening");
        action.Classification = ClashClassification.PlannedOpening;

        var reviewed = fixture.Reviews.Apply(snapshot.Manifest.ProjectId, snapshot.Manifest.SourceRunId, snapshot.Manifest.AnalysisRunId, action);
        var candidate = Assert.Single(reviewed.Results[0].Candidates);

        Assert.Equal(ClashDisposition.OpeningRequest, candidate.Kind);
        Assert.Equal("Requested", candidate.OpeningRequest.Status);
        Assert.Equal(ProposalValidation.NeedsData, candidate.GeometryValidation);
        Assert.False(candidate.EligibleForExecutionHandoff);
        Assert.Equal(NativeClashStatus.New, reviewed.Results[0].NativeStatusAfter);
        Assert.Equal("КР", candidate.OpeningRequest.ResponsibleDiscipline);
    }

    [Fact]
    public void VerifiedApprovedCandidate_CanBeHandedOffOnlyWithMatchingSourceHash()
    {
        using var fixture = new Fixture();
        var snapshot = fixture.Analyze();
        var result = snapshot.Results[0];
        result.Candidates.Add(new SolutionCandidate
        {
            CandidateId = "verified",
            Kind = ClashDisposition.Move,
            GeometryValidation = ProposalValidation.VerifiedWithinSnapshot,
            SourceRevisionHash = snapshot.Manifest.SourceSnapshotSha256,
            ConstraintChecks = new List<CandidateConstraintCheck>
            {
                new CandidateConstraintCheck { CheckId = "geometry", State = "Passed" },
            },
        });
        fixture.Store.Save(snapshot);
        var approve = Action(snapshot, result, "ApproveCandidate");
        approve.CandidateId = "verified";

        var reviewed = fixture.Reviews.Apply(snapshot.Manifest.ProjectId, snapshot.Manifest.SourceRunId, snapshot.Manifest.AnalysisRunId, approve);

        Assert.True(reviewed.Results[0].Candidates[0].EligibleForExecutionHandoff);
        Assert.Equal(ResolutionState.ActionPlanned, reviewed.Results[0].Review.Resolution);
        Assert.Equal(NativeClashStatus.New, reviewed.Results[0].NativeStatusAfter);
    }

    [Fact]
    public void IncompletePackage_RequiresExplicitModeAndNeverPublishes()
    {
        using var fixture = new Fixture();
        fixture.Source.IsComplete = false;
        var profile = PriorityPolicyResolver.DefaultProfile();
        Assert.Throws<InvalidDataException>(() => fixture.Analyze(profile));

        profile.AllowIncompleteAnalysis = true;
        profile.ProfileId = "explicit-incomplete";
        var snapshot = fixture.Analyze(profile);
        Assert.True(snapshot.Manifest.IsIncomplete);
        Assert.False(snapshot.Manifest.PublicationAllowed);
        var action = Action(snapshot, snapshot.Results[0], "AuthorizeException");
        action.Classification = ClashClassification.IntentionalAllowed;
        action.ReasonCode = "ALLOWED";
        action.Comment = "Основание";
        action.EvidenceReference = "proof";
        Assert.Throws<InvalidOperationException>(() => fixture.Reviews.Apply(snapshot.Manifest.ProjectId, snapshot.Manifest.SourceRunId, snapshot.Manifest.AnalysisRunId, action));
    }

    [Fact]
    public void CompleteRunWithMissingNwf_InExplicitModeIsStillIncompleteAndCannotPublish()
    {
        using var fixture = new Fixture();
        File.Delete(fixture.ArchivedNwf);
        var profile = PriorityPolicyResolver.DefaultProfile();
        profile.AllowIncompleteAnalysis = true;

        var snapshot = fixture.Analyze(profile);

        Assert.True(snapshot.Manifest.IsIncomplete);
        Assert.False(snapshot.Manifest.PublicationAllowed);
    }

    [Fact]
    public void ChangedNwc_IsBlockedInsteadOfSubstitutingLatestFile()
    {
        using var fixture = new Fixture();
        File.WriteAllText(fixture.NwcPath, "changed");

        var error = Assert.Throws<InvalidDataException>(() => fixture.Analyze());

        Assert.Contains("NWC", error.Message);
        Assert.Contains("подстановка", error.Message);
    }

    private static ReviewAction Action(ClashAnalysisSnapshot snapshot, AnalyticalResult result, string kind) => new ReviewAction
    {
        Kind = kind,
        ResultIds = new List<string> { result.ResultId },
        ExpectedRevisions = new Dictionary<string, int> { [result.ResultId] = result.Revision },
        Author = "coordinator",
        Scope = "Result",
    };

    private sealed class ActiveExport
    {
        public List<AnalyticalResult> Results { get; set; } = new List<AnalyticalResult>();
    }

    private sealed class Fixture : IDisposable
    {
        public Fixture()
        {
            Root = Path.Combine(Path.GetTempPath(), "NPluginClashAnalysis_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            NwcPath = Path.Combine(Root, "model.nwc");
            ArchivedNwf = Path.Combine(Root, "snapshot.nwf");
            WorkingNwf = Path.Combine(Root, "working.nwf");
            File.WriteAllText(NwcPath, "nwc-v1");
            File.WriteAllText(ArchivedNwf, "nwf-v1");
            File.WriteAllText(WorkingNwf, "nwf-v1");
            Task = new CoordinationTask
            {
                TaskId = "TASK1",
                ProjectId = "P1",
                ReportsRoot = Root,
                LastRunId = "R1",
                WorkingNwfPath = WorkingNwf,
                Tests = new List<PlannedClashTest>
                {
                    new PlannedClashTest { TestId = "T1", Kind = ClashKind.Hard, Tolerance = LinearTolerance.FromMillimeters(20) },
                },
                Models = new List<CoordinationModel>
                {
                    new CoordinationModel { ModelId = "M1", RepresentationId = "M1", Selected = true, NwcPath = NwcPath, NwcSha256 = HexHash(NwcPath), SectionCode = "ОВ" },
                    new CoordinationModel { ModelId = "M2", RepresentationId = "M2", Selected = true, NwcPath = NwcPath, NwcSha256 = HexHash(NwcPath), SectionCode = "КР" },
                },
            };
            var sourceResult = new ClashResultRecord
            {
                ProjectId = "P1",
                RunId = "R1",
                TestId = "T1",
                ResultId = "C1",
                NativeGuid = Guid.NewGuid().ToString(),
                Kind = ClashKind.Hard,
                Status = NativeClashStatus.New,
                ElementA = new ClashElementIdentity { ModelId = "M1", UniqueId = "duct-1", DisplayName = "Duct 1" },
                ElementB = new ClashElementIdentity { ModelId = "M2", UniqueId = "beam-1", DisplayName = "Beam 1" },
                Point = new ClashPointMeters { X = 1, Y = 2, Z = 3 },
                GroupingValuesA = new Dictionary<string, string> { ["builtin:Category"] = "Воздуховоды", ["builtin:System"] = "ОВ1", ["builtin:Level"] = "L1" },
                GroupingValuesB = new Dictionary<string, string> { ["builtin:Category"] = "Балки", ["builtin:System"] = "КР", ["builtin:Level"] = "L1" },
            };
            Source = new ClashRunSnapshot
            {
                ProjectId = "P1",
                TaskId = "TASK1",
                RunId = "R1",
                IsComplete = true,
                StartedAtUtc = DateTime.UtcNow.AddMinutes(-1),
                FinishedAtUtc = DateTime.UtcNow,
                Tests = new List<ClashTestRunRecord> { new ClashTestRunRecord { TestId = "T1", State = "Executed", CoverageConfirmed = true } },
                Results = new List<ClashResultRecord> { sourceResult },
                Artifacts = new List<RunArtifact>
                {
                    new RunArtifact { Kind = "NWF", Path = ArchivedNwf },
                    new RunArtifact { Kind = "WorkingNWF", Path = WorkingNwf },
                },
            };
            ConfigurationJson = Json.Serialize(Task);
            new RunHistoryStore(Root).Write(Source, ConfigurationJson, new Dictionary<string, string>());
            Store = new ClashAnalysisStore(Root);
            Reviews = new ClashReviewService(Store);
        }

        public string Root { get; }
        public string NwcPath { get; }
        public string ArchivedNwf { get; }
        public string WorkingNwf { get; }
        public CoordinationTask Task { get; }
        public ClashRunSnapshot Source { get; }
        public string ConfigurationJson { get; }
        public ClashAnalysisStore Store { get; }
        public ClashReviewService Reviews { get; }

        public ClashAnalysisSnapshot Analyze(ClashAnalysisProfile profile = null) =>
            new ClashAnalysisService(Store).Analyze(Task, Source, ConfigurationJson, AnalysisInputValidator.FindSourceDirectory(Root, "P1", "R1"), profile, CancellationToken.None);

        public string AnalysisDirectory(ClashAnalysisSnapshot snapshot) => Store.RunDirectory(snapshot.Manifest.ProjectId, snapshot.Manifest.SourceRunId, snapshot.Manifest.AnalysisRunId);

        public void Dispose() { if (Directory.Exists(Root)) Directory.Delete(Root, true); }

        private static string HexHash(string path)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(path))).Replace("-", "").ToLowerInvariant();
        }
    }
}
