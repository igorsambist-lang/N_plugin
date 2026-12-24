using System;
using System.Collections.Generic;
using System.Linq;

namespace NPlugin.Core.HeatLoss.Reporting;

public sealed class HeatLossWriteZoneState
{
    public string ZoneId { get; set; }
    public bool SpaceExists { get; set; }
    public string SourceFingerprint { get; set; }
    public bool ParameterExists { get; set; }
    public bool ParameterIsNumeric { get; set; }
    public bool ParameterIsPower { get; set; }
    public bool ParameterIsReadOnly { get; set; }
}

public sealed class HeatLossWriteItem
{
    public string ZoneId { get; set; }
    public string Number { get; set; }
    public string Name { get; set; }
    public double? HeatingLoadW { get; set; }
    public string ExpectedFingerprint { get; set; }
    public bool IsIncluded { get; set; } = true;
    public List<string> Issues { get; set; } = new List<string>();
}

public sealed class HeatLossWritePreview
{
    public string InputRevision { get; set; }
    public List<HeatLossWriteItem> Items { get; set; } = new List<HeatLossWriteItem>();
    public List<string> Issues { get; set; } = new List<string>();
    public bool CanApply => Issues.Count == 0 && Items.Any(item => item.IsIncluded)
        && Items.Where(item => item.IsIncluded).All(item => item.Issues.Count == 0 && item.HeatingLoadW.HasValue);
}

public static class HeatLossWritePlanner
{
    public static HeatLossWritePreview Create(HeatLossReportSnapshot report, IEnumerable<HeatLossWriteZoneState> currentStates)
    {
        var preview = new HeatLossWritePreview { InputRevision = report?.InputRevision };
        if (report == null)
        {
            preview.Issues.Add("MissingReport");
            return preview;
        }
        if (report.Status != HeatLossReportStatus.Verified)
            preview.Issues.Add("ReportNotVerified");
        if (report.SchemaVersion != HeatLossReportSnapshot.CurrentSchemaVersion)
            preview.Issues.Add("UnsupportedReportSchema");

        var states = (currentStates ?? Enumerable.Empty<HeatLossWriteZoneState>())
            .Where(state => state != null && !string.IsNullOrEmpty(state.ZoneId))
            .GroupBy(state => state.ZoneId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
        var reportZoneIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var zone in report.Zones ?? new List<HeatLossZoneReport>())
        {
            var item = new HeatLossWriteItem
            {
                ZoneId = zone.ZoneId,
                Number = zone.Number,
                Name = zone.Name,
                HeatingLoadW = zone.LocalHeatingW,
                ExpectedFingerprint = zone.SourceFingerprint,
                IsIncluded = zone.Status != "Excluded",
            };
            preview.Items.Add(item);
            if (!item.IsIncluded)
                continue;
            if (string.IsNullOrEmpty(zone.ZoneId) || !reportZoneIds.Add(zone.ZoneId))
            {
                item.Issues.Add("InvalidZoneId");
                continue;
            }
            if (!item.HeatingLoadW.HasValue || double.IsNaN(item.HeatingLoadW.Value) || double.IsInfinity(item.HeatingLoadW.Value))
                item.Issues.Add("MissingHeatingLoad");
            if (string.IsNullOrEmpty(zone.SourceFingerprint))
                item.Issues.Add("MissingSourceFingerprint");
            if (!states.TryGetValue(zone.ZoneId ?? string.Empty, out var matchingStates) || matchingStates.Count != 1 || !matchingStates[0].SpaceExists)
            {
                item.Issues.Add("SpaceNotFound");
                continue;
            }

            var state = matchingStates[0];
            if (!string.Equals(zone.SourceFingerprint, state.SourceFingerprint, StringComparison.Ordinal))
                item.Issues.Add("StaleSnapshot");
            if (!state.ParameterExists)
                item.Issues.Add("ParameterNotFound");
            else
            {
                if (!state.ParameterIsNumeric)
                    item.Issues.Add("ParameterNotNumeric");
                if (!state.ParameterIsPower)
                    item.Issues.Add("ParameterNotPower");
                if (state.ParameterIsReadOnly)
                    item.Issues.Add("ParameterReadOnly");
            }
        }
        if (preview.Items.All(item => !item.IsIncluded))
            preview.Issues.Add("NoWritableZones");
        return preview;
    }
}
