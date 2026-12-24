using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NPlugin.Core.ClashAnalysis;
using NPlugin.Core.Coordination;
using Xunit;

namespace NPlugin.Core.Tests;

public class NAgentSafetyTests
{
    [Fact]
    public void Agent_CannotPublishApproveOrModifyHardLock()
    {
        var snapshot = Snapshot();
        var authorizer = new NAgentActionAuthorizer();
        foreach (var action in new[] { "Publish", "Approved", "AuthorizeException", "ApproveCandidate", "ApproveGroup", "ModifyHardLock" })
        {
            var decision = authorizer.Authorize(snapshot, Request(action));
            Assert.False(decision.Allowed);
            Assert.True(decision.RequiresHuman);
        }
    }

    [Fact]
    public void AgentSuggestion_IsAuditedIdempotentlyWithoutChangingReview()
    {
        var root = Path.Combine(Path.GetTempPath(), "NPluginAgent_" + Guid.NewGuid().ToString("N"));
        try
        {
            var snapshot = Snapshot();
            var store = new ClashAnalysisStore(root);
            store.Create(snapshot, PriorityPolicyResolver.DefaultProfile(), "{}", "");
            var request = Request("SuggestClassification");
            request.SuggestedClassification = ClashClassification.SuspectedFalsePositive;
            store.AppendAgentSuggestion(snapshot, request);
            store.AppendAgentSuggestion(snapshot, request);

            var events = store.Events("P1", "R1", "A1");
            Assert.Single(events);
            Assert.Equal(0, snapshot.Results[0].Revision);
            Assert.Equal(ReviewState.Pending, snapshot.Results[0].Review.State);
            Assert.Equal(NativeClashStatus.New, snapshot.Results[0].NativeStatusAfter);
            request.Explanation = "changed payload";
            Assert.Throws<InvalidDataException>(() => store.AppendAgentSuggestion(snapshot, request));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void Agent_InvalidCandidateAndStaleSnapshot_AreRejected()
    {
        var snapshot = Snapshot();
        snapshot.Results[0].Candidates[0].GeometryValidation = ProposalValidation.Invalid;
        var invalid = Request("SuggestCandidate");
        invalid.CandidateId = "candidate-1";
        Assert.False(new NAgentActionAuthorizer().Authorize(snapshot, invalid).Allowed);

        snapshot.Results[0].Candidates[0].GeometryValidation = ProposalValidation.Approximate;
        snapshot.Manifest.State = ClashAnalysisState.Stale;
        Assert.False(new NAgentActionAuthorizer().Authorize(snapshot, invalid).Allowed);
    }

    [Fact]
    public void Agent_AmbiguousCandidateAndInvalidScope_AreDeniedWithoutExceptions()
    {
        var snapshot = Snapshot();
        var second = snapshot.Results[0];
        var other = new AnalyticalResult
        {
            ResultId = "C2",
            Record = second.Record,
            Review = new CoordinatorReview(),
            Candidates = new List<SolutionCandidate>
            {
                new SolutionCandidate { CandidateId = "candidate-1", GeometryValidation = ProposalValidation.Approximate },
            },
        };
        snapshot.Results.Add(other);
        var authorizer = new NAgentActionAuthorizer();
        var ambiguous = Request("SuggestCandidate");
        ambiguous.CandidateId = "candidate-1";
        ambiguous.ResultIds.Add("C2");
        Assert.False(authorizer.Authorize(snapshot, ambiguous).Allowed);

        var wrongProject = Request("RequestReview");
        wrongProject.ProjectId = "OTHER";
        Assert.False(authorizer.Authorize(snapshot, wrongProject).Allowed);
        var duplicatedIds = Request("RequestReview");
        duplicatedIds.ResultIds.Add("C1");
        Assert.False(authorizer.Authorize(snapshot, duplicatedIds).Allowed);
        Assert.False(authorizer.Authorize(snapshot, Request("UnknownAction")).Allowed);
        Assert.False(authorizer.Authorize(snapshot, Request("SuggestClassification")).Allowed);
    }

    private static AgentActionRequest Request(string action) => new AgentActionRequest
    {
        Action = action,
        ProjectId = "P1",
        AnalysisRunId = "A1",
        ResultIds = new List<string> { "C1" },
        Explanation = "Explainable local suggestion",
    };

    private static ClashAnalysisSnapshot Snapshot() => new ClashAnalysisSnapshot
    {
        Manifest = new ClashAnalysisRunManifest { ProjectId = "P1", SourceRunId = "R1", AnalysisRunId = "A1", State = ClashAnalysisState.ReadyForReview },
        Results = new List<AnalyticalResult>
        {
            new AnalyticalResult
            {
                ResultId = "C1",
                Record = new ClashRecord { Source = new ClashResultRecord { ResultId = "C1", Status = NativeClashStatus.New } },
                Review = new CoordinatorReview(),
                Candidates = new List<SolutionCandidate>
                {
                    new SolutionCandidate { CandidateId = "candidate-1", GeometryValidation = ProposalValidation.Approximate, EligibleForExecutionHandoff = false },
                },
            },
        },
    };
}
