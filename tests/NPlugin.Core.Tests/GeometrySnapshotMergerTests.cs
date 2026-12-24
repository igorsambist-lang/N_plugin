using System.Linq;
using NPlugin.Core.ClashAnalysis;
using Xunit;

namespace NPlugin.Core.Tests;

public class GeometrySnapshotMergerTests
{
    [Fact]
    public void MatchingSnapshot_MergesMetadataAndMarksVerifiedCoverage()
    {
        var scene = ClashAnalysisGeometryTests.Scene(true);
        var target = scene.Elements.Single(item => item.Identity.UniqueId == "duct");
        target.Category = "Воздуховоды";
        target.ConnectorTopologyVerified = true;
        var snapshot = Snapshot(scene, "C1");
        snapshot.Results[0].Record.ElementA.Category = "";

        GeometrySnapshotMerger.Apply(snapshot, scene);

        var result = snapshot.Results[0];
        Assert.Equal("Воздуховоды", result.Record.ElementA.Category);
        Assert.True(result.Record.HasVerifiedSolidGeometry);
        Assert.True(result.Record.HasCompleteNeighborGeometry);
        Assert.Equal("SolidMesh", result.Record.ElementA.SourceQuality["geometry"]);
        Assert.Equal(scene.SnapshotId, snapshot.Manifest.GeometrySnapshotId);
        Assert.True(snapshot.Manifest.GeometryCoverageComplete);
        Assert.Equal(target.SegmentEnd.X - target.SegmentStart.X, result.Record.ElementA.LocalAxisInWorld.X);
    }

    [Fact]
    public void WrongNwfHash_IsRejectedBeforeMerge()
    {
        var scene = ClashAnalysisGeometryTests.Scene(false);
        var snapshot = Snapshot(scene, "C1");
        snapshot.Manifest.SourceNwfSha256 = "other";

        Assert.Throws<System.InvalidOperationException>(() => GeometrySnapshotMerger.Apply(snapshot, scene));
        Assert.Equal("", snapshot.Manifest.GeometrySnapshotId);
    }

    [Fact]
    public void MissingIdentity_IsVisibleAndRepeatedMergeDoesNotDuplicateWarning()
    {
        var scene = ClashAnalysisGeometryTests.Scene(false);
        var snapshot = Snapshot(scene, "C1");
        snapshot.Results[0].Record.ElementA.Identity.UniqueId = "missing";

        GeometrySnapshotMerger.Apply(snapshot, scene);
        GeometrySnapshotMerger.Apply(snapshot, scene);

        var result = snapshot.Results[0];
        Assert.False(result.Record.HasVerifiedSolidGeometry);
        Assert.Equal(1, result.Record.DataWarnings.Count(item => item.Contains("не сопоставлены")));
        Assert.Equal(1, result.Record.ElementB.DataWarnings.Count(item => item.Contains("sidecar топологии")));
        Assert.Equal("Missing", result.Record.ElementB.SourceQuality["connectors"]);
    }

    private static ClashAnalysisSnapshot Snapshot(AnalysisGeometrySnapshot scene, string id) => new ClashAnalysisSnapshot
    {
        Manifest = new ClashAnalysisRunManifest { SourceNwfSha256 = scene.SourceNwfSha256 },
        Results = { ClashAnalysisGeometryTests.Result(scene) },
    };
}
