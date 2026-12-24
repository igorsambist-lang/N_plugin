using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NPlugin.Core.HeatLoss.Calc;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Reporting;
using Xunit;

namespace NPlugin.Core.Tests.HeatLoss;

public class HeatLossReportTests
{
    [Fact]
    public void ЕдиныйСнимок_СохраняетSpaceIdСуммыСтатусИРевизиюВJsonИCsv()
    {
        var report = VerifiedReport();

        Assert.Equal(HeatLossReportStatus.Verified, report.Status);
        Assert.Equal(350.0, report.Building.TotalDesignLoadW.Value, 6);
        Assert.Equal(2, report.Zones.Count);
        Assert.Equal(2, report.Zones.Count(zone => zone.Number == "101"));

        var restored = HeatLossReportSerializer.Deserialize(HeatLossReportSerializer.Serialize(report));
        var zonesCsv = HeatLossReportSerializer.SerializeZonesCsv(report);
        var boundariesCsv = HeatLossReportSerializer.SerializeBoundariesCsv(report);

        Assert.Equal(report.InputRevision, restored.InputRevision);
        Assert.Equal(HeatLossReportStatus.Verified, restored.Status);
        Assert.Equal(350.0, restored.Building.TotalDesignLoadW.Value, 6);
        Assert.Contains("space-a;101", zonesCsv, StringComparison.Ordinal);
        Assert.Contains("space-b;101", zonesCsv, StringComparison.Ordinal);
        Assert.Contains("200", zonesCsv, StringComparison.Ordinal);
        Assert.Contains("150", zonesCsv, StringComparison.Ordinal);
        Assert.Contains("wall-a;space-a", boundariesCsv, StringComparison.Ordinal);
        Assert.All(new[] { zonesCsv, boundariesCsv }, csv => Assert.Contains(report.InputRevision, csv, StringComparison.Ordinal));
    }

    [Fact]
    public void ОдинаковыйВход_ДаётОдинаковуюРевизию_ТемператураМеняетЕё()
    {
        var first = VerifiedReport();
        var second = VerifiedReport();
        var changed = VerifiedReport(roomBTemperature: 11);

        Assert.Equal(first.InputRevision, second.InputRevision);
        Assert.Equal(first.GeometryRevision, second.GeometryRevision);
        Assert.NotEqual(first.InputRevision, changed.InputRevision);
        Assert.Equal(first.GeometryRevision, changed.GeometryRevision);
        Assert.NotEqual(first.Zones.Single(zone => zone.ZoneId == "space-b").SourceFingerprint,
            changed.Zones.Single(zone => zone.ZoneId == "space-b").SourceFingerprint);
    }

    [Fact]
    public void ОшибкаРасчёта_ЯвноПомечаетПредварительныйЭкспорт()
    {
        var snapshot = Snapshot();
        var rooms = Rooms();
        var losses = new HeatLossResult
        {
            HasCalculation = false,
            Errors = new[] { new HeatLossValidationError { Code = "InvalidResistance", ZoneId = "space-a", BoundaryId = "wall-a", Message = "R не задано" } },
            BoundaryFlows = new[] { new BoundaryHeatFlow { BoundaryId = "wall-a", ZoneId = "space-a" } },
        };

        var report = HeatLossReportFactory.Create(snapshot, losses, rooms, Metadata());

        Assert.Equal(HeatLossReportStatus.Preliminary, report.Status);
        Assert.False(string.IsNullOrWhiteSpace(report.PreliminaryReason));
        Assert.Null(report.Building.TotalDesignLoadW);
        Assert.Equal("RequiresReview", report.Zones.Single(zone => zone.ZoneId == "space-a").Status);
        Assert.Equal("Blocked", report.Boundaries.Single(boundary => boundary.BoundaryId == "wall-a").Status);
        Assert.Contains(report.Issues, issue => issue.Code == "InvalidResistance" && issue.IsBlocking);
    }

    [Fact]
    public void ПодтверждённыйНольИОтсутствующаяСоставляющая_Различаются()
    {
        var report = VerifiedReport();
        foreach (var zone in report.Zones)
        {
            zone.TransmissionW = 0.0;
            zone.MaterialsW = null;
        }
        report.Building.TransmissionW = HeatLossReportTotals.Sum(report.Zones.Select(zone => zone.TransmissionW));
        report.Building.MaterialsW = HeatLossReportTotals.Sum(report.Zones.Select(zone => zone.MaterialsW));

        Assert.Equal(0.0, report.Building.TransmissionW.Value);
        Assert.Null(report.Building.MaterialsW);
        var csv = HeatLossReportSerializer.SerializeZonesCsv(report);
        Assert.Contains("space-a;101", csv, StringComparison.Ordinal);
    }

    [Fact]
    public void МашинныйСнимок_ЗаписываетJsonИДваCsvСЭкранированием()
    {
        var report = VerifiedReport();
        report.Zones[0].Name = "Комната; \"А\"\nПервая";
        var directory = Path.Combine(Path.GetTempPath(), "NPlugin.HeatLoss.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var xlsxPath = Path.Combine(directory, "heatloss.xlsx");
            var files = HeatLossReportSerializer.WriteMachineSnapshot(report, xlsxPath);

            Assert.Equal(3, files.Count);
            Assert.All(files, file => Assert.True(File.Exists(file)));
            var restored = HeatLossReportSerializer.Deserialize(File.ReadAllText(files.Single(file => file.EndsWith(".json", StringComparison.Ordinal))));
            Assert.Equal(report.Zones[0].Name, restored.Zones[0].Name);
            var csv = File.ReadAllText(files.Single(file => file.EndsWith(".zones.csv", StringComparison.Ordinal)));
            Assert.Contains("\"Комната; \"\"А\"\"", csv, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    public static HeatLossReportSnapshot VerifiedReport(double roomBTemperature = 10)
    {
        var snapshot = Snapshot();
        var rooms = Rooms(roomBTemperature);
        var losses = new HeatLossResult
        {
            HasCalculation = true,
            LossesByRoom = new Dictionary<string, double> { ["101"] = 350 },
            LossesBySpace = new Dictionary<string, double> { ["space-a"] = 200, ["space-b"] = 150 },
            TransmissionBySpace = new Dictionary<string, double> { ["space-a"] = 160, ["space-b"] = 120 },
            VentilationBySpace = new Dictionary<string, double> { ["space-a"] = 40, ["space-b"] = 30 },
            InfiltrationBySpace = new Dictionary<string, double> { ["space-a"] = 0, ["space-b"] = 0 },
            BoundaryFlows = new[]
            {
                new BoundaryHeatFlow { BoundaryId = "wall-a", ZoneId = "space-a", TemperatureDifferenceK = 40, HeatFlowW = 160, Formula = "Q = A / Rпр × ΔT" },
                new BoundaryHeatFlow { BoundaryId = "wall-b", ZoneId = "space-b", TemperatureDifferenceK = 30, HeatFlowW = 120, Formula = "Q = A / Rпр × ΔT" },
            },
        };
        return HeatLossReportFactory.Create(snapshot, losses, rooms, Metadata());
    }

    private static AnalysisSnapshot Snapshot()
    {
        return new AnalysisSnapshot
        {
            CreatedUtc = new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc),
            Scope = new AnalysisScope { Kind = AnalysisScopeKind.WholeModel, SpaceCount = 2 },
            PhysicalRows = new[]
            {
                Row("wall-a", "space-a"),
                Row("wall-b", "space-b"),
            },
            Summary = new AnalysisSummary { SpacesDone = 2, SpacesTotal = 2, ConstructionsDone = 2 },
        };
    }

    private static ConstructionRow Row(string boundaryId, string zoneId)
    {
        return new ConstructionRow
        {
            BoundaryId = boundaryId,
            RoomInstanceId = zoneId,
            RoomNumber = "101",
            RoomName = zoneId == "space-a" ? "Комната А" : "Комната Б",
            LevelName = "01",
            TypeCode = "НС1",
            FamilyType = "Стена 200",
            F = 8,
            BoundaryEnvironment = NPlugin.Core.HeatLoss.Domain.BoundaryEnvironment.OutdoorAir,
            SourceElementId = "element-" + boundaryId,
        };
    }

    private static List<RoomExplication> Rooms(double roomBTemperature = 10)
    {
        return new List<RoomExplication>
        {
            new RoomExplication { SpaceId = "space-a", Number = "101", Name = "Комната А", LevelName = "01", Temperature = 20, RoomArea = 10, Volume = 30, Ventilation = 20 },
            new RoomExplication { SpaceId = "space-b", Number = "101", Name = "Комната Б", LevelName = "01", Temperature = roomBTemperature, RoomArea = 12, Volume = 36, Ventilation = 20 },
        };
    }

    private static HeatLossReportMetadata Metadata()
    {
        return new HeatLossReportMetadata
        {
            ClimateSource = "СП 131.13330.2025",
            ClimateRevision = "2025",
            OutdoorTemperatureC = -20,
            DeltaThresholdK = 4,
            DocumentUniqueId = "document-1",
            ModelRevision = "model-1",
            ProfileRevision = "profile-v3",
            ThermalTypes = new List<HeatLossThermalTypeReport>
            {
                new HeatLossThermalTypeReport { TypeCode = "НС1", ResistanceM2KW = 2, Source = "Проект", Revision = "profile-v3", IsConfirmed = true },
            },
        };
    }
}
