using System.Collections.Generic;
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
}
