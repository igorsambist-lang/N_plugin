using System;
using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.Coordination;

namespace NPlugin.Core.ClashAnalysis;

public sealed class MoveSearchOptions
{
    public bool Enabled { get; set; } = true;
    public double ClearanceMillimeters { get; set; }
    public double MaximumTranslationMillimeters { get; set; } = 2000;
    public List<double> SearchGridMillimeters { get; set; } = new List<double> { 25, 50, 100 };
    public int MaximumCandidatesPerDirection { get; set; } = 12;
    public int MaximumCandidates { get; set; } = 3;
    public int MaximumTrianglePairsPerCandidate { get; set; } = 250000;
    public bool AllowVerticalMove { get; set; } = true;
}

public sealed class RerouteSearchOptions
{
    public bool Enabled { get; set; } = true;
    public List<double> FittingAnglesDegrees { get; set; } = new List<double> { 45, 90 };
    public double MinimumStraightMillimeters { get; set; } = 50;
    public double MaximumAddedLengthMillimeters { get; set; } = 5000;
    public int MaximumCandidates { get; set; } = 2;
}

public sealed class AStarSearchOptions
{
    public bool Enabled { get; set; } = true;
    public int MaximumExpandedNodes { get; set; } = 25000;
    public int MaximumCandidates { get; set; } = 1;
}

public sealed class GeometryBoundingBox
{
    public ClashPointMillimeters Min { get; set; } = new ClashPointMillimeters();
    public ClashPointMillimeters Max { get; set; } = new ClashPointMillimeters();

    public GeometryBoundingBox Translate(ClashVectorMillimeters value) => new GeometryBoundingBox
    {
        Min = Point(Min.X + value.X, Min.Y + value.Y, Min.Z + value.Z),
        Max = Point(Max.X + value.X, Max.Y + value.Y, Max.Z + value.Z),
    };

    public GeometryBoundingBox Expand(double value) => new GeometryBoundingBox
    {
        Min = Point(Min.X - value, Min.Y - value, Min.Z - value),
        Max = Point(Max.X + value, Max.Y + value, Max.Z + value),
    };

    public bool Intersects(GeometryBoundingBox other, double clearance = 0)
    {
        if (other == null) return false;
        return Min.X <= other.Max.X + clearance && Max.X + clearance >= other.Min.X &&
               Min.Y <= other.Max.Y + clearance && Max.Y + clearance >= other.Min.Y &&
               Min.Z <= other.Max.Z + clearance && Max.Z + clearance >= other.Min.Z;
    }

    public ClashPointMillimeters Center() => Point((Min.X + Max.X) / 2, (Min.Y + Max.Y) / 2, (Min.Z + Max.Z) / 2);

    public bool IsValid()
    {
        return Min != null && Max != null && Finite(Min.X) && Finite(Min.Y) && Finite(Min.Z) && Finite(Max.X) && Finite(Max.Y) && Finite(Max.Z) &&
               Min.X <= Max.X && Min.Y <= Max.Y && Min.Z <= Max.Z;
    }

    public static GeometryBoundingBox FromPoints(IEnumerable<ClashPointMillimeters> points)
    {
        var list = new List<ClashPointMillimeters>(points ?? Enumerable.Empty<ClashPointMillimeters>());
        if (list.Count == 0) return null;
        return new GeometryBoundingBox
        {
            Min = Point(list.Min(item => item.X), list.Min(item => item.Y), list.Min(item => item.Z)),
            Max = Point(list.Max(item => item.X), list.Max(item => item.Y), list.Max(item => item.Z)),
        };
    }

    private static ClashPointMillimeters Point(double x, double y, double z) => new ClashPointMillimeters { X = x, Y = y, Z = z };
    private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
}

public sealed class GeometryMesh
{
    public List<ClashPointMillimeters> Vertices { get; set; } = new List<ClashPointMillimeters>();
    public List<int> TriangleIndices { get; set; } = new List<int>();
    public int LineCount { get; set; }
    public int PointCount { get; set; }

    public bool IsValid()
    {
        if (TriangleIndices.Count == 0 || TriangleIndices.Count % 3 != 0 || Vertices.Any(point => point == null)) return false;
        return TriangleIndices.All(index => index >= 0 && index < Vertices.Count);
    }
}

public sealed class AnalysisGeometryElement
{
    public string StableKey { get; set; } = "";
    public ClashElementIdentity Identity { get; set; } = new ClashElementIdentity();
    public List<string> LinkInstancePath { get; set; } = new List<string>();
    public string Category { get; set; } = "";
    public string System { get; set; } = "";
    public string Level { get; set; } = "";
    public string Zone { get; set; } = "";
    public string Section { get; set; } = "";
    public GeometryBoundingBox Bounds { get; set; }
    public GeometryMesh Mesh { get; set; } = new GeometryMesh();
    public bool IsSolid { get; set; }
    public int PrimitiveCount { get; set; }
    public string GeometryQuality { get; set; } = "Missing";
    public bool IsStraightSegment { get; set; }
    public bool? EndpointsAllowTranslation { get; set; }
    public bool? ConnectorTopologyVerified { get; set; }
    public bool RevisionVerified { get; set; }
    public bool RoutingPreferencesVerified { get; set; }
    public double? NominalDiameterMillimeters { get; set; }
    public string ProfileShape { get; set; } = "";
    public double? WidthMillimeters { get; set; }
    public double? HeightMillimeters { get; set; }
    public double? RoutingPrimarySizeMillimeters { get; set; }
    public string RoutingPrimarySizeSource { get; set; } = "";
    public double? FlowCubicMetersPerSecond { get; set; }
    public string FlowSource { get; set; } = "";
    public double? AirTemperatureCelsius { get; set; }
    public string AirTemperatureSource { get; set; } = "";
    public double? RoughnessMillimeters { get; set; }
    public string RoughnessSource { get; set; } = "";
    public bool? IsFlexibleDuct { get; set; }
    public bool SystemCriticalPathVerified { get; set; }
    public double? SystemCriticalPathPressureLossPascals { get; set; }
    public string SystemCriticalPathSource { get; set; } = "";
    public List<RoutingPreferenceRecord> RoutingPreferences { get; set; } = new List<RoutingPreferenceRecord>();
    public List<string> PreferredFittingTypes { get; set; } = new List<string>();
    public ClashPointMillimeters SegmentStart { get; set; }
    public ClashPointMillimeters SegmentEnd { get; set; }
    public string AxisSource { get; set; } = "";
    public Dictionary<string, string> SourceQuality { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}

public sealed class GeometryModelCoverage
{
    public string ModelId { get; set; } = "";
    public string NwcSha256 { get; set; } = "";
    public int ElementCount { get; set; }
    public int MeshElementCount { get; set; }
    public bool ScanCompleted { get; set; }
}

public sealed class AnalysisGeometrySnapshot
{
    public string SchemaVersion { get; set; } = "1.0";
    public string SnapshotId { get; set; } = "";
    public string SourceNwfSha256 { get; set; } = "";
    public string ExtractorVersion { get; set; } = "Manage2025-Mesh-v1";
    public int TriangleLimitPerElement { get; set; } = 250000;
    public int TriangleLimitTotal { get; set; } = 1000000;
    public string CoordinateFrameId { get; set; } = "NavisworksDocumentWorld";
    public string Units { get; set; } = "mm";
    public bool CoverageComplete { get; set; }
    public List<GeometryModelCoverage> Models { get; set; } = new List<GeometryModelCoverage>();
    public List<AnalysisGeometryElement> Elements { get; set; } = new List<AnalysisGeometryElement>();
    public List<string> Warnings { get; set; } = new List<string>();
}
