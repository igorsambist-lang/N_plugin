using System;
using System.Collections.Generic;
using NPlugin.Core.Coordination;

namespace NPlugin.Core.ClashAnalysis;

public sealed class RevitTopologySidecar
{
    public string SchemaVersion { get; set; } = "1.0";
    public string ProjectId { get; set; } = "";
    public string SourceRunId { get; set; } = "";
    public string SourceRevision { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public string HostDocumentPath { get; set; } = "";
    public List<RevitTopologyRecord> Elements { get; set; } = new List<RevitTopologyRecord>();
    public List<string> Warnings { get; set; } = new List<string>();
}

public sealed class RevitTopologyRecord
{
    public string ModelId { get; set; } = "";
    public string ModelName { get; set; } = "";
    public List<string> LinkInstancePath { get; set; } = new List<string>();
    public string UniqueId { get; set; } = "";
    public long? ElementId { get; set; }
    public string ResolutionQuality { get; set; } = "Unresolved";
    public string SourceDocumentPath { get; set; } = "";
    public DateTime? SourceWriteTimeUtc { get; set; }
    public long? SourceFileLength { get; set; }
    public string SourceFileSha256 { get; set; } = "";
    public bool? IsPinned { get; set; }
    public bool? IsHosted { get; set; }
    public bool? IsGravityFlow { get; set; }
    public double? Slope { get; set; }
    public double? NominalDiameterMillimeters { get; set; }
    public string NominalDiameterSource { get; set; } = "";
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
    public string SystemName { get; set; } = "";
    public bool IsStraightSegment { get; set; }
    public ClashPointMillimeters SegmentStart { get; set; }
    public ClashPointMillimeters SegmentEnd { get; set; }
    public bool? EndpointsAllowTranslation { get; set; }
    public bool ConnectorTopologyVerified { get; set; }
    public bool RoutingPreferencesVerified { get; set; }
    public string PreferredJunctionType { get; set; } = "";
    public List<RoutingPreferenceRecord> RoutingPreferences { get; set; } = new List<RoutingPreferenceRecord>();
    public List<RevitConnectorRecord> Connectors { get; set; } = new List<RevitConnectorRecord>();
    public List<string> Warnings { get; set; } = new List<string>();
}

public sealed class RoutingPreferenceRecord
{
    public string GroupType { get; set; } = "";
    public long? PartId { get; set; }
    public string PartName { get; set; } = "";
    public string Description { get; set; } = "";
    public int CriteriaCount { get; set; }
    public bool CriteriaVerified { get; set; }
    public List<RoutingCriterionRecord> Criteria { get; set; } = new List<RoutingCriterionRecord>();
    public List<double> SupportedAnglesDegrees { get; set; } = new List<double>();
    public string SupportedAnglesSource { get; set; } = "";
    public double? LossCoefficient { get; set; }
    public string LossCoefficientSource { get; set; } = "";
}

public sealed class RoutingCriterionRecord
{
    public string CriterionType { get; set; } = "";
    public string RangeSemantics { get; set; } = "Unknown";
    public double? MinimumSizeMillimeters { get; set; }
    public double? MaximumSizeMillimeters { get; set; }
    public string SourceUnit { get; set; } = "";
}

public sealed class RevitConnectorRecord
{
    public ClashPointMillimeters Origin { get; set; }
    public bool IsConnected { get; set; }
    public string OwnerUniqueId { get; set; } = "";
    public List<string> ConnectedOwnerUniqueIds { get; set; } = new List<string>();
}
