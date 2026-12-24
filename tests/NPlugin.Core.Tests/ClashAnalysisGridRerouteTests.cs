using System.Linq;
using System.Threading;
using NPlugin.Core.ClashAnalysis;
using Xunit;

namespace NPlugin.Core.Tests;

public class ClashAnalysisGridRerouteTests
{
    [Fact]
    public void AStar_FindsEndpointPreservingPathAndValidatesSweptMesh()
    {
        var scene = ClashAnalysisGeometryTests.Scene(false);
        var result = ClashAnalysisGeometryTests.Result(scene);
        var profile = ClashAnalysisGeometryTests.Profile();
        profile.MoveSearch.ClearanceMillimeters = 25;

        var candidate = Assert.Single(new GridRerouteCandidateGenerator().Generate(result, scene, profile, "revision", CancellationToken.None));

        Assert.Equal(ProposalValidation.Approximate, candidate.GeometryValidation);
        Assert.True(candidate.ProposedCenterline.Count >= 4);
        Assert.Equal(90, Assert.Single(candidate.RequiredFittingAnglesDegrees));
        Assert.Equal(-500, candidate.FixedAnchors[0].X);
        Assert.Equal(500, candidate.FixedAnchors[1].X);
        Assert.False(candidate.EligibleForExecutionHandoff);
        Assert.Contains(candidate.RequiredFittings, item => item.Contains("A*"));
        Assert.Contains(candidate.ConstraintChecks, item => item.CheckId == "swept-segments" && item.State == "Passed");
    }

    [Fact]
    public void AStar_BlockedRegion_ReturnsNoCandidate()
    {
        var scene = ClashAnalysisGeometryTests.Scene(false);
        var result = ClashAnalysisGeometryTests.Result(scene);
        var blocker = scene.Elements.Single(item => item.Identity.UniqueId == "beam");
        blocker.Bounds.Min.X = -1000;
        blocker.Bounds.Max.X = 1000;
        blocker.Bounds.Min.Y = -1000;
        blocker.Bounds.Max.Y = 1000;
        blocker.Bounds.Min.Z = -1000;
        blocker.Bounds.Max.Z = 1000;
        var profile = ClashAnalysisGeometryTests.Profile();
        profile.MoveSearch.MaximumTranslationMillimeters = 100;
        profile.AStarSearch.MaximumExpandedNodes = 1000;

        Assert.Empty(new GridRerouteCandidateGenerator().Generate(result, scene, profile, "revision", CancellationToken.None));
    }

    [Fact]
    public void AStar_OffGridEndpoint_ReturnsNoCandidate()
    {
        var scene = ClashAnalysisGeometryTests.Scene(false);
        var target = scene.Elements.Single(item => item.Identity.UniqueId == "duct");
        target.SegmentEnd.X = 103;
        var result = ClashAnalysisGeometryTests.Result(scene);

        Assert.Empty(new GridRerouteCandidateGenerator().Generate(result, scene, ClashAnalysisGeometryTests.Profile(), "revision", CancellationToken.None));
    }
}
