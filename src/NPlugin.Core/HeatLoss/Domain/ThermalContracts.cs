using System;
using System.Collections.Generic;

namespace NPlugin.Core.HeatLoss.Domain;

public enum BoundaryEnvironment
{
    Unknown,
    OutdoorAir,
    AdjacentZone,
    Ground,
    SameZone,
}

public enum ThermalRegime
{
    Unknown,
    Heated,
    Unheated,
    ConditionallyHeated,
}

public enum ThermalZoneStatus
{
    RequiresReview,
    Ready,
    Excluded,
}

public enum ThermalCalculationMethod
{
    ReducedResistance,
    Elemental,
}

/// <summary>Тепловая зона с устойчивым идентификатором; геометрия и значения выражены в СИ.</summary>
public sealed class ThermalZone
{
    public const int CurrentContractVersion = 1;

    public int ContractVersion { get; set; } = CurrentContractVersion;
    public string ZoneId { get; set; }
    public string SourceUniqueId { get; set; }
    public string LinkInstanceId { get; set; }
    public string PhaseId { get; set; }
    public string LevelId { get; set; }
    public string LevelName { get; set; }
    public string Number { get; set; }
    public string Name { get; set; }
    public string Purpose { get; set; }
    public double FloorAreaM2 { get; set; }
    public double VolumeM3 { get; set; }
    public double VentilationM3PerHour { get; set; }
    public double? TemperatureC { get; set; }
    public ThermalRegime Regime { get; set; } = ThermalRegime.Unknown;
    public ThermalZoneStatus Status { get; set; } = ThermalZoneStatus.RequiresReview;
}

/// <summary>Один физический участок обмена зоны A со средой B.</summary>
public sealed class ThermalBoundary
{
    public const int CurrentContractVersion = 1;

    public int ContractVersion { get; set; } = CurrentContractVersion;
    public string BoundaryId { get; set; }
    public string ZoneId { get; set; }
    public string AdjacentZoneId { get; set; }
    public BoundaryEnvironment Environment { get; set; } = BoundaryEnvironment.Unknown;
    public ThermalRegime AdjacentRegime { get; set; } = ThermalRegime.Unknown;
    public double? AdjacentTemperatureC { get; set; }
    public string ConstructionTypeCode { get; set; }
    public string ThermalPropertySetId { get; set; }
    public double? ResistanceM2KW { get; set; }
    public double AreaM2 { get; set; }
    public ThermalCalculationMethod CalculationMethod { get; set; } = ThermalCalculationMethod.ReducedResistance;
    public double LinearPsiWPerMK { get; set; }
    public double LinearLengthM { get; set; }
    public double PointChiWPerK { get; set; }
    public double PointCount { get; set; }
    public double? AzimuthDegrees { get; set; }
    public string SourceElementId { get; set; }
    public string LinkInstanceId { get; set; }
    public string PhaseId { get; set; }
    public bool IsManuallyConfirmed { get; set; }
    public string ConfirmationReason { get; set; }
}

public sealed class ThermalPropertySet
{
    public string PropertySetId { get; set; }
    public string ConstructionTypeKey { get; set; }
    public double? ResistanceM2KW { get; set; }
    public string Source { get; set; }
    public string Revision { get; set; }
    public bool IsConfirmed { get; set; }
}

public sealed class HeatingDesignInput
{
    public const int CurrentContractVersion = 1;

    public int ContractVersion { get; set; } = CurrentContractVersion;
    public string NormativeProfile { get; set; } = "SP60.13330.2020+SP50.13330.2024+SP131.13330.2025";
    public string ClimateSource { get; set; }
    public string ClimateRevision { get; set; }
    public double? OutdoorTemperatureC { get; set; }
    public string GeometryRevision { get; set; }
    public bool ExternalGroundCalculation { get; set; }
    public List<ThermalZone> Zones { get; set; } = new List<ThermalZone>();
    public List<ThermalBoundary> Boundaries { get; set; } = new List<ThermalBoundary>();
    public List<ThermalPropertySet> Properties { get; set; } = new List<ThermalPropertySet>();
}

public enum HeatingDesignZoneStatus
{
    RequiresReview,
    Verified,
    Excluded,
    Blocked,
}

public sealed class HeatingDesignProblem
{
    public string Code { get; set; }
    public string ZoneId { get; set; }
    public string BoundaryId { get; set; }
    public string Message { get; set; }
    public string Source { get; set; }
    public string Revision { get; set; }
    public bool IsBlocking { get; set; } = true;
}

public sealed class HeatingDesignBoundaryResult
{
    public string BoundaryId { get; set; }
    public string ZoneId { get; set; }
    public string AdjacentZoneId { get; set; }
    public BoundaryEnvironment Environment { get; set; }
    public double AreaM2 { get; set; }
    public double? ResistanceM2KW { get; set; }
    public double? TemperatureDifferenceK { get; set; }
    public double? HeatFlowW { get; set; }
    public string Formula { get; set; }
    public string SourceElementId { get; set; }
    public string ThermalSource { get; set; }
    public string ThermalRevision { get; set; }
    public bool IsVerified { get; set; }
}

public sealed class HeatingDesignZoneResult
{
    public string ZoneId { get; set; }
    public string Number { get; set; }
    public HeatingDesignZoneStatus Status { get; set; }
    public double? TransmissionW { get; set; }
}

public sealed class HeatingDesignResult
{
    public int InputContractVersion { get; set; }
    public string InputRevision { get; set; }
    public string GeometryRevision { get; set; }
    public string NormativeProfile { get; set; }
    public string Sp60Revision { get; set; }
    public string Sp50Revision { get; set; }
    public bool IsVerified { get; set; }
    public Dictionary<string, double> TransmissionByZoneW { get; set; } = new Dictionary<string, double>();
    public List<HeatingDesignZoneResult> ZoneResults { get; set; } = new List<HeatingDesignZoneResult>();
    public List<HeatingDesignBoundaryResult> Boundaries { get; set; } = new List<HeatingDesignBoundaryResult>();
    public List<HeatingDesignProblem> Problems { get; set; } = new List<HeatingDesignProblem>();
    public List<string> Errors { get; set; } = new List<string>();
    public List<string> Warnings { get; set; } = new List<string>();
}
