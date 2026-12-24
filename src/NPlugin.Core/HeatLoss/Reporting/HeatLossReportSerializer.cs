using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NPlugin.Core.HeatLoss.Reporting;

public static class HeatLossReportSerializer
{
    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

    public static string Serialize(HeatLossReportSnapshot report)
    {
        if (report == null)
            throw new ArgumentNullException(nameof(report));
        return JsonSerializer.Serialize(report, JsonOptions);
    }

    public static HeatLossReportSnapshot Deserialize(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new ArgumentException("JSON снимка не задан.", nameof(json));
        return JsonSerializer.Deserialize<HeatLossReportSnapshot>(json, JsonOptions);
    }

    public static string SerializeZonesCsv(HeatLossReportSnapshot report)
    {
        if (report == null)
            throw new ArgumentNullException(nameof(report));
        var rows = report.Zones.Select(zone => new[]
        {
            zone.ZoneId, zone.Number, zone.Name, zone.LevelName, zone.Status,
            Number(zone.FloorAreaM2), Number(zone.VolumeM3), Number(zone.TemperatureC), Number(zone.VentilationM3PerHour),
            Number(zone.TransmissionW), Number(zone.VentilationW), Number(zone.InfiltrationW), Number(zone.MaterialsW),
            Number(zone.GainsW), Number(zone.LocalHeatingW), Number(zone.VentilationSystemW), Number(zone.TotalDesignLoadW),
            report.InputRevision, report.NormativeProfile,
        });
        return Csv(new[]
        {
            "ZoneId", "Number", "Name", "LevelName", "Status", "FloorArea_m2", "Volume_m3", "Temperature_C", "Ventilation_m3_h",
            "Transmission_W", "Ventilation_W", "Infiltration_W", "Materials_W", "Gains_W", "LocalHeating_W",
            "VentilationSystem_W", "TotalDesignLoad_W", "InputRevision", "NormativeProfile",
        }, rows);
    }

    public static string SerializeBoundariesCsv(HeatLossReportSnapshot report)
    {
        if (report == null)
            throw new ArgumentNullException(nameof(report));
        var rows = report.Boundaries.Select(boundary => new[]
        {
            boundary.BoundaryId, boundary.ZoneId, boundary.AdjacentZoneId, boundary.SourceElementId, boundary.LinkInstanceId,
            boundary.TypeCode, boundary.FamilyType, boundary.Environment, boundary.AdjacentRegime,
            Number(boundary.GrossAreaM2), Number(boundary.NetAreaM2), Number(boundary.ResistanceM2KW),
            Number(boundary.TemperatureDifferenceK), Number(boundary.HeatFlowW), boundary.Formula,
            boundary.ThermalSource, boundary.ThermalRevision, boundary.Status, report.InputRevision, report.NormativeProfile,
        });
        return Csv(new[]
        {
            "BoundaryId", "ZoneId", "AdjacentZoneId", "SourceElementId", "LinkInstanceId", "TypeCode", "FamilyType",
            "Environment", "AdjacentRegime", "GrossArea_m2", "NetArea_m2", "Resistance_m2K_W", "TemperatureDifference_K",
            "HeatFlow_W", "Formula", "ThermalSource", "ThermalRevision", "Status", "InputRevision", "NormativeProfile",
        }, rows);
    }

    public static IReadOnlyList<string> WriteMachineSnapshot(HeatLossReportSnapshot report, string xlsxPath)
    {
        if (report == null)
            throw new ArgumentNullException(nameof(report));
        if (string.IsNullOrWhiteSpace(xlsxPath))
            throw new ArgumentException("Путь экспорта не задан.", nameof(xlsxPath));
        var basePath = Path.Combine(Path.GetDirectoryName(xlsxPath) ?? string.Empty, Path.GetFileNameWithoutExtension(xlsxPath));
        var files = new[]
        {
            new { Path = basePath + ".json", Content = Serialize(report) },
            new { Path = basePath + ".zones.csv", Content = SerializeZonesCsv(report) },
            new { Path = basePath + ".boundaries.csv", Content = SerializeBoundariesCsv(report) },
        };
        foreach (var file in files)
            File.WriteAllText(file.Path, file.Content, new UTF8Encoding(true));
        return files.Select(file => file.Path).ToList();
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    private static string Csv(IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string>> rows)
    {
        var builder = new StringBuilder();
        builder.AppendLine(string.Join(";", headers.Select(Escape)));
        foreach (var row in rows)
            builder.AppendLine(string.Join(";", row.Select(Escape)));
        return builder.ToString();
    }

    private static string Escape(string value)
    {
        value = value ?? string.Empty;
        if (value.IndexOfAny(new[] { ';', '"', '\r', '\n' }) < 0)
            return value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);
    private static string Number(double? value) => value?.ToString("R", CultureInfo.InvariantCulture) ?? string.Empty;
}
