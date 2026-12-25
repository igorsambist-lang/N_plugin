using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using NPlugin.Core.HeatLoss.Calc;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Reporting;
using Xunit;

namespace NPlugin.Core.Tests.HeatLoss;

public class HeatLossIntegratedCalculatorTests
{
    [Fact]
    public void СтруктурированныйРезультат_СодержитСтатусЗоныВкладИсточникИРедакции()
    {
        var input = VersionedInput();

        var verified = new HeatingDesignCalculator().Calculate(input);
        input.Properties.Single().IsConfirmed = false;
        var blocked = new HeatingDesignCalculator().Calculate(input);

        Assert.True(verified.IsVerified);
        Assert.Equal("geometry-v1", verified.GeometryRevision);
        Assert.Equal(HeatingDesignCalculator.CurrentSp50Revision, verified.Sp50Revision);
        Assert.Equal(HeatingDesignCalculator.CurrentSp60Revision, verified.Sp60Revision);
        Assert.Equal(HeatingDesignZoneStatus.Verified, verified.ZoneResults.Single().Status);
        var boundary = verified.Boundaries.Single();
        Assert.Equal(200, boundary.HeatFlowW.Value, 6);
        Assert.Equal("Проектный теплотехнический расчёт", boundary.ThermalSource);
        Assert.Equal("thermal-v1", boundary.ThermalRevision);
        Assert.True(boundary.IsVerified);

        Assert.False(blocked.IsVerified);
        Assert.Equal(HeatingDesignZoneStatus.Blocked, blocked.ZoneResults.Single().Status);
        Assert.Contains(blocked.Problems, problem => problem.Code == "UnconfirmedThermalProperty"
            && problem.ZoneId == "space-a" && problem.BoundaryId == "wall" && problem.IsBlocking);
        Assert.Contains(blocked.Errors, error => error.StartsWith("UnconfirmedThermalProperty|space-a|wall|"));
    }

    [Fact]
    public void СтандартныйLegacyВход_ПроходитЧерезНовыеТрансмиссиюИВоздушныйБаланс()
    {
        var rooms = new List<RoomExplication> { Room() };
        var legacy = LegacyInput(rooms, Row("wall", "НС1", 10, BoundaryEnvironment.OutdoorAir));
        var geometry = "geometry-v1";
        var air = HeatLossIntegratedInputFactory.CreateAirInput(rooms, geometry, "document-1", "Проект",
            -20, "profile-v1", "ADSK_Температура помещения", "ADSK_Нагрев вентиляции", "Тест: наружный воздух учтён в притоке.");
        var before = JsonSerializer.Serialize(air);
        var input = HeatLossIntegratedInputFactory.Create(legacy, Properties(), "HeatLossProfile.DesignTOut",
            "profile-v1", -20, geometry, air);

        var result = new HeatLossIntegratedCalculator().Calculate(input);
        var legacyResult = HeatLossIntegratedCalculator.ToLegacyResult(result);

        Assert.True(result.IsVerified, string.Join("; ", result.Problems.Select(problem => problem.Code)));
        Assert.Equal(before, JsonSerializer.Serialize(air));
        Assert.Equal(200, result.Transmission.TransmissionByZoneW["space-a"], 6);
        Assert.Equal(1562.687747035573, result.Air.Zones.Single().VentilationW.Value, 6);
        Assert.Equal(1762.687747035573, result.Zones.Single().TotalDesignLoadW.Value, 6);
        Assert.Equal(1762.687747035573, legacyResult.LossesBySpace["space-a"], 6);
        Assert.Equal(1562.687747035573, legacyResult.VentilationBySpace["space-a"], 6);
        Assert.Equal(200, legacyResult.BoundaryFlows.Single().HeatFlowW.Value, 6);
        Assert.StartsWith("sha256:", result.InputRevision);
    }

    [Fact]
    public void ГрунтГ7_ДобавляетсяОднократноИПередаётсяВВоздушныйИтог()
    {
        var rooms = new List<RoomExplication> { Room() };
        var legacy = LegacyInput(rooms,
            Row("wall", "НС1", 10, BoundaryEnvironment.OutdoorAir),
            Row("ground-floor", "ПЛ", 100, BoundaryEnvironment.Ground));
        var air = AirInput(rooms);
        var input = HeatLossIntegratedInputFactory.Create(legacy, Properties(), "HeatLossProfile.DesignTOut",
            "profile-v1", -20, "geometry-v1", air, new[] { Ground() });

        var result = new HeatLossIntegratedCalculator().Calculate(input);

        Assert.True(result.IsVerified, string.Join("; ", result.Problems.Select(problem => problem.Code)));
        Assert.Equal(1586.65895508, result.Ground.HeatFlowW.Value, 6);
        Assert.Equal(1586.65895508, result.Zones.Single().GroundW.Value, 6);
        Assert.Equal(1786.65895508, result.Zones.Single().TransmissionW.Value, 6);
        Assert.Equal(3349.346702115573, result.Zones.Single().TotalDesignLoadW.Value, 6);
        Assert.Equal(3349.346702115573, result.Air.Building.TotalDesignLoadW.Value, 6);
        Assert.Contains(result.Boundaries, boundary => boundary.BoundaryId == "ground-floor" && boundary.IsVerified);
        Assert.DoesNotContain(result.Problems, problem => problem.Code == "GroundModuleRequired");
    }

    [Fact]
    public void НеизвестнаяИнфильтрация_ТребуетИсходныхДанных()
    {
        var rooms = new List<RoomExplication> { Room() };
        var legacy = LegacyInput(rooms, Row("wall", "НС1", 10, BoundaryEnvironment.OutdoorAir));
        var air = HeatLossIntegratedInputFactory.CreateAirInput(rooms, "geometry-v1", "doc", "Проект",
            -20, "profile-v1", "Температура", "Расход", windSpeedMPerSecond: 3);
        var input = HeatLossIntegratedInputFactory.Create(legacy, Properties(), "Проект", "profile-v1", -20, "geometry-v1", air);
        var result = new HeatLossIntegratedCalculator().Calculate(input);
        Assert.False(result.IsVerified);
        Assert.Contains(result.Problems, item => item.Code == "MissingInfiltrationPaths");
    }

    [Fact]
    public void Оболочка_НеполноеПокрытиеИСкрытоеОтсутствиеТипаБлокируютПроверку()
    {
        var snapshot = new AnalysisSnapshot
        {
            PhysicalBoundaries = new[] { new PhysicalBoundarySnapshot
            {
                PhysicalBoundaryId = "physical-wall", ZoneAId = "space-a", Environment = BoundaryEnvironment.OutdoorAir,
                GrossAreaM2 = 10, OpaqueNetAreaM2 = 8, OpeningUnionAreaM2 = 2, FillingAreaM2 = 2,
            }},
            PhysicalRows = new[] { Row("physical-wall|side:space-a|opaque", "НС1", 8, BoundaryEnvironment.OutdoorAir) }
        };
        var rooms = new List<RoomExplication> { Room() };
        Assert.Contains(HeatLossIntegratedInputFactory.ValidatePhysicalCoverage(snapshot, rooms), item => item.Code == "PhysicalBoundaryNotAccounted");
        snapshot.PhysicalRows = new[]
        {
            Row("physical-wall|side:space-a|opaque", "НС1", 8, BoundaryEnvironment.OutdoorAir),
            Row("physical-wall|side:space-a|fill:window", "ОК1", 2, BoundaryEnvironment.OutdoorAir)
        };
        Assert.Empty(HeatLossIntegratedInputFactory.ValidatePhysicalCoverage(snapshot, rooms));
        snapshot.PhysicalBoundaries[0].DiagnosticCode = BoundaryDiagnosticCode.AreaMismatch;
        Assert.Contains(HeatLossIntegratedInputFactory.ValidatePhysicalCoverage(snapshot, rooms), item => item.Code == "IncompletePhysicalBoundary");
        snapshot.PhysicalBoundaries = new List<PhysicalBoundarySnapshot>();
        Assert.Contains(HeatLossIntegratedInputFactory.ValidatePhysicalCoverage(snapshot, rooms), item => item.Code == "MissingPhysicalShell");
    }

    [Fact]
    public void ГеометрическаяРевизия_НеЗависитОтТемпературыНоЗависитОтПлощади()
    {
        var row = Row("wall", "НС1", 10, BoundaryEnvironment.OutdoorAir);
        var boundary = new PhysicalBoundarySnapshot { PhysicalBoundaryId="wall", ZoneAId="space-a", GrossAreaM2=10, OpaqueNetAreaM2=10 };
        var snapshot = new AnalysisSnapshot { PhysicalRows = new[] { row }, PhysicalBoundaries = new[] { boundary } };
        var original = HeatLossIntegratedInputFactory.CreateGeometryRevision(snapshot);
        boundary.AdjacentTemperatureC = 15;
        row.AdjacentTemperature = 15;
        Assert.Equal(original, HeatLossIntegratedInputFactory.CreateGeometryRevision(snapshot));
        row.F = 11;
        Assert.NotEqual(original, HeatLossIntegratedInputFactory.CreateGeometryRevision(snapshot));
    }

    [Theory]
    [InlineData("GroundZoneMismatch")]
    [InlineData("GroundAreaMismatch")]
    [InlineData("GroundTemperatureMismatch")]
    [InlineData("AirTemperatureMismatch")]
    [InlineData("AirClimateMismatch")]
    public void СквозныеНесогласованныеВходы_БлокируютПодтверждение(string expected)
    {
        var rooms = new List<RoomExplication> { Room() };
        var legacy = LegacyInput(rooms, Row("ground-floor", "ПЛ", 100, BoundaryEnvironment.Ground));
        var air = AirInput(rooms);
        var ground = Ground();
        switch (expected)
        {
            case "GroundZoneMismatch": ground.ZoneId = "other-zone"; break;
            case "GroundAreaMismatch": ground.Zones[0].AreaM2 = 50; break;
            case "GroundTemperatureMismatch": ground.TemperatureDeltaK = 30; break;
            case "AirTemperatureMismatch": air.Zones[0].TemperatureC = 15; break;
            case "AirClimateMismatch": air.Climate.ManualOutdoorTemperatureC = -15; break;
        }
        var input = HeatLossIntegratedInputFactory.Create(legacy, Properties(), "HeatLossProfile.DesignTOut",
            "profile-v1", -20, "geometry-v1", air, new[] { ground });
        var result = new HeatLossIntegratedCalculator().Calculate(input);
        Assert.False(result.IsVerified);
        Assert.Contains(result.Problems, problem => problem.Code == expected);
    }

    [Fact]
    public void ОтсутствующийГрунтИлиВоздушнаяЗона_БлокируютПодтверждённыйИтог()
    {
        var rooms = new List<RoomExplication> { Room() };
        var legacy = LegacyInput(rooms, Row("ground-floor", "ПЛ", 100, BoundaryEnvironment.Ground));
        var air = AirInput(rooms);
        air.Zones.Clear();
        var input = HeatLossIntegratedInputFactory.Create(legacy, Properties(), "HeatLossProfile.DesignTOut",
            "profile-v1", -20, "geometry-v1", air);

        var result = new HeatLossIntegratedCalculator().Calculate(input);

        Assert.False(result.IsVerified);
        Assert.Contains(result.Problems, problem => problem.Code == "MissingGroundInput" && problem.BoundaryId == "ground-floor");
        Assert.Contains(result.Problems, problem => problem.Code == "MissingAirZone" && problem.ZoneId == "space-a");
        Assert.Null(result.Zones.Single().TotalDesignLoadW);
        Assert.False(HeatLossIntegratedCalculator.ToLegacyResult(result).HasCalculation);
    }

    [Fact]
    public void НеподтверждённыйРасходИСменаРевизииГеометрии_НеДаютЛожныйНоль()
    {
        var rooms = new List<RoomExplication> { Room() };
        rooms[0].IsVentilationConfirmed = false;
        var legacy = LegacyInput(rooms, Row("wall", "НС1", 10, BoundaryEnvironment.OutdoorAir));
        var air = AirInput(rooms);
        air.GeometryRevision = "other-geometry";
        var input = HeatLossIntegratedInputFactory.Create(legacy, Properties(), "HeatLossProfile.DesignTOut",
            "profile-v1", -20, "geometry-v1", air);

        var result = new HeatLossIntegratedCalculator().Calculate(input);

        Assert.False(result.IsVerified);
        Assert.Contains(result.Problems, problem => problem.Code == "GeometryRevisionMismatch");
        Assert.Contains(result.Problems, problem => problem.Code == "UnconfirmedAirInput" || problem.Code == "InvalidAirFlow");
        Assert.Null(result.Zones.Single().LocalHeatingW);
    }

    [Fact]
    public void ДубликатZoneId_СохраняетСтруктурированнуюОшибкуБезИсключения()
    {
        var rooms = new List<RoomExplication> { Room(), Room() };
        var legacy = LegacyInput(rooms, Row("wall", "НС1", 10, BoundaryEnvironment.OutdoorAir));
        var input = HeatLossIntegratedInputFactory.Create(legacy, Properties(), "HeatLossProfile.DesignTOut",
            "profile-v1", -20, "geometry-v1", AirInput(rooms));

        var result = new HeatLossIntegratedCalculator().Calculate(input);
        var compatible = HeatLossIntegratedCalculator.ToLegacyResult(result);

        Assert.False(result.IsVerified);
        Assert.Contains(result.Problems, problem => problem.Code == "DuplicateZoneId");
        Assert.Contains(compatible.Errors, problem => problem.Code == "DuplicateZoneId");
    }

    [Fact]
    public void Отчёт_ИспользуетТотЖеИнтегрированныйРезультатИРевизию()
    {
        var rooms = new List<RoomExplication> { Room() };
        var legacy = LegacyInput(rooms,
            Row("wall", "НС1", 10, BoundaryEnvironment.OutdoorAir),
            Row("ground-floor", "ПЛ", 100, BoundaryEnvironment.Ground));
        var input = HeatLossIntegratedInputFactory.Create(legacy, Properties(), "HeatLossProfile.DesignTOut",
            "profile-v1", -20, "geometry-v1", AirInput(rooms), new[] { Ground() });
        var integrated = new HeatLossIntegratedCalculator().Calculate(input);
        var snapshot = new AnalysisSnapshot
        {
            Scope = new AnalysisScope { Kind = AnalysisScopeKind.WholeModel, SpaceCount = 1 },
            PhysicalRows = legacy.GeometryRows,
            PhysicalBoundaries = new List<PhysicalBoundarySnapshot> { new PhysicalBoundarySnapshot { PhysicalBoundaryId = "audit-unknown", ZoneAId = "space-a", GrossAreaM2 = 3, OpaqueNetAreaM2 = 3, Environment = BoundaryEnvironment.OutdoorAir } },
            Summary = new AnalysisSummary { SpacesDone = 1, SpacesTotal = 1, ConstructionsDone = 2 },
        };
        var metadata = new HeatLossReportMetadata
        {
            ClimateSource = "HeatLossProfile.DesignTOut",
            ClimateRevision = "profile-v1",
            OutdoorTemperatureC = -20,
            DeltaThresholdK = 4,
            ThermalTypes = new List<HeatLossThermalTypeReport>
            {
                new HeatLossThermalTypeReport { TypeCode = "НС1", ResistanceM2KW = 2, Source = "Проект", Revision = "thermal-v1", IsConfirmed = true },
            },
        };

        var report = HeatLossReportFactory.Create(snapshot, null, rooms, metadata, integrated);
        var restored = HeatLossReportSerializer.Deserialize(HeatLossReportSerializer.Serialize(report));

        Assert.True(integrated.IsVerified);
        Assert.Equal(HeatLossReportStatus.Verified, report.Status);
        Assert.Equal(integrated.InputRevision, report.InputRevision);
        Assert.Equal("geometry-v1", report.GeometryRevision);
        Assert.Equal(1, report.Building.ZonesVerified);
        Assert.Equal(integrated.Zones.Single().TransmissionW, report.Zones.Single().TransmissionW);
        Assert.Equal(integrated.Zones.Single().VentilationW, report.Zones.Single().VentilationW);
        Assert.Equal(integrated.Zones.Single().TotalDesignLoadW, report.Building.TotalDesignLoadW);
        Assert.Equal("Calculated", report.Boundaries.Single(boundary => boundary.BoundaryId == "ground-floor").Status);
        Assert.Equal("ventilation:space-a", report.AirFlows.Single().FlowId);
        Assert.Equal(report.Building.TotalDesignLoadW, restored.Building.TotalDesignLoadW);
        Assert.Equal(report.InputRevision, restored.InputRevision);
        Assert.Equal("audit-unknown", Assert.Single(restored.PhysicalBoundaries).PhysicalBoundaryId);

        snapshot.PhysicalBoundaries[0].Environment = BoundaryEnvironment.Unknown;
        var physicalError = HeatLossReportFactory.Create(snapshot, null, rooms, metadata, integrated);
        Assert.Equal(HeatLossReportStatus.Preliminary, physicalError.Status);
        Assert.Contains(physicalError.Issues, issue => issue.BoundaryId == "audit-unknown" && issue.IsBlocking);
        snapshot.Summary.HasErrors = true;
        var analysisError = HeatLossReportFactory.Create(snapshot, null, rooms, metadata, integrated);
        Assert.Equal(HeatLossReportStatus.Preliminary, analysisError.Status);
    }

    [Fact]
    public void ЯвноеРешениеОЗоне_ОбязательноПриОтсутствииСвязиСАР()
    {
        var room = Room();
        room.RequiresBindingReview = true;
        room.SpaceArea = 100;
        var rooms = new List<RoomExplication> { room };
        var legacy = LegacyInput(rooms, Row("wall", "НС1", 10, BoundaryEnvironment.OutdoorAir));
        HeatLossIntegratedResult Calculate() => new HeatLossIntegratedCalculator().Calculate(
            HeatLossIntegratedInputFactory.Create(legacy, Properties(), "Проект", "profile-v1", -20,
                "geometry-v1", AirInput(rooms)));
        Assert.False(room.IsComplete);
        Assert.False(Calculate().IsVerified);
        room.Decision.Kind = HeatLossZoneDecisionKind.Standalone;
        Assert.False(Calculate().IsVerified);
        room.Decision.Reason = "Самостоятельная техническая зона";
        Assert.True(room.IsComplete);
        Assert.True(Calculate().IsVerified);
    }

    [Fact]
    public void ИсключённаяЗона_НеДаётЛожныйНулевойРасчёт()
    {
        var room = Room();
        room.Decision.Kind = HeatLossZoneDecisionKind.Excluded;
        room.Decision.Reason = "Неотапливаемая зона вне задания";
        var rooms = new List<RoomExplication> { room };
        var legacy = LegacyInput(rooms, Row("ground-floor", "ПЛ", 100, BoundaryEnvironment.Ground));
        var input = HeatLossIntegratedInputFactory.Create(legacy, Properties(), "Проект", "profile-v1", -20,
            "geometry-v1", AirInput(rooms));
        var result = new HeatLossIntegratedCalculator().Calculate(input);
        Assert.False(result.IsVerified);
        Assert.Contains(result.Problems, problem => problem.Code == "MissingCalculationZones");
        Assert.DoesNotContain(result.Problems, problem => problem.Code == "MissingGroundInput");
        input.Air.Zones[0].Status = AirZoneStatus.Ready;
        Assert.Contains(new HeatLossIntegratedCalculator().Calculate(input).Problems, problem => problem.Code == "AirZoneStatusMismatch");
    }

    private static HeatingDesignInput VersionedInput() => new HeatingDesignInput
    {
        GeometryRevision = "geometry-v1",
        ClimateSource = "СП 131.13330.2025",
        ClimateRevision = "climate-v1",
        OutdoorTemperatureC = -20,
        Zones = new List<ThermalZone>
        {
            new ThermalZone { ZoneId = "space-a", Number = "101", TemperatureC = 20, Status = ThermalZoneStatus.Ready },
        },
        Boundaries = new List<ThermalBoundary>
        {
            new ThermalBoundary
            {
                BoundaryId = "wall",
                ZoneId = "space-a",
                Environment = BoundaryEnvironment.OutdoorAir,
                AreaM2 = 10,
                ThermalPropertySetId = "НС1",
            },
        },
        Properties = Properties(),
    };

    private static HeatLossInput LegacyInput(List<RoomExplication> rooms, params ConstructionRow[] rows) => new HeatLossInput
    {
        Rooms = rooms,
        GeometryRows = rows,
    };

    private static AirBalanceInput AirInput(List<RoomExplication> rooms) =>
        HeatLossIntegratedInputFactory.CreateAirInput(rooms, "geometry-v1", "document-1", "Проект",
            -20, "profile-v1", "ADSK_Температура помещения", "ADSK_Нагрев вентиляции", "Тест: наружный воздух учтён в притоке.");

    private static RoomExplication Room() => new RoomExplication
    {
        SpaceId = "space-a",
        Number = "101",
        Name = "Комната",
        LevelName = "01",
        Temperature = 20,
        RoomArea = 100,
        Volume = 300,
        Ventilation = 100,
        IsVentilationConfirmed = true,
        VentilationSource = "Space.ADSK_Нагрев вентиляции",
        VentilationRevision = "model-v1",
    };

    private static ConstructionRow Row(string id, string type, double area, BoundaryEnvironment environment) => new ConstructionRow
    {
        BoundaryId = id,
        RoomInstanceId = "space-a",
        RoomNumber = "101",
        TypeCode = type,
        F = area,
        Count = 1,
        BoundaryEnvironment = environment,
    };

    private static List<ThermalPropertySet> Properties() => new List<ThermalPropertySet>
    {
        new ThermalPropertySet
        {
            PropertySetId = "НС1",
            ConstructionTypeKey = "wall-200",
            ResistanceM2KW = 2,
            Source = "Проектный теплотехнический расчёт",
            Revision = "thermal-v1",
            IsConfirmed = true,
        },
    };

    private static GroundConstructionInput Ground() => new GroundConstructionInput
    {
        BoundaryId = "ground-floor",
        ZoneId = "space-a",
        Kind = GroundConstructionKind.Floor,
        TemperatureDeltaK = 40,
        Zones = new List<GroundZoneArea>
        {
            new GroundZoneArea { Zone = 1, AreaM2 = 64 },
            new GroundZoneArea { Zone = 2, AreaM2 = 32 },
            new GroundZoneArea { Zone = 3, AreaM2 = 4 },
            new GroundZoneArea { Zone = 4, AreaM2 = 0 },
        },
    };
}
