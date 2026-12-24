using System;
using System.Collections.Generic;

namespace NPlugin.Core.HeatLoss.Domain;

public enum GroundConstructionKind
{
    Floor,
    Wall,
}

public enum GroundJunctionKind
{
    GroundLevel,
    FloorWall,
}

public enum GroundElevationSourceKind
{
    TopographyOrToposolid,
    ConfirmedPlane,
}

public sealed class GroundZoneArea
{
    public int Zone { get; set; }
    public double AreaM2 { get; set; }
}

public sealed class GroundLinearJunction
{
    public string JunctionId { get; set; }
    public GroundJunctionKind Kind { get; set; }
    public double? PsiWPerMK { get; set; }
    public double LengthM { get; set; }
    public string Source { get; set; }
    public string Revision { get; set; }
    public bool IsConfirmed { get; set; }
}

public sealed class GroundConstructionInput
{
    public string BoundaryId { get; set; }
    public string ZoneId { get; set; }
    public GroundConstructionKind Kind { get; set; }
    public bool IsAutomaticGeometry { get; set; }
    public bool IsGeometryConfirmed { get; set; }
    public bool IsConstructionConfirmed { get; set; }
    public string JunctionNotApplicableReason { get; set; }
    public string GeometrySource { get; set; }
    public List<GroundZoneArea> Zones { get; set; } = new List<GroundZoneArea>();
    public double? SoilConductivityWPerMK { get; set; }
    public string SoilSource { get; set; }
    public string SoilRevision { get; set; }
    public bool IsSoilConfirmed { get; set; }
    public double InsulationThicknessM { get; set; }
    public double? InsulationConductivityWPerMK { get; set; }
    public string InsulationSource { get; set; }
    public string InsulationRevision { get; set; }
    public bool IsInsulationConfirmed { get; set; }
    public List<GroundLinearJunction> Junctions { get; set; } = new List<GroundLinearJunction>();
    public double? TemperatureDeltaK { get; set; }
}

public sealed class GroundProblem
{
    public string Code { get; set; }
    public string ZoneId { get; set; }
    public string BoundaryId { get; set; }
    public string Message { get; set; }
}

public sealed class GroundZoneCalculation
{
    public int Zone { get; set; }
    public double AreaM2 { get; set; }
    public double BaseResistanceM2KW { get; set; }
    public double SoilCorrectionFactor { get; set; }
    public double InsulationResistanceM2KW { get; set; }
    public double ResistanceM2KW { get; set; }
    public double ConductanceWPerK { get; set; }
}

public sealed class GroundJunctionCalculation
{
    public string JunctionId { get; set; }
    public GroundJunctionKind Kind { get; set; }
    public double? PsiWPerMK { get; set; }
    public double LengthM { get; set; }
    public double? ConductanceWPerK { get; set; }
    public bool IsIncluded { get; set; }
    public string Source { get; set; }
    public string Revision { get; set; }
    public string ExclusionReason { get; set; }
}

public sealed class GroundConstructionResult
{
    public string BoundaryId { get; set; }
    public string ZoneId { get; set; }
    public string Method { get; set; } = "SP50.13330.2024:G.7";
    public string Formula { get; set; }
    public string BaseResistanceTable { get; set; }
    public double AreaM2 { get; set; }
    public double ConductanceWPerK { get; set; }
    public double? ReducedResistanceM2KW { get; set; }
    public double? HeatFlowW { get; set; }
    public double SoilConductivityWPerMK { get; set; }
    public string SoilSource { get; set; }
    public string SoilRevision { get; set; }
    public double InsulationThicknessM { get; set; }
    public double? InsulationConductivityWPerMK { get; set; }
    public double InsulationResistanceM2KW { get; set; }
    public string InsulationSource { get; set; }
    public string InsulationRevision { get; set; }
    public bool IsVerified { get; set; }
    public List<GroundZoneCalculation> Zones { get; set; } = new List<GroundZoneCalculation>();
    public List<GroundJunctionCalculation> Junctions { get; set; } = new List<GroundJunctionCalculation>();
    public List<GroundProblem> Problems { get; set; } = new List<GroundProblem>();
}

public sealed class GroundAssemblyResult
{
    public string Method { get; set; } = "SP50.13330.2024:G.7";
    public double AreaM2 { get; set; }
    public double ConductanceWPerK { get; set; }
    public double? ReducedResistanceM2KW { get; set; }
    public double? HeatFlowW { get; set; }
    public bool IsVerified { get; set; }
    public List<GroundConstructionResult> Constructions { get; set; } = new List<GroundConstructionResult>();
    public List<GroundProblem> Problems { get; set; } = new List<GroundProblem>();
}

public sealed class GroundFloorSurface
{
    public string FloorId { get; set; }
    public string ZoneId { get; set; }
    public PlanarPolygon Footprint { get; set; }
}

public sealed class GroundFloorLayoutInput
{
    public string BuildingId { get; set; }
    public string GeometryRevision { get; set; }
    public PlanarPolygon BuildingExterior { get; set; }
    public double AverageBuriedWallHeightM { get; set; }
    public double IntegrationToleranceM2 { get; set; } = 0.0001;
    public List<GroundFloorSurface> Floors { get; set; } = new List<GroundFloorSurface>();
}

public sealed class GroundFloorAreaResult
{
    public string FloorId { get; set; }
    public string ZoneId { get; set; }
    public double FloorAreaM2 { get; set; }
    public double InsideBuildingAreaM2 { get; set; }
    public double AverageBuriedWallHeightM { get; set; }
    public double AreaToleranceM2 { get; set; }
    public List<GroundZoneArea> Zones { get; set; } = new List<GroundZoneArea>();
    public List<GroundProblem> Problems { get; set; } = new List<GroundProblem>();
}

public sealed class GroundFloorLayoutResult
{
    public string BuildingId { get; set; }
    public string GeometryRevision { get; set; }
    public string GeometryMethod { get; set; } = "EuclideanDistanceToBuildingExteriorV1";
    public double ExteriorPerimeterM { get; set; }
    public double AverageBuriedWallHeightM { get; set; }
    public bool IsVerified { get; set; }
    public List<GroundFloorAreaResult> Floors { get; set; } = new List<GroundFloorAreaResult>();
    public List<GroundProblem> Problems { get; set; } = new List<GroundProblem>();
}

public sealed class GroundElevationPoint
{
    public GroundElevationPoint() { }

    public GroundElevationPoint(double chainageM, double elevationM)
    {
        ChainageM = chainageM;
        ElevationM = elevationM;
    }

    public double ChainageM { get; set; }
    public double ElevationM { get; set; }
}

public sealed class GroundElevationProfile
{
    public GroundElevationSourceKind SourceKind { get; set; }
    public string Source { get; set; }
    public string Revision { get; set; }
    public bool IsConfirmed { get; set; }
    public List<GroundElevationPoint> Points { get; set; } = new List<GroundElevationPoint>();
}

public sealed class GroundWallGeometryInput
{
    public string WallId { get; set; }
    public string ZoneId { get; set; }
    public double LengthM { get; set; }
    public double BottomElevationM { get; set; }
    public double TopElevationM { get; set; }
    public GroundElevationProfile GroundProfile { get; set; }
}

public sealed class GroundWallFragment
{
    public string WallId { get; set; }
    public BoundaryEnvironment Environment { get; set; }
    public int? GroundZone { get; set; }
    public double FromChainageM { get; set; }
    public double ToChainageM { get; set; }
    public double BottomAtStartM { get; set; }
    public double TopAtStartM { get; set; }
    public double BottomAtEndM { get; set; }
    public double TopAtEndM { get; set; }
    public double AreaM2 { get; set; }
}

public sealed class GroundWallGeometryResult
{
    public string WallId { get; set; }
    public string ZoneId { get; set; }
    public string GeometryMethod { get; set; } = "LocalGroundProfileVerticalStripsV1";
    public double TotalAreaM2 { get; set; }
    public double OutdoorAirAreaM2 { get; set; }
    public double GroundAreaM2 { get; set; }
    public bool IsVerified { get; set; }
    public List<GroundZoneArea> Zones { get; set; } = new List<GroundZoneArea>();
    public List<GroundWallFragment> Fragments { get; set; } = new List<GroundWallFragment>();
    public List<GroundProblem> Problems { get; set; } = new List<GroundProblem>();
}

/// <summary>Геометрические исходные данные, снятые с физического участка в координатах хоста.</summary>
public sealed class GroundGeometryDraft
{
    public string Source { get; set; }
    public List<GroundZoneArea> Zones { get; set; } = new List<GroundZoneArea>();
    public PlanarPolygon FloorFootprint { get; set; }
    public PlanarPolygon SlabOutline { get; set; }
    public double? BuriedDepthM { get; set; }
    public double? InsulationThicknessM { get; set; }
    public double? InsulationConductivityWPerMK { get; set; }
    public string InsulationSource { get; set; }
}