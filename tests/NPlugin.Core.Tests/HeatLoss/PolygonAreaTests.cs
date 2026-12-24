using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Rules;
using Xunit;

namespace NPlugin.Core.Tests.HeatLoss;

public class PolygonAreaTests
{
    [Fact]
    public void Прямоугольник()
    {
        var area = PolygonArea.Shoelace(new[] { (0.0, 0.0), (4.0, 0.0), (4.0, 3.0), (0.0, 3.0) });

        Assert.Equal(12.0, area, 6);
    }

    [Fact]
    public void КвадратПротивЧасовойИПоЧасовой_Одинаково()
    {
        var ccw = PolygonArea.Shoelace(new[] { (0.0, 0.0), (2.0, 0.0), (2.0, 2.0), (0.0, 2.0) });
        var cw = PolygonArea.Shoelace(new[] { (0.0, 0.0), (0.0, 2.0), (2.0, 2.0), (2.0, 0.0) });

        Assert.Equal(ccw, cw, 6);
        Assert.Equal(4.0, ccw, 6);
    }

    [Fact]
    public void Треугольник()
    {
        var area = PolygonArea.Shoelace(new[] { (0.0, 0.0), (4.0, 0.0), (0.0, 3.0) });

        Assert.Equal(6.0, area, 6);
    }

    [Fact]
    public void МеньшеТрёхТочек_Ноль()
    {
        Assert.Equal(0.0, PolygonArea.Shoelace(new[] { (0.0, 0.0), (1.0, 1.0) }));
        Assert.Equal(0.0, PolygonArea.Shoelace(new (double, double)[0]));
    }

    [Fact]
    public void DisconnectedWallContoursAreNotOpenings()
    {
        var polygon = Rect(0,0,4,4);
        polygon.Loops.AddRange(Rect(6,0,8,2).Loops);
        polygon.Loops.AddRange(Rect(1,1,2,2).Loops);
        PlanarPolygonGeometry.ClassifyLoops(polygon);
        Assert.Equal(new[] { false,false,true }, polygon.Loops.Select(loop=>loop.IsHole));
        Assert.Equal(19, PlanarPolygonGeometry.Area(polygon), 8);
    }

    private static PlanarPolygon Rect(double x0,double y0,double x1,double y1) => new PlanarPolygon { Loops=new List<PlanarLoop> { new PlanarLoop { Points=new List<PlanarPoint>{new PlanarPoint(x0,y0),new PlanarPoint(x1,y0),new PlanarPoint(x1,y1),new PlanarPoint(x0,y1)} } } };
}
