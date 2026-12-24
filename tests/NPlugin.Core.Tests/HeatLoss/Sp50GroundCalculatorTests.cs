using System.Linq;
using NPlugin.Core.HeatLoss.Calc;
using NPlugin.Core.HeatLoss.Domain;
using Xunit;

namespace NPlugin.Core.Tests.HeatLoss;

public class Sp50GroundCalculatorTests
{
    private readonly Sp50GroundCalculator _calculator = new Sp50GroundCalculator();

    [Fact]
    public void Пол10х10_СоответствуетНезависимойТаблицеG02()
    {
        var result = _calculator.Calculate(new GroundConstructionInput
        {
            BoundaryId = "floor-1",
            ZoneId = "zone-1",
            Kind = GroundConstructionKind.Floor,
            TemperatureDeltaK = 40.0,
            Zones =
            {
                new GroundZoneArea { Zone = 1, AreaM2 = 64.0 },
                new GroundZoneArea { Zone = 2, AreaM2 = 32.0 },
                new GroundZoneArea { Zone = 3, AreaM2 = 4.0 },
                new GroundZoneArea { Zone = 4, AreaM2 = 0.0 },
            },
        });

        Assert.True(result.IsVerified);
        Assert.Equal(39.666473877, result.ConductanceWPerK, 9);
        Assert.Equal(1586.65895508, result.HeatFlowW.Value, 8);
        Assert.Equal(100.0 / 39.666473877, result.ReducedResistanceM2KW.Value, 9);
        Assert.Equal("G.15", result.Formula);
        Assert.Equal("G.3", result.BaseResistanceTable);
        Assert.All(result.Zones, zone => Assert.Equal(0.0, zone.InsulationResistanceM2KW));
    }

    [Fact]
    public void УтеплениеИТеплопроводностьГрунта_ПрименяютсяККаждойЗонеГ18()
    {
        var result = _calculator.Calculate(new GroundConstructionInput
        {
            BoundaryId = "wall-1",
            ZoneId = "zone-1",
            Kind = GroundConstructionKind.Wall,
            SoilConductivityWPerMK = 2.0,
            SoilSource = "geology-report",
            SoilRevision = "rev-1",
            IsSoilConfirmed = true,
            InsulationThicknessM = 0.1,
            InsulationConductivityWPerMK = 0.04,
            InsulationSource = "layer-schedule",
            InsulationRevision = "rev-2",
            IsInsulationConfirmed = true,
            Zones = { new GroundZoneArea { Zone = 1, AreaM2 = 8.0 } },
        });

        var zone = Assert.Single(result.Zones);
        Assert.True(result.IsVerified);
        Assert.Equal(0.8, zone.SoilCorrectionFactor, 12);
        Assert.Equal(2.5, zone.InsulationResistanceM2KW, 12);
        Assert.Equal(1.05 * 0.8 + 2.5, zone.ResistanceM2KW, 12);
        Assert.Equal(8.0 / 3.34, result.ConductanceWPerK, 12);
        Assert.Equal("G.17", result.Formula);
        Assert.Equal("G.4", result.BaseResistanceTable);
        Assert.Equal("layer-schedule", result.InsulationSource);
        Assert.Equal("rev-2", result.InsulationRevision);
        Assert.Equal(0.1, result.InsulationThicknessM);
    }

    [Fact]
    public void Примыкание_УчитываетсяОднократноВСборкеПолаИСтены()
    {
        var groundJunction = Junction("joint-ground", GroundJunctionKind.GroundLevel, 0.1, 10.0);
        var floorWallJunction = Junction("joint-floor-wall", GroundJunctionKind.FloorWall, 0.2, 5.0);
        var floor = new GroundConstructionInput
        {
            BoundaryId = "floor",
            ZoneId = "zone-1",
            Kind = GroundConstructionKind.Floor,
            TemperatureDeltaK = 40.0,
            Zones = { new GroundZoneArea { Zone = 1, AreaM2 = 10.0 } },
            Junctions = { groundJunction, floorWallJunction },
        };
        var wall = new GroundConstructionInput
        {
            BoundaryId = "wall",
            ZoneId = "zone-1",
            Kind = GroundConstructionKind.Wall,
            TemperatureDeltaK = 40.0,
            Zones = { new GroundZoneArea { Zone = 1, AreaM2 = 10.0 } },
            Junctions = { Junction("joint-ground", GroundJunctionKind.GroundLevel, 0.1, 10.0) },
        };

        var result = _calculator.CalculateAssembly(new[] { floor, wall });

        Assert.True(result.IsVerified);
        Assert.Equal(10.0 / 2.1 + 1.0 + 1.0 + 10.0 / 1.05, result.ConductanceWPerK, 10);
        Assert.Equal(result.ConductanceWPerK * 40.0, result.HeatFlowW.Value, 10);
        Assert.False(result.Constructions[1].Junctions[0].IsIncluded);
        Assert.Equal("AlreadyIncluded", result.Constructions[1].Junctions[0].ExclusionReason);
        Assert.Equal(1, result.Constructions.SelectMany(item => item.Junctions)
            .Count(item => item.JunctionId == "joint-ground" && item.IsIncluded));
    }

    [Fact]
    public void КонфликтОдногоJunctionId_БлокируетПодтверждение()
    {
        var first = new GroundConstructionInput
        {
            BoundaryId = "floor-a",
            ZoneId = "zone-a",
            Zones = { new GroundZoneArea { Zone = 1, AreaM2 = 10.0 } },
            Junctions = { Junction("joint", GroundJunctionKind.GroundLevel, 0.1, 10.0) },
        };
        var second = new GroundConstructionInput
        {
            BoundaryId = "floor-b",
            ZoneId = "zone-b",
            Zones = { new GroundZoneArea { Zone = 1, AreaM2 = 10.0 } },
            Junctions = { Junction("joint", GroundJunctionKind.GroundLevel, 0.3, 10.0) },
        };

        var result = _calculator.CalculateAssembly(new[] { first, second });

        Assert.False(result.IsVerified);
        Assert.Contains(result.Problems, problem => problem.Code == "ConflictingGroundJunction");
        Assert.Equal(20.0 / 2.1 + 1.0, result.ConductanceWPerK, 10);
    }

    [Fact]
    public void ОтсутствиеХарактеристикУтепления_НеПревращаетсяВПодтверждённыйНоль()
    {
        var result = _calculator.Calculate(new GroundConstructionInput
        {
            BoundaryId = "floor-insulated",
            ZoneId = "zone-1",
            InsulationThicknessM = 0.1,
            Zones = { new GroundZoneArea { Zone = 1, AreaM2 = 10.0 } },
        });

        Assert.False(result.IsVerified);
        Assert.Contains(result.Problems, problem => problem.Code == "MissingInsulationConductivity");
        Assert.Contains(result.Problems, problem => problem.Code == "UnconfirmedInsulation");
        Assert.Equal(0.0, result.InsulationResistanceM2KW);
    }

    [Fact]
    public void НулевоеУтепление_НеТребуетВыдуманнойТеплопроводности()
    {
        var result = _calculator.Calculate(new GroundConstructionInput
        {
            BoundaryId = "boundary-1",
            ZoneId = "zone-1",
            Zones = { new GroundZoneArea { Zone = 1, AreaM2 = 10.0 } },
            InsulationThicknessM = 0.0,
        });

        Assert.True(result.IsVerified);
        Assert.Equal(0.0, result.InsulationResistanceM2KW);
    }

    [Fact]
    public void ПользовательскийГрунт_ТребуетПодтверждения()
    {
        var result = _calculator.Calculate(new GroundConstructionInput
        {
            BoundaryId = "boundary-soil",
            ZoneId = "zone-1",
            SoilConductivityWPerMK = 1.8,
            Zones = { new GroundZoneArea { Zone = 1, AreaM2 = 10.0 } },
        });

        Assert.False(result.IsVerified);
        Assert.Contains(result.Problems, problem => problem.Code == "UnconfirmedSoil");
    }

    [Fact]
    public void ЗнаковыйПерепад_СохраняетсяВТепловомПотоке()
    {
        var result = _calculator.Calculate(new GroundConstructionInput
        {
            BoundaryId = "boundary-signed",
            ZoneId = "zone-1",
            TemperatureDeltaK = -5.0,
            Zones = { new GroundZoneArea { Zone = 1, AreaM2 = 10.0 } },
        });

        Assert.Equal(-10.0 / 2.1 * 5.0, result.HeatFlowW.Value, 12);
    }

    [Fact]
    public void ПовторBoundaryId_БлокируетСборку()
    {
        var first = new GroundConstructionInput
        {
            BoundaryId = "same",
            ZoneId = "zone-a",
            Zones = { new GroundZoneArea { Zone = 1, AreaM2 = 5.0 } },
        };
        var second = new GroundConstructionInput
        {
            BoundaryId = "same",
            ZoneId = "zone-b",
            Zones = { new GroundZoneArea { Zone = 1, AreaM2 = 5.0 } },
        };

        var result = _calculator.CalculateAssembly(new[] { first, second });

        Assert.False(result.IsVerified);
        Assert.Contains(result.Problems, problem => problem.Code == "DuplicateGroundBoundaryId");
    }

    [Fact]
    public void ОтсутствиеИдентификаторов_БлокируетПодтверждение()
    {
        var result = _calculator.Calculate(new GroundConstructionInput
        {
            Zones = { new GroundZoneArea { Zone = 1, AreaM2 = 5.0 } },
        });

        Assert.False(result.IsVerified);
        Assert.Contains(result.Problems, problem => problem.Code == "MissingGroundIdentity");
    }

    private static GroundLinearJunction Junction(string id, GroundJunctionKind kind, double psi, double length) =>
        new GroundLinearJunction
        {
            JunctionId = id,
            Kind = kind,
            PsiWPerMK = psi,
            LengthM = length,
            Source = "SP230-node-table",
            Revision = "2022",
            IsConfirmed = true,
        };
}
