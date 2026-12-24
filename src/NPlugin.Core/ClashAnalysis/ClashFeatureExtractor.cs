using System;
using System.Collections.Generic;
using System.Linq;

namespace NPlugin.Core.ClashAnalysis;

public sealed class ClashFeatureExtractor : IFeatureExtractor
{
    public FeatureSnapshot Extract(ClashRecord record, string schemaVersion)
    {
        if (record == null) throw new ArgumentNullException(nameof(record));
        var features = new FeatureSnapshot { SchemaVersion = schemaVersion ?? "1.0" };
        features.Numeric["tolerance_mm"] = record.ToleranceMillimeters;
        features.Numeric["has_verified_geometry"] = record.HasVerifiedSolidGeometry ? 1 : 0;
        features.Numeric["has_complete_neighbors"] = record.HasCompleteNeighborGeometry ? 1 : 0;
        features.Numeric["connected_clash_count"] = record.ConnectedClashCount;
        features.Numeric["opening_expected"] = record.Opening?.IsExpected == true ? 1 : 0;
        features.Numeric["opening_approved"] = record.Opening?.IsApprovedByResponsibleDiscipline == true ? 1 : 0;
        if (record.Source?.DistanceMeters.HasValue == true) features.Numeric["source_distance_m"] = record.Source.DistanceMeters.Value;
        else features.Missing.Add("source_distance_m");
        AddSize(features, "a", record.ElementA);
        AddSize(features, "b", record.ElementB);
        features.Categorical["clash_kind"] = record.Source?.Kind.ToString() ?? "Unknown";
        features.Categorical["native_status"] = record.Source?.Status.ToString() ?? "Unknown";
        features.Categorical["category_pair"] = Pair(record.ElementA?.Category, record.ElementB?.Category);
        features.Categorical["system_pair"] = Pair(record.ElementA?.System, record.ElementB?.System);
        features.Categorical["discipline_pair"] = Pair(record.ElementA?.Discipline, record.ElementB?.Discipline);
        features.Categorical["level_pair"] = Pair(record.ElementA?.Level, record.ElementB?.Level);
        features.Categorical["same_level"] = !string.IsNullOrWhiteSpace(record.ElementA?.Level) &&
            string.Equals(record.ElementA.Level, record.ElementB.Level, StringComparison.OrdinalIgnoreCase) ? "true" : "unknown_or_false";
        features.Categorical["gravity_pair"] = Pair(NullableBool(record.ElementA?.IsGravityFlow), NullableBool(record.ElementB?.IsGravityFlow));
        foreach (var side in new[] { new { Name = "a", Element = record.ElementA }, new { Name = "b", Element = record.ElementB } })
        {
            if (string.IsNullOrWhiteSpace(side.Element?.Category)) features.Missing.Add(side.Name + "_category");
            if (string.IsNullOrWhiteSpace(side.Element?.System)) features.Missing.Add(side.Name + "_system");
            if (side.Element?.HasConnectorTopology == null) features.Missing.Add(side.Name + "_connector_topology");
            if (side.Element?.IsPinned == null) features.Missing.Add(side.Name + "_pinned");
        }
        features.Missing = features.Missing.Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToList();
        return features;
    }

    private static void AddSize(FeatureSnapshot features, string side, ClashElementAnalysis element)
    {
        if (element?.OuterDiameterMillimeters.HasValue == true) features.Numeric[side + "_outer_diameter_mm"] = element.OuterDiameterMillimeters.Value;
        if (element?.OuterWidthMillimeters.HasValue == true) features.Numeric[side + "_outer_width_mm"] = element.OuterWidthMillimeters.Value;
        if (element?.OuterHeightMillimeters.HasValue == true) features.Numeric[side + "_outer_height_mm"] = element.OuterHeightMillimeters.Value;
    }

    private static string NullableBool(bool? value) => value.HasValue ? (value.Value ? "true" : "false") : "unknown";

    private static string Pair(string left, string right)
    {
        left = (left ?? "").Trim();
        right = (right ?? "").Trim();
        return string.CompareOrdinal(left, right) <= 0 ? left + "|" + right : right + "|" + left;
    }
}
