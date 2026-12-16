using System;
using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.Coordination;
using Xunit;

namespace NPlugin.Core.Tests;

public class EngineerResponseTests
{
    [Fact]
    public void ExampleResponse_SerializesWithCreatedAtAndNativeStatuses()
    {
        var response = Response("E1", "C1");
        response.ProposedStatus = "Approved";
        response.Reason = EngineerDecisionReason.AcceptedIntersection;
        response.Comment = "Проход через гильзу согласован по узлу ВК-17";
        var package = new EngineerResponsePackage { ProjectId = "P1", Responses = new List<EngineerResponse> { response } };

        var json = Json.Serialize(package);

        Assert.Contains("\"createdAt\"", json);
        Assert.DoesNotContain("\"createdAtUtc\"", json);
        Assert.Contains("\"proposedStatus\": \"Approved\"", json);
        Assert.Contains("\"schemaVersion\": 1", json);
    }

    [Fact]
    public void Import_MatchesByPersistentIdAndDetectsRepeatedResponse()
    {
        var current = new[] { Result("C1", "T1", "rev12") };
        var package = Package(Response("E1", "C1"), Response("E1", "C1"));

        var summary = EngineerResponseService.Import(package, current);

        Assert.Equal(1, summary.Accepted);
        Assert.Equal(1, summary.Repeated);
    }

    [Fact]
    public void Import_OppositeAnswersGoToCoordinator()
    {
        var first = Response("E1", "C1");
        first.ProposedStatus = "Approved";
        first.Reason = EngineerDecisionReason.AcceptedIntersection;
        first.Comment = "Согласовано";
        var second = Response("E2", "C1");
        second.ProposedStatus = "Active";
        second.Reason = EngineerDecisionReason.NeedsClarification;
        var package = Package(first, second);

        var summary = EngineerResponseService.Import(package, new[] { Result("C1", "T1", "rev12") });

        Assert.Equal(0, summary.Accepted);
        Assert.Equal(2, summary.Disputed);
        Assert.All(summary.Matches, match => Assert.Equal(ResponseMatchState.Conflicting, match.State));
    }

    [Fact]
    public void Import_RequiresCommentForFalsePositiveAndAcceptedIntersection()
    {
        var response = Response("E1", "C1");
        response.Reason = EngineerDecisionReason.FalsePositive;
        response.Comment = "";

        var summary = EngineerResponseService.Import(Package(response), new[] { Result("C1", "T1", "rev12") });

        Assert.Equal(ResponseMatchState.Invalid, summary.Matches.Single().State);
    }

    [Fact]
    public void Import_StaleRevisionIsNotAccepted()
    {
        var summary = EngineerResponseService.Import(Package(Response("E1", "C1")), new[] { Result("C1", "T1", "rev13") });
        Assert.Equal(ResponseMatchState.Stale, summary.Matches.Single().State);
    }

    [Fact]
    public void Import_FallsBackToSourceManifestPairAndDisambiguatesPoints()
    {
        var old = Result("OLD", "T1", "rev12");
        var first = Result("NEW1", "T1", "rev12");
        first.ElementA = old.ElementA;
        first.ElementB = old.ElementB;
        first.Point = new ClashPointMeters { X = 0 };
        var second = Result("NEW2", "T1", "rev12");
        second.ElementA = old.ElementA;
        second.ElementB = old.ElementB;
        second.Point = new ClashPointMeters { X = 1 };
        var response = Response("E1", "OLD");
        response.Point = new ClashPointMeters { X = 0.01 };

        var summary = EngineerResponseService.Import(Package(response), new[] { first, second }, pointToleranceMeters: 0.05,
            sourceManifest: new List<ClashResultRecord> { old });

        Assert.Equal(ResponseMatchState.Accepted, summary.Matches.Single().State);
        Assert.Equal("NEW1", summary.Matches.Single().Result.ResultId);
    }

    [Fact]
    public void Import_MultiplePointsWithoutCoordinateAreAmbiguous()
    {
        var old = Result("OLD", "T1", "rev12");
        var first = Result("NEW1", "T1", "rev12");
        first.ElementA = old.ElementA;
        first.ElementB = old.ElementB;
        var second = Result("NEW2", "T1", "rev12");
        second.ElementA = old.ElementA;
        second.ElementB = old.ElementB;

        var summary = EngineerResponseService.Import(Package(Response("E1", "OLD")), new[] { first, second },
            sourceManifest: new List<ClashResultRecord> { old });

        Assert.Equal(ResponseMatchState.Ambiguous, summary.Matches.Single().State);
    }

    private static EngineerResponse Response(string responseId, string resultId)
    {
        return new EngineerResponse
        {
            ProjectId = "P1",
            RunId = "R42",
            TestId = "T1",
            ResultId = resultId,
            ResponseId = responseId,
            SourceRevision = "rev12",
            OriginalStatus = "Active",
            ProposedStatus = "Reviewed",
            Reason = EngineerDecisionReason.NeedsClarification,
            Comment = "Проверено инженером",
            Author = "engineer-03",
            CreatedAt = new DateTime(2026, 12, 15, 18, 0, 0, DateTimeKind.Utc),
        };
    }

    private static EngineerResponsePackage Package(params EngineerResponse[] responses)
    {
        return new EngineerResponsePackage { ProjectId = "P1", Responses = responses.ToList() };
    }

    private static ClashResultRecord Result(string id, string testId, string revision)
    {
        return new ClashResultRecord
        {
            ResultId = id,
            TestId = testId,
            SourceRevision = revision,
            ElementA = new ClashElementIdentity { ModelId = "M1", UniqueId = "A" },
            ElementB = new ClashElementIdentity { ModelId = "M2", UniqueId = "B" },
        };
    }
}
