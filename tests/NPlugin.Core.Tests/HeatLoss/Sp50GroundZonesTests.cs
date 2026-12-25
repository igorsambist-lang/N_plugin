using System;
using NPlugin.Core.HeatLoss.Rules;
using Xunit;

namespace NPlugin.Core.Tests.HeatLoss;

public class Sp50GroundZonesTests
{
    [Theory]
    [InlineData(0.0, 0.0, 1)]
    [InlineData(1.99, 0.0, 1)]
    [InlineData(2.0, 0.0, 2)]
    [InlineData(3.99, 0.0, 2)]
    [InlineData(4.0, 0.0, 3)]
    [InlineData(5.99, 0.0, 3)]
    [InlineData(6.0, 0.0, 4)]
    [InlineData(100.0, 0.0, 4)]
    public void ZoneAt_ПолосыПо2Метра(double distance, double buriedHeight, int expectedZone)
    {
        Assert.Equal(expectedZone, Sp50GroundZones.ZoneAt(distance, buriedHeight));
    }

    [Theory]
    [InlineData(0.0, 2.0, 1)]
    [InlineData(0.99, 2.0, 1)]
    [InlineData(1.0, 2.0, 2)]
    [InlineData(2.99, 2.0, 2)]
    [InlineData(3.0, 2.0, 3)]
    [InlineData(4.99, 2.0, 3)]
    [InlineData(5.0, 2.0, 4)]
    [InlineData(0.0, 4.0, 2)]
    [InlineData(0.0, 12.0, 4)]
    public void ZoneAt_ЗаглублённыйПолУчитываетПутьПоСтене(double distance, double buriedHeight, int expectedZone)
    {
        Assert.Equal(expectedZone, Sp50GroundZones.ZoneAt(distance, buriedHeight));
    }

    [Fact]
    public void Split_ЗонаIVЗабираетОстатокПлощади()
    {
        var zones = Sp50GroundZones.Split(10.0);

        Assert.Equal(4, zones.Count);
        Assert.Equal((1, 2.0), zones[0]);
        Assert.Equal((2, 2.0), zones[1]);
        Assert.Equal((3, 2.0), zones[2]);
        Assert.Equal((4, 4.0), zones[3]);
    }

    [Fact]
    public void Split_ЗаглублениеДваМетраСохраняетСуммарнуюДлину()
    {
        var zones = Sp50GroundZones.Split(10.0, 2.0);

        Assert.Equal(4, zones.Count);
        Assert.Equal((1, 1.0), zones[0]);
        Assert.Equal((2, 2.0), zones[1]);
        Assert.Equal((3, 2.0), zones[2]);
        Assert.Equal((4, 5.0), zones[3]);
    }

    [Fact]
    public void Split_НулеваяДлина_Пусто()
    {
        Assert.Empty(Sp50GroundZones.Split(0.0));
    }

    [Theory]
    [InlineData(1, 2.1)]
    [InlineData(2, 3.8)]
    [InlineData(3, 5.2)]
    [InlineData(4, 7.7)]
    public void Resistance_ТаблицаГ3СП50_2024(int zone, double expected)
    {
        Assert.Equal(expected, Sp50GroundZones.Resistance(zone));
    }

    [Theory]
    [InlineData(1, 1.05)]
    [InlineData(2, 1.9)]
    [InlineData(3, 2.6)]
    [InlineData(4, 3.85)]
    public void WallResistance_ТаблицаГ4СП50_2024(int zone, double expected)
    {
        Assert.Equal(expected, Sp50GroundZones.WallResistance(zone));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public void Resistance_ВнеДиапазона_Исключение(int zone)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Sp50GroundZones.Resistance(zone));
        Assert.Throws<ArgumentOutOfRangeException>(() => Sp50GroundZones.WallResistance(zone));
    }
}
