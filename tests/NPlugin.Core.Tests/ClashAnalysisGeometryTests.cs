using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NPlugin.Core.ClashAnalysis;
using NPlugin.Core.Coordination;
using Xunit;

namespace NPlugin.Core.Tests;

public class ClashAnalysisGeometryTests
{
    [Fact]
    public void Move_ChecksThirdElementAndReturnsApproximateAlternative()
    {
        var scene = Scene(thirdElement: true);
        var result = Result(scene);
        var profile = Profile();

        var candidates = new MoveCandidateGenerator().Generate(result, scene, profile, "revision", CancellationToken.None);

        var valid = candidates.Where(Valid).ToList();
        Assert.NotEmpty(valid);
        Assert.Contains(candidates, candidate => candidate.GeometryValidation == ProposalValidation.Invalid && candidate.RejectionReasons.Any(reason => reason.Contains("pipe")));
        Assert.All(valid, candidate => Assert.Equal(ProposalValidation.Approximate, candidate.GeometryValidation));
        Assert.All(valid, candidate => Assert.False(candidate.EligibleForExecutionHandoff));
        Assert.Equal(ClashDisposition.Move, result.Assessment.Disposition);
    }

    [Fact]
    public void Move_WithVerifiedTopologyAxisAndCoverage_IsVerifiedWithinSnapshot()
    {
        var scene = Scene(thirdElement: false);
        var target = scene.Elements.Single(item => item.Identity.UniqueId == "duct");
        target.ConnectorTopologyVerified = true;
        target.EndpointsAllowTranslation = true;
        target.AxisSource = "RevitSidecar";
        target.RevisionVerified = true;
        var result = Result(scene);

        var candidates = new MoveCandidateGenerator().Generate(result, scene, Profile(), "revision", CancellationToken.None);

        var verified = candidates.Where(candidate => candidate.GeometryValidation == ProposalValidation.VerifiedWithinSnapshot).ToList();
        Assert.NotEmpty(verified);
        Assert.All(verified, candidate => Assert.True(candidate.Cost.HasValue));
        Assert.All(verified, candidate => Assert.Equal("EvaluatedWithinSnapshot", candidate.EngineeringRisk));
        Assert.All(verified.SelectMany(candidate => candidate.ConstraintChecks), check => Assert.Equal("Passed", check.State));
    }

    [Fact]
    public void Move_WithoutFreeArea_ReturnsNoFeasibleInsteadOfInventingRoute()
    {
        var scene = Scene(thirdElement: false);
        var result = Result(scene);
        var profile = Profile();
        profile.MoveSearch.MaximumTranslationMillimeters = 100;
        profile.MoveSearch.SearchGridMillimeters = new List<double> { 25 };

        var candidates = new MoveCandidateGenerator().Generate(result, scene, profile, "revision", CancellationToken.None);

        Assert.DoesNotContain(candidates, Valid);
        Assert.Equal(ClashDisposition.NoFeasibleSolution, result.Assessment.Disposition);
    }

    [Fact]
    public void Move_MissingNeighborMesh_IsNeedsData()
    {
        var scene = Scene(thirdElement: false);
        var neighbor = scene.Elements.Single(item => item.Identity.UniqueId == "beam");
        neighbor.GeometryQuality = "BoundingBoxOnly";
        neighbor.Mesh = new GeometryMesh();
        var result = Result(scene);

        var profile = Profile();
        profile.MoveSearch.MaximumTranslationMillimeters = 100;
        var candidates = new MoveCandidateGenerator().Generate(result, scene, profile, "revision", CancellationToken.None);

        Assert.DoesNotContain(candidates, Valid);
        Assert.Contains(candidates, candidate => candidate.GeometryValidation == ProposalValidation.NeedsData);
        Assert.Equal(ClashDisposition.InsufficientData, result.Assessment.Disposition);
    }

    [Fact]
    public void Move_FixedEndpointsAndUnknownStraightness_DoNotGenerateVector()
    {
        var scene = Scene(thirdElement: false);
        scene.Elements.Single(item => item.Identity.UniqueId == "duct").EndpointsAllowTranslation = false;
        var result = Result(scene);
        Assert.Empty(new MoveCandidateGenerator().Generate(result, scene, Profile(), "revision", CancellationToken.None));
        Assert.Equal(ClashDisposition.InsufficientData, result.Assessment.Disposition);

        scene.Elements.Single(item => item.Identity.UniqueId == "duct").EndpointsAllowTranslation = true;
        scene.Elements.Single(item => item.Identity.UniqueId == "duct").IsStraightSegment = false;
        Assert.Empty(new MoveCandidateGenerator().Generate(result, scene, Profile(), "revision", CancellationToken.None));
    }

    [Fact]
    public void Move_EqualRanks_EvaluateBothSides()
    {
        var scene = Scene(thirdElement: false);
        var result = Result(scene);
        result.Record.ElementA.Category = "Воздуховоды";
        result.Record.ElementB.Category = "Воздуховоды";
        result.Record.ElementB.Discipline = "ОВ";
        result.Record.ElementB.SourceSection = "ОВ";
        result.Record.ElementB.System = "ОВ2";
        result.Record.ElementB.IsGravityFlow = false;
        result.Record.ElementA.IsGravityFlow = false;
        result.Record.ElementA.OuterWidthMillimeters = 100;
        result.Record.ElementB.OuterWidthMillimeters = 100;
        result.Assessment = new ClashRuleEngine().Classify(result.Record, PriorityPolicyResolver.DefaultProfile());

        var candidates = new MoveCandidateGenerator().Generate(result, scene, Profile(), "revision", CancellationToken.None);

        Assert.Contains(candidates, candidate => Valid(candidate) && candidate.Target.UniqueId == "duct");
        Assert.Contains(candidates, candidate => Valid(candidate) && candidate.Target.UniqueId == "beam");
    }

    [Fact]
    public void MeshIntersection_DetectsCollisionAndClearanceDistance()
    {
        var first = Box("a", 0, 0, 0, 100, 100, 100);
        var second = Box("b", 100, 0, 0, 100, 100, 100);
        var index = new TriangleMeshIndex(second.Mesh);

        var touching = index.Check(first.Mesh, new ClashVectorMillimeters(), 0, 10000);
        var separated = index.Check(first.Mesh, new ClashVectorMillimeters { X = -25 }, 30, 10000);

        Assert.Equal("Intersect", touching.State);
        Assert.Equal("Clearance", separated.State);
        Assert.Equal(25, separated.MinimumDistanceMillimeters, 6);

        var third = Box("third", 0, 150, 0, 100, 100, 100);
        Assert.Equal("Intersect", new TriangleMeshIndex(third.Mesh).Check(first.Mesh, new ClashVectorMillimeters { Y = 125 }, 0, 10000).State);
    }

    [Fact]
    public void GeometryCache_ReusesSnapshotAndRejectsWrongNwf()
    {
        var root = Path.Combine(Path.GetTempPath(), "NPluginGeometry_" + Guid.NewGuid().ToString("N"));
        try
        {
            var scene = Scene(false);
            var store = new GeometrySnapshotStore(root);
            store.Save(scene, "P1", "R1");
            Assert.NotNull(store.Load("P1", "R1", scene.SnapshotId, "hash"));
            store.Save(scene, "P1", "R1");
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(store.PathFor("P1", "R1", scene.SnapshotId)), "*"));
            Assert.Throws<InvalidDataException>(() => store.Load("P1", "R1", scene.SnapshotId, "other"));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private static bool Valid(SolutionCandidate candidate) => candidate.GeometryValidation == ProposalValidation.Approximate || candidate.GeometryValidation == ProposalValidation.VerifiedWithinSnapshot;

    internal static ClashAnalysisProfile Profile() => new ClashAnalysisProfile
    {
        PriorityPolicy = PriorityPolicyResolver.DefaultPolicy(),
        MoveSearch = new MoveSearchOptions
        {
            MaximumTranslationMillimeters = 500,
            SearchGridMillimeters = new List<double> { 25 },
            MaximumCandidatesPerDirection = 30,
            MaximumCandidates = 3,
        },
    };

    internal static AnalyticalResult Result(AnalysisGeometrySnapshot scene)
    {
        var a = ClashAnalysisRuleTests.Element("duct", "Воздуховоды", "ОВ", width: 100);
        var b = ClashAnalysisRuleTests.Element("beam", "Балки", "КР");
        var result = new AnalyticalResult
        {
            ResultId = "C1",
            Record = new ClashRecord
            {
                Source = new ClashResultRecord { ResultId = "C1", TestId = "T1", Kind = ClashKind.Hard, Status = NativeClashStatus.New },
                ElementA = a,
                ElementB = b,
            },
        };
        result.Assessment = new ClashRuleEngine().Classify(result.Record, PriorityPolicyResolver.DefaultProfile());
        return result;
    }

    internal static AnalysisGeometrySnapshot Scene(bool thirdElement)
    {
        var scene = new AnalysisGeometrySnapshot
        {
            SnapshotId = "GEO-test",
            SourceNwfSha256 = "hash",
            CoverageComplete = true,
            Models = new List<GeometryModelCoverage> { new GeometryModelCoverage { ModelId = "M", ScanCompleted = true } },
        };
        var target = Box("duct", 0, 0, 0, 1000, 100, 100);
        target.IsStraightSegment = true;
        target.SegmentStart = new ClashPointMillimeters { X = -500 };
        target.SegmentEnd = new ClashPointMillimeters { X = 500 };
        target.AxisSource = "ExplicitStraightFlag+BoundingBoxLongestAxis";
        scene.Elements.Add(target);
        scene.Elements.Add(Box("beam", 0, 0, 0, 100, 100, 100));
        if (thirdElement)
        {
            var pipe = Box("pipe", 0, 150, 0, 100, 100, 100);
            scene.Elements.Add(pipe);
        }
        return scene;
    }

    private static AnalysisGeometryElement Box(string id, double centerX, double centerY, double centerZ, double sizeX, double sizeY, double sizeZ)
    {
        var identity = new ClashElementIdentity { ModelId = id == "beam" ? "S" : "M", UniqueId = id, StableItemGuid = Guid.NewGuid().ToString(), DisplayName = id };
        var min = new ClashPointMillimeters { X = centerX - sizeX / 2, Y = centerY - sizeY / 2, Z = centerZ - sizeZ / 2 };
        var max = new ClashPointMillimeters { X = centerX + sizeX / 2, Y = centerY + sizeY / 2, Z = centerZ + sizeZ / 2 };
        var vertices = new[]
        {
            Point(min.X, min.Y, min.Z), Point(max.X, min.Y, min.Z), Point(max.X, max.Y, min.Z), Point(min.X, max.Y, min.Z),
            Point(min.X, min.Y, max.Z), Point(max.X, min.Y, max.Z), Point(max.X, max.Y, max.Z), Point(min.X, max.Y, max.Z),
        };
        var indices = new[]
        {
            0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7,
            0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5,
            2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7,
        };
        return new AnalysisGeometryElement
        {
            StableKey = new ClashElementAnalysis { Identity = identity }.StableKey(),
            Identity = identity,
            Bounds = new GeometryBoundingBox { Min = min, Max = max },
            Mesh = new GeometryMesh { Vertices = vertices.ToList(), TriangleIndices = indices.ToList() },
            IsSolid = true,
            GeometryQuality = "SolidMesh",
            IsStraightSegment = true,
            SegmentStart = Point(min.X, centerY, centerZ),
            SegmentEnd = Point(max.X, centerY, centerZ),
            AxisSource = "ExplicitStraightFlag+BoundingBoxLongestAxis",
        };
    }

    private static ClashPointMillimeters Point(double x, double y, double z) => new ClashPointMillimeters { X = x, Y = y, Z = z };
}
