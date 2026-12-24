using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NPlugin.Core.Coordination;

namespace NPlugin.Core.ClashAnalysis;

public static class RevitTopologyMerger
{
    public static void Apply(ClashAnalysisSnapshot snapshot, AnalysisGeometrySnapshot geometry, RevitTopologySidecar sidecar,
        CoordinationTask configuration)
    {
        if (snapshot == null || geometry == null || sidecar == null) throw new ArgumentNullException(sidecar == null ? nameof(sidecar) : nameof(snapshot));
        if (sidecar.SchemaVersion != "1.0" || sidecar.ProjectId != snapshot.Manifest.ProjectId || sidecar.SourceRunId != snapshot.Manifest.SourceRunId)
            throw new InvalidDataException("Sidecar относится к другому ProjectId/RunId или имеет неподдерживаемую версию.");
        var sourceRevision = snapshot.Results.Select(item => item.Record.Source.SourceRevision).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? "";
        if (!string.IsNullOrWhiteSpace(sourceRevision) && !string.IsNullOrWhiteSpace(sidecar.SourceRevision) && sidecar.SourceRevision != sourceRevision)
            throw new InvalidDataException("SourceRevision sidecar не совпадает с исходным RunId.");
        var records = sidecar.Elements.Where(item => item.ResolutionQuality == "Resolved" && !string.IsNullOrWhiteSpace(item.UniqueId))
            .GroupBy(Key, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Count() == 1 ? group.First() : null, StringComparer.Ordinal);
        var index = new GeometrySnapshotIndex(geometry);
        foreach (var result in snapshot.Results)
        {
            Apply(result.Record.ElementA, records, index, configuration, snapshot.Warnings);
            Apply(result.Record.ElementB, records, index, configuration, snapshot.Warnings);
        }
        snapshot.Warnings.AddRange(sidecar.Warnings);
    }

    private static void Apply(ClashElementAnalysis element, Dictionary<string, RevitTopologyRecord> records, GeometrySnapshotIndex index,
        CoordinationTask configuration, List<string> warnings)
    {
        if (element?.Identity == null || string.IsNullOrWhiteSpace(element.Identity.UniqueId)) return;
        var key = Key(element.Identity.ModelId, element.LinkInstancePath, element.Identity.UniqueId);
        if (!records.TryGetValue(key, out var record) || record == null) return;
        var geometry = index.Find(element);
        element.IsPinned = record.IsPinned;
        element.IsHosted = record.IsHosted;
        element.IsGravityFlow = record.IsGravityFlow;
        if (!string.IsNullOrWhiteSpace(record.SystemName)) element.System = record.SystemName;
        element.HasConnectorTopology = record.ConnectorTopologyVerified;
        element.SourceQuality["topology"] = "RevitSidecar";
        element.SourceQuality["connectors"] = record.ConnectorTopologyVerified ? "RevitSidecar" : "Incomplete";
        element.DataWarnings.RemoveAll(value => value.Contains("Read-only sidecar топологии Revit отсутствует"));
        if (record.IsStraightSegment && record.SegmentStart != null && record.SegmentEnd != null)
            element.LocalAxisInWorld = new ClashVectorMillimeters
            {
                X = record.SegmentEnd.X - record.SegmentStart.X,
                Y = record.SegmentEnd.Y - record.SegmentStart.Y,
                Z = record.SegmentEnd.Z - record.SegmentStart.Z,
            };
        var revision = RevisionQuality(record, configuration);
        element.SourceQuality["revision"] = revision;
        if (revision == "Mismatch") warnings.Add(record.UniqueId + ": RVT изменился или не совпадает с конфигурацией NWC; Verified запрещён.");
        if (geometry == null)
        {
            warnings.Add(record.UniqueId + ": sidecar не сопоставлен с mesh SnapshotId.");
            return;
        }
        geometry.IsStraightSegment = record.IsStraightSegment;
        geometry.SegmentStart = record.SegmentStart;
        geometry.SegmentEnd = record.SegmentEnd;
        geometry.ConnectorTopologyVerified = record.ConnectorTopologyVerified;
        geometry.EndpointsAllowTranslation = record.EndpointsAllowTranslation;
        geometry.RevisionVerified = revision == "Verified";
        geometry.RoutingPreferencesVerified = record.RoutingPreferencesVerified;
        geometry.NominalDiameterMillimeters = record.NominalDiameterMillimeters;
        geometry.ProfileShape = record.ProfileShape ?? "";
        geometry.WidthMillimeters = record.WidthMillimeters;
        geometry.HeightMillimeters = record.HeightMillimeters;
        geometry.RoutingPrimarySizeMillimeters = record.RoutingPrimarySizeMillimeters;
        geometry.RoutingPrimarySizeSource = record.RoutingPrimarySizeSource ?? "";
        geometry.FlowCubicMetersPerSecond = record.FlowCubicMetersPerSecond;
        geometry.FlowSource = record.FlowSource ?? "";
        geometry.AirTemperatureCelsius = record.AirTemperatureCelsius;
        geometry.AirTemperatureSource = record.AirTemperatureSource ?? "";
        geometry.RoughnessMillimeters = record.RoughnessMillimeters;
        geometry.RoughnessSource = record.RoughnessSource ?? "";
        geometry.IsFlexibleDuct = record.IsFlexibleDuct;
        geometry.SystemCriticalPathVerified = record.SystemCriticalPathVerified;
        geometry.SystemCriticalPathPressureLossPascals = record.SystemCriticalPathPressureLossPascals;
        geometry.SystemCriticalPathSource = record.SystemCriticalPathSource ?? "";
        geometry.RoutingPreferences = record.RoutingPreferences ?? new List<RoutingPreferenceRecord>();
        geometry.SourceQuality["routingPreferences"] = record.RoutingPreferencesVerified ? "RevitSidecar" : "Incomplete";
        geometry.SourceQuality["routingSize"] = string.IsNullOrWhiteSpace(record.RoutingPrimarySizeSource) ? "Incomplete" : record.RoutingPrimarySizeSource;
        geometry.SourceQuality["aerodynamics"] = !string.IsNullOrWhiteSpace(record.FlowSource) && !string.IsNullOrWhiteSpace(record.AirTemperatureSource) &&
            (record.IsFlexibleDuct == true || !string.IsNullOrWhiteSpace(record.RoughnessSource)) ? "RevitSidecar" : "Incomplete";
        geometry.SourceQuality["criticalPath"] = record.SystemCriticalPathVerified ? record.SystemCriticalPathSource : "Incomplete";
        geometry.PreferredFittingTypes = geometry.RoutingPreferences.Where(item => !string.IsNullOrWhiteSpace(item.PartName))
            .Select(item => item.PartName).Distinct(StringComparer.Ordinal).OrderBy(item => item, StringComparer.Ordinal).ToList();
        geometry.AxisSource = record.IsStraightSegment ? "RevitSidecar" : "";
        geometry.SourceQuality["topology"] = "RevitSidecar";
        geometry.SourceQuality["revision"] = revision;
    }

    private static string RevisionQuality(RevitTopologyRecord record, CoordinationTask configuration)
    {
        var model = configuration.Models.FirstOrDefault(item => item.ModelId == record.ModelId);
        if (model == null || string.IsNullOrWhiteSpace(model.RvtSha256) || string.IsNullOrWhiteSpace(record.SourceFileSha256))
            return "Unknown";
        if (!string.Equals(model.RvtSha256, record.SourceFileSha256, StringComparison.Ordinal)) return "Mismatch";
        if (!model.ExportedAtUtc.HasValue || !record.SourceWriteTimeUtc.HasValue) return "Unknown";
        return record.SourceWriteTimeUtc.Value <= model.ExportedAtUtc.Value ? "Verified" : "Mismatch";
    }

    private static string Key(RevitTopologyRecord record) => Key(record.ModelId, record.LinkInstancePath, record.UniqueId);

    private static string Key(string modelId, List<string> links, string uniqueId) =>
        modelId + "|" + string.Join("/", links ?? new List<string>()) + "|" + uniqueId;
}
