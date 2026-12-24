using System;
using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.HeatLoss.Calc;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Reporting;
using NPlugin.Core.HeatLoss.Rules;
using Xunit;

namespace NPlugin.Core.Tests.HeatLoss;

public class Stage07IntegrationTests
{
    [Fact]
    public void I01_СквознойCore_ПроёмГрунтВоздухИОтчёт_СовпадаютСНезависимымЭталоном()
    {
        var fixture = CalculateFixture();

        Assert.True(fixture.Transmission.IsVerified, string.Join("; ", fixture.Transmission.Errors));
        Assert.True(fixture.GroundLayout.IsVerified, string.Join("; ", fixture.GroundLayout.Problems.Select(problem => problem.Code)));
        Assert.True(fixture.Ground.IsVerified, string.Join("; ", fixture.Ground.Problems.Select(problem => problem.Code)));
        Assert.True(fixture.Air.IsVerified, string.Join("; ", fixture.Air.Problems.Select(problem => problem.Code)));

        Assert.Equal(173.333333333333, fixture.OpaqueWallW, 8);
        Assert.Equal(160.0, fixture.WindowW, 8);
        Assert.Equal(64.0, fixture.GroundLayout.Floors.Single().Zones[0].AreaM2, 6);
        Assert.Equal(32.0, fixture.GroundLayout.Floors.Single().Zones[1].AreaM2, 6);
        Assert.Equal(4.0, fixture.GroundLayout.Floors.Single().Zones[2].AreaM2, 6);
        Assert.Equal(0.0, fixture.GroundLayout.Floors.Single().Zones[3].AreaM2, 6);
        Assert.Equal(1586.65895508, fixture.Ground.Constructions.Single().HeatFlowW.Value, 6);

        var zone = fixture.Air.Zones.Single();
        Assert.Equal(1919.992288413333, zone.TransmissionW.Value, 6);
        Assert.Equal(1344.0, zone.VentilationW.Value, 6);
        Assert.Equal(268.8, zone.InfiltrationW.Value, 6);
        Assert.Equal(3532.792288413333, zone.LocalHeatingW.Value, 6);
        Assert.Equal(zone.LocalHeatingW, fixture.Air.Building.TotalDesignLoadW);

        var report = fixture.Report;
        Assert.Equal(HeatLossReportStatus.Verified, report.Status);
        Assert.Equal("space-101", report.Zones.Single().ZoneId);
        Assert.Equal(zone.TransmissionW, report.Zones.Single().TransmissionW);
        Assert.Equal(zone.VentilationW, report.Zones.Single().VentilationW);
        Assert.Equal(zone.InfiltrationW, report.Zones.Single().InfiltrationW);
        Assert.Equal(zone.LocalHeatingW, report.Zones.Single().LocalHeatingW);
        Assert.Equal(zone.LocalHeatingW, report.Building.TotalDesignLoadW);
        Assert.Equal(3, report.Building.BoundariesVerified);
        Assert.Equal(fixture.GeometryRevision, fixture.Air.GeometryRevision);

        var restored = HeatLossReportSerializer.Deserialize(HeatLossReportSerializer.Serialize(report));
        var zonesCsv = HeatLossReportSerializer.SerializeZonesCsv(report);
        var boundariesCsv = HeatLossReportSerializer.SerializeBoundariesCsv(report);
        Assert.Equal(report.Building.TotalDesignLoadW, restored.Building.TotalDesignLoadW);
        Assert.Equal(report.InputRevision, restored.InputRevision);
        Assert.Contains("space-101;101", zonesCsv, StringComparison.Ordinal);
        Assert.Contains("wall:opaque;space-101", boundariesCsv, StringComparison.Ordinal);
        Assert.Contains("ground-floor;space-101", boundariesCsv, StringComparison.Ordinal);
    }

    [Fact]
    public void I06_ПовторИСменаМатериалаИКлимата_СохраняютГеометриюИПересчитываютИтог()
    {
        var baseline = CalculateFixture();
        var repeated = CalculateFixture();
        var changedMaterial = CalculateFixture(wallResistance: 4.0);
        var changedClimate = CalculateFixture(outdoorTemperatureC: -23.0);

        Assert.Equal(baseline.Transmission.InputRevision, repeated.Transmission.InputRevision);
        Assert.Equal(baseline.Air.InputRevision, repeated.Air.InputRevision);
        Assert.Equal(baseline.Report.InputRevision, repeated.Report.InputRevision);
        Assert.Equal(baseline.GeometryRevision, repeated.GeometryRevision);
        Assert.Equal(baseline.Air.Zones.Single().TotalDesignLoadW, repeated.Air.Zones.Single().TotalDesignLoadW);

        Assert.NotEqual(baseline.Transmission.InputRevision, changedMaterial.Transmission.InputRevision);
        Assert.Equal(baseline.GeometryRevision, changedMaterial.GeometryRevision);
        Assert.Equal(130.0, changedMaterial.OpaqueWallW, 8);
        Assert.Equal(baseline.Report.GeometryRevision, changedMaterial.Report.GeometryRevision);
        Assert.NotEqual(baseline.Report.InputRevision, changedMaterial.Report.InputRevision);

        Assert.NotEqual(baseline.Air.InputRevision, changedClimate.Air.InputRevision);
        Assert.Equal(baseline.GeometryRevision, changedClimate.GeometryRevision);
        Assert.Equal(1444.8, changedClimate.Air.Zones.Single().VentilationW.Value, 6);
        Assert.Equal(288.96, changedClimate.Air.Zones.Single().InfiltrationW.Value, 6);
        Assert.Equal(3797.751710044341, changedClimate.Air.Zones.Single().TotalDesignLoadW.Value, 6);
    }

    [Fact]
    public void I06_СменаТемпературыСоседа_МеняетЗнаковыеПотокиБезПересъёмкиГеометрии()
    {
        var physical = new PhysicalBoundarySnapshot
        {
            PhysicalBoundaryId = "shared-wall",
            ZoneAId = "space-a",
            ZoneBId = "space-b",
            Environment = BoundaryEnvironment.AdjacentZone,
            AdjacentRegime = ThermalRegime.Heated,
            GrossAreaM2 = 10,
            OpaqueNetAreaM2 = 10,
            ConstructionTypeCode = "ВС1",
            GeometryRevision = "shared-geometry-v1",
        };
        var warm = Zone("space-a", 20);
        var cold = Zone("space-b", 15);
        var properties = new List<ThermalPropertySet> { Property("partition", 2.0) };
        var calculator = new HeatingDesignCalculator();
        var first = calculator.Calculate(AdjacentInput(physical, warm, cold, properties));
        var firstRevision = first.InputRevision;

        cold.TemperatureC = 10;
        var second = calculator.Calculate(AdjacentInput(physical, warm, cold, properties));

        Assert.True(first.IsVerified, string.Join("; ", first.Errors));
        Assert.True(second.IsVerified, string.Join("; ", second.Errors));
        Assert.Equal(25.0, first.TransmissionByZoneW["space-a"], 6);
        Assert.Equal(-25.0, first.TransmissionByZoneW["space-b"], 6);
        Assert.Equal(0.0, first.TransmissionByZoneW.Values.Sum(), 6);
        Assert.Equal(50.0, second.TransmissionByZoneW["space-a"], 6);
        Assert.Equal(-50.0, second.TransmissionByZoneW["space-b"], 6);
        Assert.Equal(0.0, second.TransmissionByZoneW.Values.Sum(), 6);
        Assert.NotEqual(firstRevision, second.InputRevision);
        Assert.Equal("shared-geometry-v1", physical.GeometryRevision);
    }

    private static Fixture CalculateFixture(double wallResistance = 3.0, double outdoorTemperatureC = -20.0)
    {
        var physical = new PhysicalBoundarySnapshot
        {
            PhysicalBoundaryId = PhysicalBoundaryIdentity.CreatePhysicalId("document", null, "wall-1", "side-1", "space-101", null),
            ZoneAId = "space-101",
            Environment = BoundaryEnvironment.OutdoorAir,
            AdjacentRegime = ThermalRegime.Unknown,
            FaceKind = BoundaryFaceKind.Side,
            GrossAreaM2 = 15,
            OpeningUnionAreaM2 = 2,
            OpaqueNetAreaM2 = 13,
            FillingAreaM2 = 2,
            ConstructionTypeCode = "НС1",
            SourceElementId = "wall-1",
            SourceDocumentKey = "document",
            PhaseId = "phase-1",
            TransformRevision = "identity",
            IsManuallyConfirmed = true,
            Openings = new List<BoundaryOpeningSnapshot>
            {
                new BoundaryOpeningSnapshot { OpeningId = "window-1", SourceElementId = "window-1" },
            },
        };
        physical.GeometryRevision = PhysicalBoundaryIdentity.CreateGeometryRevision(physical);
        Assert.True(physical.IsComplete);

        var delta = 20.0 - outdoorTemperatureC;
        var opaqueWallW = physical.OpaqueNetAreaM2 / wallResistance * delta;
        var windowW = physical.FillingAreaM2 / 0.5 * delta;
        var transmissionInput = new HeatingDesignInput
        {
            ClimateSource = "Независимая климатическая таблица I-01",
            ClimateRevision = "climate-v1",
            OutdoorTemperatureC = outdoorTemperatureC,
            Zones = new List<ThermalZone> { Zone("space-101", 20) },
            Boundaries = new List<ThermalBoundary>
            {
                Boundary("wall:opaque", "space-101", physical.OpaqueNetAreaM2, "wall", physical),
                Boundary("wall:window-1", "space-101", physical.FillingAreaM2, "window", physical),
            },
            Properties = new List<ThermalPropertySet>
            {
                Property("wall", wallResistance),
                Property("window", 0.5),
            },
        };
        var transmission = new HeatingDesignCalculator().Calculate(transmissionInput);

        var groundLayout = GroundFloorGeometry.Calculate(new GroundFloorLayoutInput
        {
            BuildingId = "building-1",
            GeometryRevision = physical.GeometryRevision,
            BuildingExterior = Rectangle(),
            Floors = new List<GroundFloorSurface>
            {
                new GroundFloorSurface { FloorId = "ground-floor", ZoneId = "space-101", Footprint = Rectangle() },
            },
        });
        var floor = groundLayout.Floors.Single();
        var ground = new Sp50GroundCalculator().CalculateAssembly(new[]
        {
            new GroundConstructionInput
            {
                BoundaryId = floor.FloorId,
                ZoneId = floor.ZoneId,
                Kind = GroundConstructionKind.Floor,
                TemperatureDeltaK = delta,
                Zones = floor.Zones.ToList(),
            },
        });
        var groundW = ground.HeatFlowW ?? throw new InvalidOperationException("Грунтовой эталон не подтверждён.");
        var totalTransmission = transmission.TransmissionByZoneW["space-101"] + groundW;

        var air = new Sp60AirBalanceCalculator().Calculate(AirInput(physical.GeometryRevision, outdoorTemperatureC, totalTransmission));
        var airZone = air.Zones.Single();
        var losses = new HeatLossResult
        {
            HasCalculation = air.IsVerified,
            LossesByRoom = new Dictionary<string, double> { ["101"] = airZone.LocalHeatingW ?? 0.0 },
            LossesBySpace = new Dictionary<string, double> { ["space-101"] = airZone.LocalHeatingW ?? 0.0 },
            TransmissionBySpace = new Dictionary<string, double> { ["space-101"] = airZone.TransmissionW ?? 0.0 },
            VentilationBySpace = new Dictionary<string, double> { ["space-101"] = airZone.LocalVentilationW ?? 0.0 },
            InfiltrationBySpace = new Dictionary<string, double> { ["space-101"] = airZone.InfiltrationW ?? 0.0 },
            BoundaryFlows = new[]
            {
                Flow("wall:opaque", opaqueWallW, delta, "Q = 13 / Rстены × ΔT"),
                Flow("wall:window-1", windowW, delta, "Q = 2 / 0,5 × ΔT"),
                Flow("ground-floor", groundW, delta, "Q = HГ.7 × ΔT"),
            },
        };
        var snapshot = new AnalysisSnapshot
        {
            CreatedUtc = new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc),
            Scope = new AnalysisScope { Kind = AnalysisScopeKind.WholeModel, SpaceCount = 1 },
            PhysicalRows = new[]
            {
                Row("wall:opaque", "НС1", 13, BoundaryEnvironment.OutdoorAir),
                Row("wall:window-1", "ОК1", 2, BoundaryEnvironment.OutdoorAir),
                Row("ground-floor", "ГР1", 100, BoundaryEnvironment.Ground),
            },
            PhysicalBoundaries = new[] { physical },
            Summary = new AnalysisSummary { SpacesDone = 1, SpacesTotal = 1, ConstructionsDone = 3 },
        };
        var rooms = new List<RoomExplication>
        {
            new RoomExplication
            {
                SpaceId = "space-101",
                Number = "101",
                Name = "Сквозная фикстура",
                LevelName = "01",
                Temperature = 20,
                RoomArea = 100,
                SpaceArea = 100,
                Volume = 300,
                Ventilation = 100,
            },
        };
        var metadata = new HeatLossReportMetadata
        {
            ClimateSource = air.Climate.Source,
            ClimateRevision = air.Climate.NormativeRevision,
            OutdoorTemperatureC = outdoorTemperatureC,
            DeltaThresholdK = 4,
            DocumentUniqueId = "document",
            ModelRevision = "model-v1",
            ProfileRevision = "profile-v1",
            ThermalTypes = new List<HeatLossThermalTypeReport>
            {
                new HeatLossThermalTypeReport { TypeCode = "НС1", ResistanceM2KW = wallResistance, Source = "Независимая таблица I-01", Revision = "material-v1", IsConfirmed = true },
                new HeatLossThermalTypeReport { TypeCode = "ОК1", ResistanceM2KW = 0.5, Source = "Независимая таблица I-01", Revision = "material-v1", IsConfirmed = true },
            },
        };

        return new Fixture
        {
            GeometryRevision = physical.GeometryRevision,
            Transmission = transmission,
            GroundLayout = groundLayout,
            Ground = ground,
            Air = air,
            Report = HeatLossReportFactory.Create(snapshot, losses, rooms, metadata),
            OpaqueWallW = opaqueWallW,
            WindowW = windowW,
        };
    }

    private static AirBalanceInput AirInput(string geometryRevision, double outdoorTemperatureC, double transmissionW)
    {
        return new AirBalanceInput
        {
            GeometryRevision = geometryRevision,
            Climate = new ClimateSelection
            {
                LocationId = "integration-site",
                City = "Расчётная площадка",
                Scenario = ClimateScenario.DesignHeating,
                IsConfirmed = true,
                ManualOutdoorTemperatureC = outdoorTemperatureC,
                ManualWindSpeedMPerSecond = 4,
                OverrideSource = "Независимая климатическая таблица I-01",
                OverrideReason = "Синтетическая сквозная фикстура.",
                IsOverrideConfirmed = true,
            },
            AirProperties = new AirPropertiesInput
            {
                DensityKgPerM3 = 1.2,
                HeatCapacityKJPerKgK = 1.0,
                Source = "Независимая таблица I-01",
                Revision = "air-v1",
                IsConfirmed = true,
            },
            TemperatureTemplates = new List<TemperatureTemplateInput>
            {
                new TemperatureTemplateInput
                {
                    TemplateId = "residential-design",
                    PurposeKey = "residential",
                    Scenario = ClimateScenario.DesignHeating,
                    TemperatureC = 20,
                    Source = "ГОСТ 30494-2011; СП 60.13330.2020 п. 5.1",
                    Revision = "temperature-v1",
                    IsConfirmed = true,
                },
            },
            Zones = new List<AirZoneInput>
            {
                new AirZoneInput
                {
                    ZoneId = "space-101",
                    PurposeKey = "residential",
                    Status = AirZoneStatus.Ready,
                    TemperatureTemplateId = "residential-design",
                    HeatingSystemId = "SO-1",
                    TransmissionW = transmissionW,
                    IsVentilationApplicable = true,
                    IsInfiltrationApplicable = true,
                    InfiltrationBalanceMode = InfiltrationBalanceMode.Independent,
                    Flows = new List<AirFlowInput>
                    {
                        new AirFlowInput
                        {
                            FlowId = "supply-100",
                            Kind = AirFlowKind.NaturalOutdoorSupply,
                            VolumeFlowM3PerHour = 100,
                            Source = "Независимая таблица I-01",
                            Revision = "air-v1",
                            IsConfirmed = true,
                        },
                    },
                    InfiltrationPaths = new List<InfiltrationPathInput>
                    {
                        new InfiltrationPathInput
                        {
                            PathId = "independent-20",
                            ManualVolumeFlowM3PerHour = 20,
                            CounterflowHeatFactor = 1,
                            Source = "Независимая таблица инфильтрации I-01",
                            Revision = "infiltration-v1",
                            IsConfirmed = true,
                        },
                    },
                    HeatComponents = new List<ZoneHeatComponentInput>
                    {
                        HeatComponent("materials-zero", HeatComponentKind.Materials),
                        HeatComponent("gains-zero", HeatComponentKind.RegularGains),
                    },
                },
            },
        };
    }

    private static HeatingDesignInput AdjacentInput(
        PhysicalBoundarySnapshot physical,
        ThermalZone warm,
        ThermalZone cold,
        List<ThermalPropertySet> properties)
    {
        return new HeatingDesignInput
        {
            ClimateSource = "Независимая таблица I-06",
            ClimateRevision = "climate-v1",
            OutdoorTemperatureC = -20,
            Zones = new List<ThermalZone> { warm, cold },
            Boundaries = new List<ThermalBoundary>
            {
                AdjacentBoundary(physical.PhysicalBoundaryId + ":a", warm.ZoneId, cold.ZoneId, physical),
                AdjacentBoundary(physical.PhysicalBoundaryId + ":b", cold.ZoneId, warm.ZoneId, physical),
            },
            Properties = properties,
        };
    }

    private static ThermalZone Zone(string id, double temperature) => new ThermalZone
    {
        ZoneId = id,
        SourceUniqueId = id,
        Number = "101",
        Name = id,
        LevelName = "01",
        Purpose = "residential",
        FloorAreaM2 = 100,
        VolumeM3 = 300,
        VentilationM3PerHour = 100,
        TemperatureC = temperature,
        Regime = ThermalRegime.Heated,
        Status = ThermalZoneStatus.Ready,
    };

    private static ThermalPropertySet Property(string id, double resistance) => new ThermalPropertySet
    {
        PropertySetId = id,
        ConstructionTypeKey = id,
        ResistanceM2KW = resistance,
        Source = "Независимая таблица тепловых свойств",
        Revision = "material-v1",
        IsConfirmed = true,
    };

    private static ThermalBoundary Boundary(
        string id,
        string zoneId,
        double area,
        string propertyId,
        PhysicalBoundarySnapshot physical) => new ThermalBoundary
    {
        BoundaryId = id,
        ZoneId = zoneId,
        Environment = physical.Environment,
        AdjacentRegime = physical.AdjacentRegime,
        ConstructionTypeCode = physical.ConstructionTypeCode,
        ThermalPropertySetId = propertyId,
        AreaM2 = area,
        SourceElementId = physical.SourceElementId,
        LinkInstanceId = physical.LinkInstanceId,
        PhaseId = physical.PhaseId,
        IsManuallyConfirmed = true,
        ConfirmationReason = "Сквозная фикстура I-01.",
    };

    private static ThermalBoundary AdjacentBoundary(
        string id,
        string zoneId,
        string adjacentZoneId,
        PhysicalBoundarySnapshot physical) => new ThermalBoundary
    {
        BoundaryId = id,
        ZoneId = zoneId,
        AdjacentZoneId = adjacentZoneId,
        Environment = BoundaryEnvironment.AdjacentZone,
        AdjacentRegime = ThermalRegime.Heated,
        ThermalPropertySetId = "partition",
        AreaM2 = physical.OpaqueNetAreaM2,
        SourceElementId = physical.PhysicalBoundaryId,
        IsManuallyConfirmed = true,
        ConfirmationReason = "Сквозная фикстура I-06.",
    };

    private static ZoneHeatComponentInput HeatComponent(string id, HeatComponentKind kind) => new ZoneHeatComponentInput
    {
        ComponentId = id,
        Kind = kind,
        HeatFlowW = 0,
        Source = "Независимая таблица I-01",
        Revision = "heat-v1",
        IsConfirmed = true,
    };

    private static BoundaryHeatFlow Flow(string id, double heat, double delta, string formula) => new BoundaryHeatFlow
    {
        BoundaryId = id,
        ZoneId = "space-101",
        TemperatureDifferenceK = delta,
        HeatFlowW = heat,
        Formula = formula,
    };

    private static ConstructionRow Row(string id, string type, double area, BoundaryEnvironment environment) => new ConstructionRow
    {
        BoundaryId = id,
        RoomInstanceId = "space-101",
        RoomNumber = "101",
        RoomName = "Сквозная фикстура",
        LevelName = "01",
        TypeCode = type,
        FamilyType = type,
        F = area,
        BoundaryEnvironment = environment,
        SourceElementId = id,
    };

    private static PlanarPolygon Rectangle() => new PlanarPolygon
    {
        Loops = new List<PlanarLoop>
        {
            new PlanarLoop
            {
                Points =
                {
                    new PlanarPoint(0, 0), new PlanarPoint(10, 0),
                    new PlanarPoint(10, 10), new PlanarPoint(0, 10),
                },
            },
        },
    };

    private sealed class Fixture
    {
        public string GeometryRevision { get; set; }
        public HeatingDesignResult Transmission { get; set; }
        public GroundFloorLayoutResult GroundLayout { get; set; }
        public GroundAssemblyResult Ground { get; set; }
        public AirBalanceResult Air { get; set; }
        public HeatLossReportSnapshot Report { get; set; }
        public double OpaqueWallW { get; set; }
        public double WindowW { get; set; }
    }
}
