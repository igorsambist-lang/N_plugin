using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.HeatLoss.Calc;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Rules;
using Xunit;

namespace NPlugin.Core.Tests.HeatLoss;

public class GroundFloorGeometryTests
{
    [Fact]
    public void Пол10х10_ПлощадиЗон64_32_4_0()
    {
        var result = GroundFloorGeometry.Calculate(Layout(0.0,
            Surface("floor", "zone", Rectangle(0.0, 0.0, 10.0, 10.0))));

        Assert.True(result.IsVerified, string.Join("; ", result.Problems.Select(problem => problem.Code + ":" + problem.Message)));
        Assert.Equal(40.0, result.ExteriorPerimeterM, 8);
        AssertAreas(result.Floors[0], 64.0, 32.0, 4.0, 0.0);
        Assert.Equal(100.0, result.Floors[0].InsideBuildingAreaM2, 6);
    }

    [Fact]
    public void Пол10х10_ГеометрияИФормулыДаютЭталонG02()
    {
        var layout = GroundFloorGeometry.Calculate(Layout(0.0,
            Surface("floor", "zone", Rectangle(0.0, 0.0, 10.0, 10.0))));
        var floor = layout.Floors[0];
        var result = new Sp50GroundCalculator().Calculate(new GroundConstructionInput
        {
            BoundaryId = floor.FloorId,
            ZoneId = floor.ZoneId,
            Kind = GroundConstructionKind.Floor,
            TemperatureDeltaK = 40.0,
            Zones = floor.Zones.ToList(),
        });

        Assert.True(result.IsVerified, string.Join("; ", result.Problems.Select(problem => problem.Code + ":" + problem.Message)));
        Assert.Equal(39.666473877, result.ConductanceWPerK, 7);
        Assert.Equal(1586.65895508, result.HeatFlowW.Value, 6);
    }

    [Fact]
    public void ДваСмежныхПомещения_ВнутренняяСтенаНеСоздаётЗоны()
    {
        var result = GroundFloorGeometry.Calculate(Layout(0.0,
            Surface("left", "zone-a", Rectangle(0.0, 0.0, 5.0, 10.0)),
            Surface("right", "zone-b", Rectangle(5.0, 0.0, 10.0, 10.0))));

        Assert.True(result.IsVerified, string.Join("; ", result.Problems.Select(problem => problem.Code + ":" + problem.Message)));
        AssertAreas(result.Floors[0], 32.0, 16.0, 2.0, 0.0);
        AssertAreas(result.Floors[1], 32.0, 16.0, 2.0, 0.0);
        for (var zone = 0; zone < 4; zone++)
        {
            var total = result.Floors.Sum(floor => floor.Zones[zone].AreaM2);
            var expected = new[] { 64.0, 32.0, 4.0, 0.0 }[zone];
            Assert.Equal(expected, total, 6);
        }
    }

    [Fact]
    public void ЗаглублённыйПол_ПерваяДвухметроваяПолосаВключаетПоловинуСтены()
    {
        var result = GroundFloorGeometry.Calculate(Layout(2.0,
            Surface("floor", "zone", Rectangle(0.0, 0.0, 10.0, 10.0))));

        Assert.True(result.IsVerified, string.Join("; ", result.Problems.Select(problem => problem.Code + ":" + problem.Message)));
        AssertAreas(result.Floors[0], 36.0, 48.0, 16.0, 0.0);
    }

    [Fact]
    public void ВнутреннийКонтур_СохраняетФактическуюПлощадьИДобавляетПолосыУДвора()
    {
        var building = Rectangle(0.0, 0.0, 10.0, 10.0);
        building.Loops.Add(new PlanarLoop
        {
            IsHole = true,
            Points =
            {
                new PlanarPoint(4.0, 4.0), new PlanarPoint(6.0, 4.0),
                new PlanarPoint(6.0, 6.0), new PlanarPoint(4.0, 6.0),
            },
        });
        var floor = Surface("floor", "zone", Rectangle(0.0, 0.0, 10.0, 10.0));
        floor.Footprint.Loops.Add(new PlanarLoop
        {
            IsHole = true,
            Points =
            {
                new PlanarPoint(4.0, 4.0), new PlanarPoint(6.0, 4.0),
                new PlanarPoint(6.0, 6.0), new PlanarPoint(4.0, 6.0),
            },
        });
        var input = Layout(0.0, floor);
        input.BuildingExterior = building;

        var result = GroundFloorGeometry.Calculate(input);

        Assert.True(result.IsVerified, string.Join("; ", result.Problems.Select(problem => problem.Code + ":" + problem.Message))
            + "; floor=" + result.Floors[0].FloorAreaM2 + ", inside=" + result.Floors[0].InsideBuildingAreaM2);
        Assert.Equal(96.0, result.Floors[0].FloorAreaM2, 8);
        Assert.Equal(96.0, result.Floors[0].InsideBuildingAreaM2, 5);
        Assert.Equal(48.0, result.ExteriorPerimeterM, 8);
        Assert.True(result.Floors[0].Zones[0].AreaM2 > 64.0);
    }

    [Fact]
    public void ПолВнеЗдания_БлокируетПодтверждение()
    {
        var result = GroundFloorGeometry.Calculate(Layout(0.0,
            Surface("floor", "zone", Rectangle(2.0, 0.0, 12.0, 10.0))));

        Assert.False(result.IsVerified);
        Assert.Contains(result.Problems, problem => problem.Code == "FloorOutsideBuilding");
        Assert.Equal(80.0, result.Floors[0].InsideBuildingAreaM2, 5);
    }

    [Fact]
    public void ПересекающиесяПолы_НеДаютДвойногоПодтверждённогоУчёта()
    {
        var result = GroundFloorGeometry.Calculate(Layout(0.0,
            Surface("floor-a", "zone-a", Rectangle(0.0, 0.0, 6.0, 10.0)),
            Surface("floor-b", "zone-b", Rectangle(4.0, 0.0, 10.0, 10.0))));

        Assert.False(result.IsVerified);
        Assert.Contains(result.Problems, problem => problem.Code == "OverlappingGroundFloors");
    }

    private static GroundFloorLayoutInput Layout(double buriedHeight, params GroundFloorSurface[] floors) =>
        new GroundFloorLayoutInput
        {
            BuildingId = "building-1",
            GeometryRevision = "geometry-rev-1",
            BuildingExterior = Rectangle(0.0, 0.0, 10.0, 10.0),
            AverageBuriedWallHeightM = buriedHeight,
            Floors = floors.ToList(),
        };

    private static GroundFloorSurface Surface(string id, string zoneId, PlanarPolygon polygon) =>
        new GroundFloorSurface { FloorId = id, ZoneId = zoneId, Footprint = polygon };

    private static PlanarPolygon Rectangle(double x0, double y0, double x1, double y1) =>
        new PlanarPolygon
        {
            Loops = new List<PlanarLoop>
            {
                new PlanarLoop
                {
                    Points =
                    {
                        new PlanarPoint(x0, y0), new PlanarPoint(x1, y0),
                        new PlanarPoint(x1, y1), new PlanarPoint(x0, y1),
                    },
                },
            },
        };

    private static void AssertAreas(GroundFloorAreaResult result, double first, double second, double third, double fourth)
    {
        var expected = new[] { first, second, third, fourth };
        Assert.Equal(4, result.Zones.Count);
        for (var i = 0; i < 4; i++)
            Assert.Equal(expected[i], result.Zones[i].AreaM2, 5);
    }
}
