using System;
using System.Collections.Generic;

namespace NPlugin.Core.HeatLoss.Domain;

public enum ClimateScenario
{
    Unknown,
    DesignHeating,
    AverageHeatingPeriod,
}

public enum AirZoneStatus
{
    RequiresReview,
    Ready,
    Excluded,
}

public enum AirFlowKind
{
    Unknown,
    MechanicalOutdoorSupply,
    NaturalOutdoorSupply,
    TransferAir,
    RecirculatedAir,
    MechanicalExhaust,
    NaturalExhaust,
}

public enum AirHeatingMode
{
    Unknown,
    NotApplicable,
    LocalHeating,
    SupplySystem,
}

public enum InfiltrationBalanceMode
{
    Unknown,
    Independent,
    MakeUpAir,
}

public enum HeatComponentKind
{
    Unknown,
    Materials,
    RegularGains,
}

public enum AirCalculationStatus
{
    NotCalculated,
    Calculated,
    Zero,
    NotApplicable,
    IncludedInVentilation,
    BalanceLimited,
    Excluded,
    Blocked,
}

public enum AirProblemSeverity
{
    Warning,
    Error,
}

public abstract class ConfirmedAirInput
{
    public string Source { get; set; }
    public string Revision { get; set; }
    public bool IsConfirmed { get; set; }
}

public sealed class ClimateSelection
{
    public string LocationId { get; set; }
    public string City { get; set; }
    public string Region { get; set; }
    public ClimateScenario Scenario { get; set; }
    public string NormativeRevision { get; set; } = CurrentNormativeRevision;
    public bool IsConfirmed { get; set; }
    public double? ManualOutdoorTemperatureC { get; set; }
    public double? ManualWindSpeedMPerSecond { get; set; }
    public string OverrideSource { get; set; }
    public string OverrideReason { get; set; }
    public bool IsOverrideConfirmed { get; set; }

    public const string CurrentNormativeRevision = "SP131.13330.2025";
}

public sealed class ResolvedClimateProfile
{
    public string LocationId { get; set; }
    public string City { get; set; }
    public string Region { get; set; }
    public ClimateScenario Scenario { get; set; }
    public string NormativeRevision { get; set; }
    public string Source { get; set; }
    public double? OutdoorTemperatureC { get; set; }
    public double? WindSpeedMPerSecond { get; set; }
    public bool IsManualOverride { get; set; }
    public string OverrideReason { get; set; }
}

public sealed class AirPropertiesInput : ConfirmedAirInput
{
    public double? DensityKgPerM3 { get; set; }
    public double? HeatCapacityKJPerKgK { get; set; }
}

public sealed class TemperatureTemplateInput : ConfirmedAirInput
{
    public string TemplateId { get; set; }
    public string PurposeKey { get; set; }
    public ClimateScenario Scenario { get; set; }
    public double? TemperatureC { get; set; }
}

public sealed class AirFlowInput : ConfirmedAirInput
{
    public string FlowId { get; set; }
    public AirFlowKind Kind { get; set; }
    public double? VolumeFlowM3PerHour { get; set; }
    public AirHeatingMode HeatingMode { get; set; }
    public double? SupplyTemperatureC { get; set; }
    public string SystemId { get; set; }
}

public sealed class InfiltrationPathInput : ConfirmedAirInput
{
    public string PathId { get; set; }
    public string SharedSupplyFlowId { get; set; }
    public double? ManualVolumeFlowM3PerHour { get; set; }
    public double? AreaM2 { get; set; }
    public double? AirPermeabilityKgPerM2Hour { get; set; }
    public double? BuildingHeightM { get; set; }
    public double? OpeningHeightM { get; set; }
    public double? WindSpeedMPerSecond { get; set; }
    public double? WindwardCoefficient { get; set; }
    public double? LeewardCoefficient { get; set; }
    public double? WindPressureCoefficient { get; set; }
    public double? CounterflowHeatFactor { get; set; }
}

public sealed class ZoneHeatComponentInput : ConfirmedAirInput
{
    public string ComponentId { get; set; }
    public HeatComponentKind Kind { get; set; }
    public bool IsApplicable { get; set; } = true;
    public double? HeatFlowW { get; set; }
    public string NotApplicableReason { get; set; }
}

/// <summary>Численные расходы Space: фактические, заданные и необходимый наружный расход не смешиваются.</summary>
public sealed class ModelAirflowSnapshot
{
    public double? ActualSupplyM3PerHour { get; set; }
    public double? ActualExhaustM3PerHour { get; set; }
    public double? ActualReturnM3PerHour { get; set; }
    public double? SpecifiedSupplyM3PerHour { get; set; }
    public double? SpecifiedExhaustM3PerHour { get; set; }
    public double? SpecifiedReturnM3PerHour { get; set; }
    public double? RequiredOutdoorM3PerHour { get; set; }
    public double? Supply => Positive(ActualSupplyM3PerHour) ?? Positive(SpecifiedSupplyM3PerHour);
    public double? Exhaust => Positive(ActualExhaustM3PerHour) ?? Positive(SpecifiedExhaustM3PerHour);
    public bool HasModelAirflow => Supply.HasValue || Exhaust.HasValue || Positive(RequiredOutdoorM3PerHour).HasValue;
    private static double? Positive(double? value) => value.HasValue && value.Value > 0 && !double.IsInfinity(value.Value) ? value : null;
}
public sealed class AirZoneInput
{
    public string ZoneId { get; set; }
    public string PurposeKey { get; set; }
    public AirZoneStatus Status { get; set; }
    public double? TemperatureC { get; set; }
    public string TemperatureTemplateId { get; set; }
    public string TemperatureSource { get; set; }
    public string TemperatureRevision { get; set; }
    public string TemperatureReason { get; set; }
    public bool IsTemperatureConfirmed { get; set; }
    public string HeatingSystemId { get; set; }
    public double? TransmissionW { get; set; }
    public bool IsVentilationApplicable { get; set; }
    public string VentilationNotApplicableReason { get; set; }
    public bool IsInfiltrationApplicable { get; set; }
    public string InfiltrationNotApplicableReason { get; set; }
    public InfiltrationBalanceMode InfiltrationBalanceMode { get; set; }
    public ModelAirflowSnapshot ModelAirflow { get; set; }
    public List<AirFlowInput> Flows { get; set; } = new List<AirFlowInput>();
    public List<InfiltrationPathInput> InfiltrationPaths { get; set; } = new List<InfiltrationPathInput>();
    public List<ZoneHeatComponentInput> HeatComponents { get; set; } = new List<ZoneHeatComponentInput>();
}

public sealed class AirBalanceInput
{
    public const int CurrentContractVersion = 1;

    public int ContractVersion { get; set; } = CurrentContractVersion;
    public string NormativeProfile { get; set; } = "SP60.13330.2020+SP131.13330.2025";
    public string Sp60Revision { get; set; } = "СП 60.13330.2020, изменения №1–6";
    public string GeometryRevision { get; set; }
    public ClimateSelection Climate { get; set; }
    public AirPropertiesInput AirProperties { get; set; }
    public List<TemperatureTemplateInput> TemperatureTemplates { get; set; } = new List<TemperatureTemplateInput>();
    public List<AirZoneInput> Zones { get; set; } = new List<AirZoneInput>();
}

public sealed class AirBalanceProblem
{
    public string Code { get; set; }
    public string ZoneId { get; set; }
    public string ComponentId { get; set; }
    public string Message { get; set; }
    public AirProblemSeverity Severity { get; set; } = AirProblemSeverity.Error;
}

public sealed class AirFlowResult
{
    public string FlowId { get; set; }
    public AirFlowKind Kind { get; set; }
    public AirCalculationStatus Status { get; set; }
    public double? VolumeFlowM3PerHour { get; set; }
    public double? VentilationHeatW { get; set; }
    public double? LocalHeatingW { get; set; }
    public double? SystemHeatingW { get; set; }
    public string SystemId { get; set; }
    public string Formula { get; set; }
    public string Reason { get; set; }
}

public sealed class InfiltrationPathResult
{
    public string PathId { get; set; }
    public AirCalculationStatus Status { get; set; }
    public string SharedSupplyFlowId { get; set; }
    public double? VolumeFlowM3PerHour { get; set; }
    public double? MassFlowKgPerHour { get; set; }
    public double? PressureDifferencePa { get; set; }
    public double? HeatFlowW { get; set; }
    public string Formula { get; set; }
    public string Reason { get; set; }
}

public sealed class AirZoneResult
{
    public string ZoneId { get; set; }
    public AirCalculationStatus Status { get; set; }
    public double? TemperatureC { get; set; }
    public double? TransmissionW { get; set; }
    public double? VentilationW { get; set; }
    public double? LocalVentilationW { get; set; }
    public double? InfiltrationW { get; set; }
    public double? MaterialsW { get; set; }
    public double? RegularGainsW { get; set; }
    public double? LocalHeatingW { get; set; }
    public double? VentilationSystemW { get; set; }
    public double? TotalDesignLoadW { get; set; }
    public AirCalculationStatus VentilationStatus { get; set; }
    public AirCalculationStatus InfiltrationStatus { get; set; }
    public AirCalculationStatus MaterialsStatus { get; set; }
    public AirCalculationStatus RegularGainsStatus { get; set; }
    public string VentilationReason { get; set; }
    public string InfiltrationReason { get; set; }
    public string MaterialsReason { get; set; }
    public string RegularGainsReason { get; set; }
    public List<AirFlowResult> Flows { get; set; } = new List<AirFlowResult>();
    public List<InfiltrationPathResult> InfiltrationPaths { get; set; } = new List<InfiltrationPathResult>();
}

public sealed class AirSystemResult
{
    public string SystemId { get; set; }
    public AirHeatingMode SystemKind { get; set; }
    public double HeatFlowW { get; set; }
    public List<string> ZoneIds { get; set; } = new List<string>();
}

public sealed class AirBuildingResult
{
    public double? TransmissionW { get; set; }
    public double? VentilationW { get; set; }
    public double? InfiltrationW { get; set; }
    public double? MaterialsW { get; set; }
    public double? RegularGainsW { get; set; }
    public double? LocalHeatingW { get; set; }
    public double? VentilationSystemW { get; set; }
    public double? TotalDesignLoadW { get; set; }
}

public sealed class AirBalanceResult
{
    public int InputContractVersion { get; set; }
    public string InputRevision { get; set; }
    public string GeometryRevision { get; set; }
    public string NormativeProfile { get; set; }
    public string Sp60Revision { get; set; }
    public bool IsVerified { get; set; }
    public ResolvedClimateProfile Climate { get; set; }
    public List<AirZoneResult> Zones { get; set; } = new List<AirZoneResult>();
    public List<AirSystemResult> Systems { get; set; } = new List<AirSystemResult>();
    public AirBuildingResult Building { get; set; } = new AirBuildingResult();
    public List<AirBalanceProblem> Problems { get; set; } = new List<AirBalanceProblem>();
}
