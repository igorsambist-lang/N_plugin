using System;
using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.HeatLoss.Domain;

namespace NPlugin.Core.HeatLoss.Reporting;

public enum HeatLossReportStatus
{
    Preliminary,
    Verified,
    Cancelled,
    Stale,
}

public sealed class HeatLossReportSnapshot
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string ReportId { get; set; }
    public DateTime CreatedUtc { get; set; }
    public HeatLossReportStatus Status { get; set; } = HeatLossReportStatus.Preliminary;
    public string PreliminaryReason { get; set; }
    public string InputRevision { get; set; }
    public string GeometryRevision { get; set; }
    public string NormativeProfile { get; set; }
    public string ClimateSource { get; set; }
    public string ClimateRevision { get; set; }
    public string DocumentUniqueId { get; set; }
    public string ModelRevision { get; set; }
    public string ProfileRevision { get; set; }
    public double? OutdoorTemperatureC { get; set; }
    public double? DeltaThresholdK { get; set; }
    public HeatLossBuildingReport Building { get; set; } = new HeatLossBuildingReport();
    public List<HeatLossZoneReport> Zones { get; set; } = new List<HeatLossZoneReport>();
    public List<PhysicalBoundarySnapshot> PhysicalBoundaries { get; set; } = new List<PhysicalBoundarySnapshot>();
    public List<HeatLossBoundaryReport> Boundaries { get; set; } = new List<HeatLossBoundaryReport>();
    public List<HeatLossAirReport> AirFlows { get; set; } = new List<HeatLossAirReport>();
    public List<HeatLossThermalTypeReport> ThermalTypes { get; set; } = new List<HeatLossThermalTypeReport>();
    public List<HeatLossIssueReport> Issues { get; set; } = new List<HeatLossIssueReport>();
    public List<HeatLossInputReport> Inputs { get; set; } = new List<HeatLossInputReport>();
}

public sealed class HeatLossBuildingReport
{
    public int ZonesTotal { get; set; }
    public int ZonesVerified { get; set; }
    public int ZonesExcluded { get; set; }
    public int BoundariesTotal { get; set; }
    public int BoundariesVerified { get; set; }
    public int UnresolvedIssues { get; set; }
    public double? TransmissionW { get; set; }
    public double? VentilationW { get; set; }
    public double? InfiltrationW { get; set; }
    public double? MaterialsW { get; set; }
    public double? GainsW { get; set; }
    public double? LocalHeatingW { get; set; }
    public double? VentilationSystemW { get; set; }
    public double? TotalDesignLoadW { get; set; }
}

public sealed class HeatLossZoneReport
{
    public string ZoneId { get; set; }
    public string SourceUniqueId { get; set; }
    public string Number { get; set; }
    public string Name { get; set; }
    public string LevelName { get; set; }
    public string Status { get; set; }
    public double? FloorAreaM2 { get; set; }
    public double? VolumeM3 { get; set; }
    public double? TemperatureC { get; set; }
    public double VentilationM3PerHour { get; set; }
    public double? TransmissionW { get; set; }
    public double? VentilationW { get; set; }
    public double? InfiltrationW { get; set; }
    public double? MaterialsW { get; set; }
    public double? GainsW { get; set; }
    public double? LocalHeatingW { get; set; }
    public double? VentilationSystemW { get; set; }
    public double? TotalDesignLoadW { get; set; }
    public string SourceFingerprint { get; set; }
}

public sealed class HeatLossBoundaryReport
{
    public string BoundaryId { get; set; }
    public string ZoneId { get; set; }
    public string AdjacentZoneId { get; set; }
    public string SourceElementId { get; set; }
    public string LinkInstanceId { get; set; }
    public string TypeCode { get; set; }
    public string FamilyType { get; set; }
    public string Environment { get; set; }
    public string AdjacentRegime { get; set; }
    public double? GrossAreaM2 { get; set; }
    public double? NetAreaM2 { get; set; }
    public double? ResistanceM2KW { get; set; }
    public double? TemperatureDifferenceK { get; set; }
    public double? HeatFlowW { get; set; }
    public string Formula { get; set; }
    public string ThermalSource { get; set; }
    public string ThermalRevision { get; set; }
    public string Status { get; set; }
}

public sealed class HeatLossAirReport
{
    public string FlowId { get; set; }
    public string ZoneId { get; set; }
    public string Kind { get; set; }
    public double? FlowM3PerHour { get; set; }
    public double? HeatFlowW { get; set; }
    public string Source { get; set; }
    public string Revision { get; set; }
    public string Formula { get; set; }
    public string Reason { get; set; }
}

public sealed class HeatLossThermalTypeReport
{
    public string TypeCode { get; set; }
    public double? ResistanceM2KW { get; set; }
    public double? PositionCoefficient { get; set; }
    public string DoorAllowanceKey { get; set; }
    public string Source { get; set; }
    public string Revision { get; set; }
    public bool IsConfirmed { get; set; }
}

public sealed class HeatLossIssueReport
{
    public string IssueId { get; set; }
    public string Code { get; set; }
    public string ZoneId { get; set; }
    public string BoundaryId { get; set; }
    public string ElementId { get; set; }
    public string Message { get; set; }
    public bool IsResolved { get; set; }
    public bool IsBlocking { get; set; }
}

public sealed class HeatLossInputReport
{
    public string Key { get; set; }
    public string Value { get; set; }
    public string Unit { get; set; }
    public string Source { get; set; }
    public string Revision { get; set; }
    public bool IsConfirmed { get; set; }
}

public sealed class HeatLossReportMetadata
{
    public string NormativeProfile { get; set; } = "SP60.13330.2020+SP50.13330.2024+SP131.13330.2025";
    public string ClimateSource { get; set; }
    public string ClimateRevision { get; set; }
    public double? OutdoorTemperatureC { get; set; }
    public double? DeltaThresholdK { get; set; }
    public string DocumentUniqueId { get; set; }
    public string ModelRevision { get; set; }
    public string ProfileRevision { get; set; }
    public List<HeatLossThermalTypeReport> ThermalTypes { get; set; } = new List<HeatLossThermalTypeReport>();
}

public static class HeatLossReportTotals
{
    public static double? Sum(IEnumerable<double?> values)
    {
        var items = values?.ToList() ?? new List<double?>();
        if (items.Count == 0 || items.Any(value => !value.HasValue))
            return null;
        return items.Sum(value => value.Value);
    }
}
