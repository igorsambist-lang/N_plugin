using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace NPlugin.Core.HeatLoss.Domain;

public enum BoundaryFaceKind
{
    Side,
    Top,
    Bottom,
    Free,
}

public enum BoundaryDiagnosticCode
{
    None,
    FreeFace,
    AmbiguousSource,
    IncompleteShell,
    UnknownEnvironment,
    MissingAdjacentTemperature,
    UnapprovedConstruction,
    UnsupportedSurface,
    UnfilledOpening,
    AreaMismatch,
}

public sealed class BoundaryOpeningSnapshot
{
    public string OpeningId { get; set; }
    public string SourceElementId { get; set; }
    public string LinkInstanceId { get; set; }
    public PlanarPolygon Cut { get; set; }
    public PlanarPolygon Filling { get; set; }
}

public sealed class BoundaryFillingArea
{
    public string OpeningId { get; set; }
    public double AreaM2 { get; set; }
    public double? ElevationM { get; set; }
}

public sealed class BoundaryAreaSnapshot
{
    public double GrossAreaM2 { get; set; }
    public double OpeningUnionAreaM2 { get; set; }
    public double OpaqueNetAreaM2 { get; set; }
    public double FillingAreaM2 { get; set; }
    public double UnfilledOpeningAreaM2 { get; set; }
    public List<BoundaryFillingArea> Fillings { get; set; } = new List<BoundaryFillingArea>();
}

/// <summary>Один физический участок оболочки; ZoneAId/ZoneBId разделяют геометрию и вклады сторон.</summary>
public sealed class PhysicalBoundarySnapshot
{
    public const int CurrentContractVersion = 1;

    public int ContractVersion { get; set; } = CurrentContractVersion;
    public string PhysicalBoundaryId { get; set; }
    public string ZoneAId { get; set; }
    public string ZoneBId { get; set; }
    public BoundaryEnvironment Environment { get; set; } = BoundaryEnvironment.Unknown;
    public ThermalRegime AdjacentRegime { get; set; } = ThermalRegime.Unknown;
    public double? AdjacentTemperatureC { get; set; }
    public BoundaryFaceKind FaceKind { get; set; }
    public double GrossAreaM2 { get; set; }
    public double OpeningUnionAreaM2 { get; set; }
    public double OpaqueNetAreaM2 { get; set; }
    public double FillingAreaM2 { get; set; }
    public double UnfilledOpeningAreaM2 { get; set; }
    public double NormalX { get; set; }
    public double NormalY { get; set; }
    public double NormalZ { get; set; }
    public double? AzimuthDegrees { get; set; }
    public string ConstructionTypeCode { get; set; }
    public string SourceElementId { get; set; }
    public string SourceDocumentKey { get; set; }
    public string LinkInstanceId { get; set; }
    public string PhaseId { get; set; }
    public string TransformRevision { get; set; }
    public string GeometryRevision { get; set; }
    public string ClassificationEvidence { get; set; }
    public BoundaryDiagnosticCode DiagnosticCode { get; set; }
    public string DiagnosticMessage { get; set; }
    public bool IsManuallyConfirmed { get; set; }
    public List<BoundaryOpeningSnapshot> Openings { get; set; } = new List<BoundaryOpeningSnapshot>();
    public GroundGeometryDraft GroundGeometry { get; set; }
    public List<BoundaryFillingArea> FillingAreas { get; set; } = new List<BoundaryFillingArea>();
    public double? MinElevationM { get; set; }
    public double? MaxElevationM { get; set; }
    public double? GroundElevationM { get; set; }

    public bool IsComplete => DiagnosticCode == BoundaryDiagnosticCode.None
                               && Environment != BoundaryEnvironment.Unknown
                               && Math.Abs(GrossAreaM2 - OpaqueNetAreaM2 - OpeningUnionAreaM2) <= 0.0001;
}

public static class PhysicalBoundaryIdentity
{
    public static string CreatePhysicalId(string sourceDocumentKey, string linkInstanceId, string sourceElementId,
        string faceKey, string zoneAId, string zoneBId)
    {
        var zones = new[] { zoneAId ?? "", zoneBId ?? "" }.OrderBy(value => value, StringComparer.Ordinal).ToArray();
        return "boundary:" + Hash(string.Join("|", new[]
        {
            sourceDocumentKey ?? "", linkInstanceId ?? "", sourceElementId ?? "", faceKey ?? "", zones[0], zones[1],
        }.Select(Escape)));
    }

    public static string CreateTransformRevision(TransformSnapshot transform)
    {
        if (transform == null)
            return "identity";
        return Hash(string.Join(";", transform.Values.Select(value => value.ToString("R", System.Globalization.CultureInfo.InvariantCulture))));
    }

    public static string CreateGeometryRevision(PhysicalBoundarySnapshot boundary)
    {
        var builder = new StringBuilder();
        Append(builder, boundary.GrossAreaM2);
        Append(builder, boundary.OpeningUnionAreaM2);
        Append(builder, boundary.OpaqueNetAreaM2);
        Append(builder, boundary.FillingAreaM2);
        Append(builder, boundary.NormalX);
        Append(builder, boundary.NormalY);
        Append(builder, boundary.NormalZ);
        builder.Append(boundary.SourceDocumentKey).Append('|').Append(boundary.LinkInstanceId).Append('|')
            .Append(boundary.SourceElementId).Append('|').Append(boundary.PhaseId).Append('|')
            .Append(boundary.TransformRevision).Append('|').Append(boundary.ZoneAId).Append('|').Append(boundary.ZoneBId);
        foreach (var opening in boundary.Openings.OrderBy(item => item.OpeningId, StringComparer.Ordinal))
        {
            builder.Append("|opening:").Append(opening.OpeningId);
            AppendPolygon(builder, opening.Cut);
            AppendPolygon(builder, opening.Filling);
        }
        builder.Append("|elevation:").Append(System.Text.Json.JsonSerializer.Serialize(new { boundary.MinElevationM, boundary.MaxElevationM, boundary.GroundElevationM, boundary.FillingAreas }));
        if (boundary.GroundGeometry != null)
            builder.Append("|ground:").Append(System.Text.Json.JsonSerializer.Serialize(boundary.GroundGeometry));
        return Hash(builder.ToString());
    }

    private static void AppendPolygon(StringBuilder builder, PlanarPolygon polygon)
    {
        foreach (var loop in polygon?.Loops ?? new List<PlanarLoop>())
        {
            builder.Append("|loop:").Append(loop.IsHole ? 'H' : 'O');
            foreach (var point in loop.Points)
            {
                Append(builder, point.X);
                Append(builder, point.Y);
            }
        }
    }

    private static void Append(StringBuilder builder, double value)
    {
        builder.Append('|').Append(value.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
    }

    private static string Escape(string value) => Uri.EscapeDataString(value ?? "");

    private static string Hash(string value)
    {
        using (var sha = SHA256.Create())
        {
            return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(value)).Select(item => item.ToString("x2")));
        }
    }
}

public sealed class TransformSnapshot
{
    public List<double> Values { get; set; } = new List<double>();
}
