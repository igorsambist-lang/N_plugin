using System;
using System.Collections.Generic;
using System.Linq;

namespace NPlugin.Core.ClashAnalysis;

public static class GeometrySnapshotMerger
{
    public static void Apply(ClashAnalysisSnapshot snapshot, AnalysisGeometrySnapshot geometry)
    {
        if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
        if (geometry == null) throw new ArgumentNullException(nameof(geometry));
        if (snapshot.Manifest.SourceNwfSha256 != geometry.SourceNwfSha256)
            throw new InvalidOperationException("Геометрия относится к другому NWF SHA-256.");
        var index = new GeometrySnapshotIndex(geometry);
        foreach (var result in snapshot.Results)
        {
            var a = index.Find(result.Record.ElementA);
            var b = index.Find(result.Record.ElementB);
            Merge(result.Record.ElementA, a);
            Merge(result.Record.ElementB, b);
            result.Record.HasVerifiedSolidGeometry = IsSolidMesh(a) && IsSolidMesh(b);
            result.Record.HasCompleteNeighborGeometry = geometry.CoverageComplete && geometry.Models.All(model => model.ScanCompleted);
            const string unmatched = "Одна или обе стороны не сопоставлены со снимком геометрии однозначно.";
            if ((a == null || b == null) && !result.Record.DataWarnings.Contains(unmatched)) result.Record.DataWarnings.Add(unmatched);
        }
        snapshot.Manifest.GeometrySnapshotId = geometry.SnapshotId;
        snapshot.Manifest.GeometryCoverageComplete = geometry.CoverageComplete;
        snapshot.Warnings.AddRange(geometry.Warnings);
    }

    private static void Merge(ClashElementAnalysis element, AnalysisGeometryElement geometry)
    {
        if (element == null || geometry == null) return;
        if (string.IsNullOrWhiteSpace(element.Category)) element.Category = geometry.Category ?? "";
        if (string.IsNullOrWhiteSpace(element.System)) element.System = geometry.System ?? "";
        if (string.IsNullOrWhiteSpace(element.Level)) element.Level = geometry.Level ?? "";
        if (string.IsNullOrWhiteSpace(element.Zone)) element.Zone = geometry.Zone ?? "";
        element.HasConnectorTopology = geometry.ConnectorTopologyVerified;
        element.SourceQuality["geometry"] = geometry.GeometryQuality;
        element.SourceQuality["straightness"] = geometry.AxisSource;
        if (geometry.SegmentStart != null && geometry.SegmentEnd != null)
            element.LocalAxisInWorld = new ClashVectorMillimeters
            {
                X = geometry.SegmentEnd.X - geometry.SegmentStart.X,
                Y = geometry.SegmentEnd.Y - geometry.SegmentStart.Y,
                Z = geometry.SegmentEnd.Z - geometry.SegmentStart.Z,
            };
        const string missingSidecar = "Read-only sidecar топологии Revit отсутствует.";
        element.DataWarnings.Remove(missingSidecar);
        if (geometry.ConnectorTopologyVerified == true) element.SourceQuality["connectors"] = "VerifiedSnapshotProperty";
        else
        {
            element.SourceQuality["connectors"] = "Missing";
            if (!element.DataWarnings.Contains(missingSidecar)) element.DataWarnings.Add(missingSidecar);
        }
    }

    private static bool IsSolidMesh(AnalysisGeometryElement element) => element?.GeometryQuality == "SolidMesh" && element.Mesh?.IsValid() == true;
}
