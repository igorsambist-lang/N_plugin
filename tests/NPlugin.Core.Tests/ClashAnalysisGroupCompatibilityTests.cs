using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NPlugin.Core.ClashAnalysis;
using Xunit;

namespace NPlugin.Core.Tests;

public class ClashAnalysisGroupCompatibilityTests
{
    [Fact]
    public void SameElement_CanShareOneVirtualChangeAcrossMultipleClashes()
    {
        var scene = ClashAnalysisGeometryTests.Scene(false);
        var first = ClashAnalysisGeometryTests.Result(scene);
        var second = ClashAnalysisGeometryTests.Result(scene);
        second.ResultId = "C2";
        first.Candidates.Add(Candidate(first, "duct", 125));
        second.Candidates.Add(Candidate(second, "duct", 125));
        var snapshot = Snapshot(first, second);
        var group = new AnalyticalGroup { GroupId = "G1", ResultIds = new List<string> { "C1", "C2" } };

        var plan = new GroupCompatibilityPlanner().Find(group, snapshot, scene, CancellationToken.None);

        Assert.Equal("Compatible", plan.State);
        Assert.Equal(2, plan.Selections.Count);
        Assert.NotEmpty(plan.PlanId);
    }

    [Fact]
    public void SameElement_ConflictingMoves_AreBlocked()
    {
        var scene = ClashAnalysisGeometryTests.Scene(false);
        var first = ClashAnalysisGeometryTests.Result(scene);
        var second = ClashAnalysisGeometryTests.Result(scene);
        second.ResultId = "C2";
        first.Candidates.Add(Candidate(first, "duct", 125));
        second.Candidates.Add(Candidate(second, "duct", -125));
        var group = new AnalyticalGroup { GroupId = "G1", ResultIds = new List<string> { "C1", "C2" } };

        var plan = new GroupCompatibilityPlanner().Find(group, Snapshot(first, second), scene, CancellationToken.None);

        Assert.Equal("NoCompatibleCombination", plan.State);
        Assert.Contains(plan.Conflicts, item => item.Contains("противоречивые"));
    }

    [Fact]
    public void DifferentElements_NewCollisionBetweenCandidates_IsBlocked()
    {
        var scene = ClashAnalysisGeometryTests.Scene(true);
        var first = ClashAnalysisGeometryTests.Result(scene);
        var second = ClashAnalysisGeometryTests.Result(scene);
        second.ResultId = "C2";
        first.Candidates.Add(Candidate(first, "duct", 125));
        second.Candidates.Add(Candidate(second, "pipe", -125, scene));
        var group = new AnalyticalGroup { GroupId = "G1", ResultIds = new List<string> { "C1", "C2" } };

        var plan = new GroupCompatibilityPlanner().Find(group, Snapshot(first, second), scene, CancellationToken.None);

        Assert.Equal("NoCompatibleCombination", plan.State);
        Assert.Contains(plan.Conflicts, item => item.Contains("Виртуальные кандидаты"));
    }

    private static ClashAnalysisSnapshot Snapshot(params AnalyticalResult[] results) => new ClashAnalysisSnapshot
    {
        Manifest = new ClashAnalysisRunManifest { SourceSnapshotSha256 = "revision" },
        Results = results.ToList(),
    };

    private static SolutionCandidate Candidate(AnalyticalResult result, string targetId, double y, AnalysisGeometrySnapshot scene = null)
    {
        var target = result.Record.ElementA.Identity.UniqueId == targetId ? result.Record.ElementA : result.Record.ElementB;
        var identity = target?.Identity?.UniqueId == targetId ? target.Identity : scene.Elements.Single(item => item.Identity.UniqueId == targetId).Identity;
        return new SolutionCandidate
        {
            CandidateId = result.ResultId + "-" + targetId + "-" + y,
            Kind = ClashDisposition.Move,
            Target = identity,
            Translation = new ClashVectorMillimeters { Y = y },
            ProposedCenterline = new List<ClashPointMillimeters>
            {
                new ClashPointMillimeters { X = -500, Y = y },
                new ClashPointMillimeters { X = 500, Y = y },
            },
            GeometryValidation = ProposalValidation.Approximate,
        };
    }
}
