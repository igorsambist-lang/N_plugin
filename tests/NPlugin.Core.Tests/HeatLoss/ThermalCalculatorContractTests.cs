using System;
using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.HeatLoss.Calc;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Rules;
using Xunit;

namespace NPlugin.Core.Tests.HeatLoss;

public class ThermalCalculatorContractTests
{
    [Fact]
    public void НаружнаяСтена_200Вт_БезДобавкиНаРумб()
    {
        var result = Calculate(Zone("space-1", "101", 20), Boundary("wall-1", "space-1"));

        Assert.True(result.IsVerified);
        Assert.Equal(200.0, result.LossesBySpace["space-1"], 6);
        Assert.Equal("Q = A / Rпр × ΔT", result.BoundaryFlows.Single().Formula);
    }

    [Theory]
    [InlineData("ПТ1", 5.0, 80.0)]
    [InlineData("ПР1", 4.0, 100.0)]
    public void КровляИПерекрытие_НеТребуютРумба(string type, double resistance, double expected)
    {
        var calc = new Sp50HeatLossCalculator { TOut = -20 };
        calc.TypeParamsByCode[type] = new Sp50HeatLossCalculator.TypeParams { R = resistance };
        var input = new HeatLossInput
        {
            Rooms = new[] { new RoomExplication { SpaceId = "space-1", Number = "1", Temperature = 20 } },
            GeometryRows = new[]
            {
                new ConstructionRow
                {
                    RoomInstanceId = "space-1", RoomNumber = "1", TypeCode = type,
                    F = 10, Count = 1, ClassName = "наружная", Orientation = null,
                },
            },
        };

        var result = calc.Calculate(input);

        Assert.True(result.IsVerified);
        Assert.Equal(expected, result.LossesBySpace["space-1"], 6);
    }

    [Fact]
    public void ВнутренняяГраница_ТемператураСоседаИДваЗнаковыхПотока()
    {
        var warm = Zone("space-a", "A", 20);
        var cold = Zone("space-b", "B", 15);
        var fromWarm = Boundary("common-a", "space-a", BoundaryEnvironment.AdjacentZone);
        fromWarm.AdjacentZoneId = cold.ZoneId;
        var fromCold = Boundary("common-b", "space-b", BoundaryEnvironment.AdjacentZone);
        fromCold.AdjacentZoneId = warm.ZoneId;

        var result = Calculate(new[] { warm, cold }, new[] { fromWarm, fromCold });

        Assert.True(result.IsVerified);
        Assert.Equal(25.0, result.LossesBySpace["space-a"], 6);
        Assert.Equal(-25.0, result.LossesBySpace["space-b"], 6);
        Assert.Equal(0.0, result.LossesBySpace.Values.Sum(), 6);
        Assert.Equal(5.0, result.BoundaryFlows.Single(flow => flow.ZoneId == "space-a").TemperatureDifferenceK.Value, 6);
    }

    [Theory]
    [InlineData(3.9, 0.0)]
    [InlineData(4.0, 0.0)]
    [InlineData(4.1, 20.5)]
    [InlineData(5.0, 25.0)]
    public void ВнутреннийПерепад_ТочнаяГраница4К(double delta, double expected)
    {
        var zone = Zone("space-a", "A", 20);
        var boundary = Boundary("internal", "space-a", BoundaryEnvironment.AdjacentZone);
        boundary.AdjacentTemperatureC = 20 - delta;

        var result = Calculate(zone, boundary);

        Assert.True(result.IsVerified);
        Assert.Equal(expected, result.LossesBySpace["space-a"], 6);
    }

    [Fact]
    public void ПовторяющийсяНомер_ДваSpaceIdИ350Вт()
    {
        var calc = new Sp50HeatLossCalculator { TOut = -20 };
        calc.TypeParamsByCode["НС1"] = new Sp50HeatLossCalculator.TypeParams { R = 2 };
        var input = new HeatLossInput
        {
            Rooms = new[]
            {
                new RoomExplication { SpaceId = "space-a", Number = "101", Temperature = 20 },
                new RoomExplication { SpaceId = "space-b", Number = "101", Temperature = 10 },
            },
            GeometryRows = new[]
            {
                LegacyRow("space-a", "101"),
                LegacyRow("space-b", "101"),
            },
        };

        var result = calc.Calculate(input);

        Assert.True(result.IsVerified);
        Assert.Equal(2, result.LossesBySpace.Count);
        Assert.Equal(200.0, result.LossesBySpace["space-a"], 6);
        Assert.Equal(150.0, result.LossesBySpace["space-b"], 6);
        Assert.Equal(350.0, result.LossesByRoom["101"], 6);
    }

    [Fact]
    public void ПовторяющийсяНомерБезSpaceId_БлокируетПодтверждение()
    {
        var calc = new Sp50HeatLossCalculator { TOut = -20 };
        calc.TypeParamsByCode["НС1"] = new Sp50HeatLossCalculator.TypeParams { R = 2 };
        var row = LegacyRow(null, "101");
        var input = new HeatLossInput
        {
            Rooms = new[]
            {
                new RoomExplication { SpaceId = "space-a", Number = "101", Temperature = 20 },
                new RoomExplication { SpaceId = "space-b", Number = "101", Temperature = 10 },
            },
            GeometryRows = new[] { row },
        };

        var result = calc.Calculate(input);

        Assert.False(result.HasCalculation);
        Assert.Contains(result.Errors, error => error.Code == "AmbiguousRoomNumber");
    }

    [Fact]
    public void СтенаИОкно_ЧистаяПлощадьИ333_33Вт()
    {
        var wall = Boundary("wall", "space-a");
        wall.AreaM2 = 13;
        wall.ResistanceM2KW = 3;
        var window = Boundary("window", "space-a");
        window.AreaM2 = 2;
        window.ResistanceM2KW = 0.5;

        var result = Calculate(Zone("space-a", "1", 20), wall, window);

        Assert.True(result.IsVerified);
        Assert.Equal(160.0, result.BoundaryFlows.Single(flow => flow.BoundaryId == "window").HeatFlowW.Value, 6);
        Assert.Equal(333.333333, result.LossesBySpace["space-a"], 5);
    }

    [Fact]
    public void ЛинейноеВключение_ТолькоЭлементныйМетод()
    {
        var boundary = Boundary("linear", "space-a");
        boundary.CalculationMethod = ThermalCalculationMethod.Elemental;
        boundary.LinearPsiWPerMK = 0.1;
        boundary.LinearLengthM = 10;

        var result = Calculate(Zone("space-a", "1", 20), boundary);

        Assert.True(result.IsVerified);
        Assert.Equal(240.0, result.LossesBySpace["space-a"], 6);
        Assert.Contains("ΣψL", result.BoundaryFlows.Single().Formula);
    }

    [Fact]
    public void ПриведённоеRИPsi_ПовторныйУчётЗаблокирован()
    {
        var boundary = Boundary("linear", "space-a");
        boundary.LinearPsiWPerMK = 0.1;
        boundary.LinearLengthM = 10;

        var result = Calculate(Zone("space-a", "1", 20), boundary);

        Assert.False(result.HasCalculation);
        Assert.Contains(result.Errors, error => error.Code == "DuplicateThermalInclusion");
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void НекорректноеR_ОшибкаВместоЛожногоНуля(double resistance)
    {
        var boundary = Boundary("invalid-r", "space-a");
        boundary.ResistanceM2KW = resistance;

        var result = Calculate(Zone("space-a", "1", 20), boundary);

        Assert.False(result.HasCalculation);
        Assert.Contains(result.Errors, error => error.Code == "InvalidResistance");
        Assert.Null(result.BoundaryFlows.Single().HeatFlowW);
    }

    [Fact]
    public void ОтсутствующееR_ОшибкаВместоВыполненногоНуля()
    {
        var boundary = Boundary("missing-r", "space-a");
        boundary.ResistanceM2KW = null;

        var result = Calculate(Zone("space-a", "1", 20), boundary);

        Assert.False(result.HasCalculation);
        Assert.Contains(result.Errors, error => error.Code == "InvalidResistance");
    }

    [Fact]
    public void НеизвестнаяСреда_БлокируетРасчёт()
    {
        var boundary = Boundary("unknown", "space-a", BoundaryEnvironment.Unknown);

        var result = Calculate(Zone("space-a", "1", 20), boundary);

        Assert.False(result.HasCalculation);
        Assert.Contains(result.Errors, error => error.Code == "UnknownEnvironment");
    }

    [Fact]
    public void ОтсутствующаяТемпература_БлокируетРасчёт()
    {
        var result = Calculate(Zone("space-a", "1", null), Boundary("wall", "space-a"));

        Assert.False(result.HasCalculation);
        Assert.Contains(result.Errors, error => error.Code == "MissingZoneTemperature");
    }

    [Fact]
    public void Вентиляция_100М3Ч_Плотность1_2_1344ВтОтдельноОтИнфильтрации()
    {
        var zone = Zone("space-a", "1", 20);
        zone.VentilationM3PerHour = 100;
        var calc = new Sp50HeatLossCalculator
        {
            TOut = -20,
            InfiltrationFromVentilation = true,
            AirDensityKgPerM3 = 1.2,
            AirHeatCapacityKJPerKgK = 1.0,
        };

        var result = calc.Calculate(new HeatLossInput { Zones = new[] { zone } });

        Assert.True(result.IsVerified);
        Assert.Equal(0.0, result.TransmissionBySpace["space-a"], 6);
        Assert.Equal(1344.0, result.VentilationBySpace["space-a"], 6);
        Assert.Equal(0.0, result.InfiltrationBySpace["space-a"], 6);
        Assert.Equal(1344.0, result.LossesBySpace["space-a"], 6);
    }

    [Fact]
    public void ПовторныйРасчёт_НаТомЖеВходе_Идентичен()
    {
        var input = new HeatLossInput
        {
            Zones = new[] { Zone("space-a", "1", 20) },
            Boundaries = new[] { Boundary("wall", "space-a") },
        };
        var calc = new Sp50HeatLossCalculator { TOut = -20 };

        var first = calc.Calculate(input);
        var second = calc.Calculate(input);

        Assert.Equal(first.LossesBySpace["space-a"], second.LossesBySpace["space-a"], 8);
        Assert.Equal(first.BoundaryFlows.Single().HeatFlowW, second.BoundaryFlows.Single().HeatFlowW);
    }

    [Fact]
    public void ИзменениеТемпературыСоседа_ИспользуетАктуальныйСнимокБезПересъёмкиГеометрии()
    {
        var warm = Zone("space-a", "A", 20);
        var cold = Zone("space-b", "B", 15);
        var boundary = Boundary("common-a", "space-a", BoundaryEnvironment.AdjacentZone);
        boundary.AdjacentZoneId = cold.ZoneId;
        boundary.AdjacentTemperatureC = 15;
        var calc = new Sp50HeatLossCalculator { TOut = -20 };
        var input = new HeatLossInput
        {
            Zones = new[] { warm, cold },
            Boundaries = new[] { boundary },
        };

        var first = calc.Calculate(input);
        cold.TemperatureC = 10;
        var second = calc.Calculate(input);

        Assert.Equal(25.0, first.LossesBySpace["space-a"], 6);
        Assert.Equal(50.0, second.LossesBySpace["space-a"], 6);
        Assert.Equal(25.0, first.BoundaryFlows.Single().HeatFlowW.Value, 6);
        Assert.Equal(15.0, boundary.AdjacentTemperatureC.Value, 6);
    }

    [Fact]
    public void СоседВнеВыборки_ИспользуетПодтверждённуюТемпературуГраницы()
    {
        var boundary = Boundary("common-a", "space-a", BoundaryEnvironment.AdjacentZone);
        boundary.AdjacentZoneId = "space-outside-selection";
        boundary.AdjacentTemperatureC = 10;

        var result = Calculate(Zone("space-a", "A", 20), boundary);

        Assert.True(result.IsVerified);
        Assert.Equal(50.0, result.LossesBySpace["space-a"], 6);
    }

    [Fact]
    public void ГрунтБезПринятогоМодуля_БлокируетсяВместоРасчётаКакНаружныйВоздух()
    {
        var boundary = Boundary("ground", "space-a", BoundaryEnvironment.Ground);

        var result = Calculate(Zone("space-a", "A", 20), boundary);

        Assert.False(result.HasCalculation);
        Assert.Contains(result.Errors, error => error.Code == "GroundModuleRequired");
        Assert.Null(result.BoundaryFlows.Single().HeatFlowW);
    }

    [Fact]
    public void ДублированныйBoundaryId_НеПереименовываетсяИБлокируетРасчёт()
    {
        var first = new ConstructionSegment
        {
            RoomInstanceId = "space-a", RoomNumber = "101", TypeCode = "НС1",
            ClassName = "наружная", FOverride = 10, BoundaryId = "duplicate",
        };
        var second = new ConstructionSegment
        {
            RoomInstanceId = "space-a", RoomNumber = "101", TypeCode = "НС1",
            ClassName = "наружная", FOverride = 10, BoundaryId = "duplicate",
        };
        var rows = ResultsAggregator.PhysicalRows(new[] { first, second });
        var calc = new Sp50HeatLossCalculator { TOut = -20 };
        calc.TypeParamsByCode["НС1"] = new Sp50HeatLossCalculator.TypeParams { R = 2 };

        var result = calc.Calculate(new HeatLossInput
        {
            Rooms = new[] { new RoomExplication { SpaceId = "space-a", Number = "101", Temperature = 20 } },
            GeometryRows = rows,
        });

        Assert.Equal(2, rows.Count(row => row.BoundaryId == "duplicate"));
        Assert.False(result.HasCalculation);
        Assert.Contains(result.Errors, error => error.Code == "DuplicateBoundaryId"
            && error.ZoneId == "space-a" && error.BoundaryId == "duplicate");
    }

    [Fact]
    public void ВерсионированныйКонтракт_СериализуетсяСФизическимиЕдиницами()
    {
        var input = new HeatingDesignInput
        {
            OutdoorTemperatureC = -20,
            Zones = new List<ThermalZone> { Zone("space-a", "1", 20) },
            Boundaries = new List<ThermalBoundary> { Boundary("wall", "space-a") },
        };

        var json = System.Text.Json.JsonSerializer.Serialize(input);
        var restored = System.Text.Json.JsonSerializer.Deserialize<HeatingDesignInput>(json);

        Assert.Equal(1, restored.ContractVersion);
        Assert.Equal(1, restored.Zones.Single().ContractVersion);
        Assert.Equal(1, restored.Boundaries.Single().ContractVersion);
        Assert.Equal(10.0, restored.Boundaries.Single().AreaM2, 6);
    }

    private static HeatLossResult Calculate(ThermalZone zone, params ThermalBoundary[] boundaries)
    {
        return Calculate(new[] { zone }, boundaries);
    }

    private static HeatLossResult Calculate(IEnumerable<ThermalZone> zones, IEnumerable<ThermalBoundary> boundaries)
    {
        return new Sp50HeatLossCalculator { TOut = -20 }.Calculate(new HeatLossInput
        {
            Zones = zones.ToList(),
            Boundaries = boundaries.ToList(),
        });
    }

    private static ThermalZone Zone(string id, string number, double? temperature)
    {
        return new ThermalZone
        {
            ZoneId = id,
            SourceUniqueId = id,
            Number = number,
            TemperatureC = temperature,
            Status = ThermalZoneStatus.Ready,
        };
    }

    private static ThermalBoundary Boundary(string id, string zoneId, BoundaryEnvironment environment = BoundaryEnvironment.OutdoorAir)
    {
        return new ThermalBoundary
        {
            BoundaryId = id,
            ZoneId = zoneId,
            Environment = environment,
            AreaM2 = 10,
            ResistanceM2KW = 2,
        };
    }

    private static ConstructionRow LegacyRow(string spaceId, string number)
    {
        return new ConstructionRow
        {
            RoomInstanceId = spaceId,
            RoomNumber = number,
            TypeCode = "НС1",
            Orientation = Rumb.S,
            ClassName = "наружная",
            F = 10,
            Count = 1,
        };
    }
}
