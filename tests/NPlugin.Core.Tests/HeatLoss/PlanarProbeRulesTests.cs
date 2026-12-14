using System.Collections.Generic;
using NPlugin.Core.HeatLoss.Rules;
using Xunit;

namespace NPlugin.Core.Tests.HeatLoss;

public class PlanarProbeRulesTests
{
    [Fact]
    public void НормальРазворачиваетсяЕслиПоложительнаяПробаВнутри()
    {
        Assert.True(PlanarProbeRules.ShouldReverseNormal(
            0.0, 1.0, true, false,
            4.0, 2.0, 4.0, 3.0));
    }

    [Fact]
    public void НормальСохраняетсяЕслиОтрицательнаяПробаВнутри()
    {
        Assert.False(PlanarProbeRules.ShouldReverseNormal(
            0.0, 1.0, false, true,
            4.0, 2.0, 4.0, 3.0));
    }

    [Fact]
    public void НеоднозначныеПробыИспользуютТочкуВнутриПомещения()
    {
        Assert.False(PlanarProbeRules.ShouldReverseNormal(
            1.0, 0.0, false, false,
            4.0, 2.0, 3.0, 2.0));
        Assert.True(PlanarProbeRules.ShouldReverseNormal(
            -1.0, 0.0, true, true,
            4.0, 2.0, 3.0, 2.0));
    }

    [Fact]
    public void ЛучНаходитПервыйПолигонВпереди()
    {
        IReadOnlyList<IReadOnlyList<(double X, double Y)>> polygons = new IReadOnlyList<(double X, double Y)>[]
        {
            new[] { (2.2, -1.0), (3.2, -1.0), (3.2, 1.0), (2.2, 1.0) },
            new[] { (4.0, -1.0), (5.0, -1.0), (5.0, 1.0), (4.0, 1.0) },
        };

        var index = PlanarProbeRules.FindFirstPolygonAlongRay(
            polygons, 0.0, 0.0, 5.0, 0.0, 0.5, 5.5, 0.1, out var hitDistance);

        Assert.Equal(0, index);
        Assert.InRange(hitDistance, 2.1, 2.3);
    }

    [Fact]
    public void ЛучНеНаходитПолигонПозадиИлиЗаПределами()
    {
        IReadOnlyList<IReadOnlyList<(double X, double Y)>> polygons = new IReadOnlyList<(double X, double Y)>[]
        {
            new[] { (-3.0, -1.0), (-2.0, -1.0), (-2.0, 1.0), (-3.0, 1.0) },
            new[] { (4.0, -1.0), (5.0, -1.0), (5.0, 1.0), (4.0, 1.0) },
        };

        var index = PlanarProbeRules.FindFirstPolygonAlongRay(
            polygons, 0.0, 0.0, 1.0, 0.0, 0.5, 3.5, 0.1, out var hitDistance);

        Assert.Equal(-1, index);
        Assert.Equal(0.0, hitDistance);
    }

    [Fact]
    public void ЛучИгнорируетКасаниеТонкогоПолигона()
    {
        IReadOnlyList<IReadOnlyList<(double X, double Y)>> polygons = new IReadOnlyList<(double X, double Y)>[]
        {
            new[] { (2.04, -0.2), (2.08, -0.2), (2.08, 0.2), (2.04, 0.2) },
        };

        var index = PlanarProbeRules.FindFirstPolygonAlongRay(
            polygons, 0.0, 0.0, 1.0, 0.0, 0.5, 3.0, 0.1, out _);

        Assert.Equal(-1, index);
    }
}
