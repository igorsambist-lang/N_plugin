using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace NPlugin.Core.HeatLoss.Domain;

public sealed class PlanarPoint
{
    public PlanarPoint() { }

    public PlanarPoint(double x, double y)
    {
        X = x;
        Y = y;
    }

    public double X { get; set; }
    public double Y { get; set; }
}

public sealed class PlanarLoop
{
    public List<PlanarPoint> Points { get; set; } = new List<PlanarPoint>();
    public bool IsHole { get; set; }
}

public sealed class PlanarPolygon
{
    public List<PlanarLoop> Loops { get; set; } = new List<PlanarLoop>();
}

public static class SpatialElementKey
{
    public static string Create(string documentKey, string linkInstanceId, string uniqueId, string phaseId)
    {
        return string.Join("|", new[] { documentKey, linkInstanceId, uniqueId, phaseId }
            .Select(value => Uri.EscapeDataString(value ?? "")));
    }
}

/// <summary>Снимок Room/Space в координатах хоста; длины, площади и объёмы выражены в СИ.</summary>
public sealed class SpatialElementSnapshot
{
    public string Key { get; set; }
    public string UniqueId { get; set; }
    public string DocumentKey { get; set; }
    public string LinkInstanceId { get; set; }
    public string PhaseId { get; set; }
    public string PhaseName { get; set; }
    public string LevelId { get; set; }
    public string LevelName { get; set; }
    public double LevelElevation { get; set; }
    public double ZMin { get; set; }
    public double ZMax { get; set; }
    public double Area { get; set; }
    public double Volume { get; set; }
    public bool IsPlaced { get; set; }
    public bool HasVolume { get; set; }
    public string Number { get; set; }
    public string Name { get; set; }
    public PlanarPolygon Boundary { get; set; } = new PlanarPolygon();
    public PlanarPoint Location { get; set; }
    public string HostLevelId { get; set; }
    public string HostLevelName { get; set; }
    public string HostPhaseId { get; set; }
    public string HostPhaseName { get; set; }
    public string GeometryHash { get; set; }

    public string DisplayName => "№" + (Number ?? "?") + " «" + (Name ?? "") + "»";
}

public sealed class SpaceBindingRecord
{
    public string RoomKey { get; set; }
    public string SpaceKey { get; set; }
    public string RoomId { get; set; }
    public string SpaceId { get; set; }
    public string LinkInstanceId { get; set; }
    public string PhaseId { get; set; }
    public bool IsManual { get; set; }
    public string RoomGeometryHash { get; set; }
    public string SpaceGeometryHash { get; set; }
    public string ConfirmedBy { get; set; }
    public string ConfirmedAtUtc { get; set; }
}

public enum SpacePreparationOperationKind
{
    CreateSpace,
    UpdateIdentity,
}

public sealed class SpacePreparationOperation
{
    public string OperationId { get; set; }
    public SpacePreparationOperationKind Kind { get; set; }
    public string RoomKey { get; set; }
    public string SpaceKey { get; set; }
    public string RoomId { get; set; }
    public string SpaceId { get; set; }
    public string RoomNumber { get; set; }
    public string RoomName { get; set; }
    public string SpaceNumber { get; set; }
    public string SpaceName { get; set; }
    public string HostLevelId { get; set; }
    public string LevelName { get; set; }
    public string HostPhaseId { get; set; }
    public string PhaseName { get; set; }
    public double LocationX { get; set; }
    public double LocationY { get; set; }
    public string ExpectedSpaceNumber { get; set; }
    public string ExpectedSpaceName { get; set; }
}

public enum SpacePreparationDiagnosticCode
{
    UnplacedRoom,
    RoomWithoutBoundary,
    RoomWithoutVolume,
    MissingSpace,
    MissingHostLevel,
    MissingHostPhase,
    UnplacedSpace,
    SpaceWithoutBoundary,
    SpaceWithoutVolume,
    SpaceWithoutRoom,
    AmbiguousMatch,
    InsufficientOverlap,
    PhaseMismatch,
    VerticalMismatch,
    StaleManualBinding,
}

public sealed class SpacePreparationDiagnostic
{
    public SpacePreparationDiagnosticCode Code { get; set; }
    public string RoomKey { get; set; }
    public string SpaceKey { get; set; }
    public string RoomLabel { get; set; }
    public string SpaceLabel { get; set; }
    public string LevelName { get; set; }
    public string Details { get; set; }
}

public sealed class SpacePreparationMatch
{
    public string RoomKey { get; set; }
    public string SpaceKey { get; set; }
    public bool IsManual { get; set; }
}

public sealed class SpacePreparationPlan
{
    public const int CurrentContractVersion = 1;

    public int ContractVersion { get; set; } = CurrentContractVersion;
    public List<SpatialElementSnapshot> Rooms { get; set; } = new List<SpatialElementSnapshot>();
    public List<SpatialElementSnapshot> Spaces { get; set; } = new List<SpatialElementSnapshot>();
    public List<SpacePreparationMatch> Matches { get; set; } = new List<SpacePreparationMatch>();
    public List<SpacePreparationOperation> Operations { get; set; } = new List<SpacePreparationOperation>();
    public List<SpacePreparationDiagnostic> Diagnostics { get; set; } = new List<SpacePreparationDiagnostic>();
    public List<SpaceBindingRecord> Bindings { get; set; } = new List<SpaceBindingRecord>();
}

public static class SpatialElementFingerprint
{
    public static string Compute(SpatialElementSnapshot element)
    {
        var builder = new StringBuilder();
        Append(builder, element.ZMin);
        Append(builder, element.ZMax);
        Append(builder, element.Area);
        Append(builder, element.Volume);
        builder.Append(element.PhaseId).Append('|').Append(element.PhaseName).Append('|');
        foreach (var loop in element.Boundary?.Loops ?? new List<PlanarLoop>())
        {
            builder.Append(loop.IsHole ? 'H' : 'O').Append(':');
            foreach (var point in loop.Points)
            {
                Append(builder, point.X);
                Append(builder, point.Y);
            }
        }

        using (var sha = SHA256.Create())
        {
            return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(builder.ToString())));
        }
    }

    public static void Refresh(SpatialElementSnapshot element)
    {
        if (element != null)
            element.GeometryHash = Compute(element);
    }

    private static void Append(StringBuilder builder, double value)
    {
        builder.Append(value.ToString("R", CultureInfo.InvariantCulture)).Append(';');
    }
}
