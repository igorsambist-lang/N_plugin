using System;
using NPlugin.Core.HeatLoss.Rules;
using Xunit;

namespace NPlugin.Core.Tests.HeatLoss;

public class Sp50GroundZonesTests
{
    [Theory]
    [InlineData(0.0, 2.0, 1)]
    [InlineData(1.99, 2.0, 1)]
    [InlineData(2.0, 2.0, 2)]
    [InlineData(3.99, 2.0, 2)]
    [InlineData(4.0, 2.0, 3)]
    [InlineData(5.99, 2.0, 3)]
    [InlineData(6.0, 2.0, 4)]
    [InlineData(100.0, 2.0, 4)]
    [InlineData(-1.0, 2.0, 1)]
    public void ZoneAt_ПолосыПо2Метра(double distance, double firstStrip, int expectedZone)
    {
        Assert.Equal(expectedZone, Sp50GroundZones.ZoneAt(distance, firstStrip));
    }

    [Theory]
    [InlineData(0.0, 1.5, 1)]
    [InlineData(1.49, 1.5, 1)]
    [InlineData(1.5, 1.5, 2)]
    [InlineData(3.49, 1.5, 2)]
    [InlineData(3.5, 1.5, 3)]
    [InlineData(5.49, 1.5, 3)]
    [InlineData(5.5, 1.5, 4)]
    public void ZoneAt_ЭффективнаяПолосаДляЗаглублённогоПола(double distance, double firstStrip, int expectedZone)
    {
        Assert.Equal(expectedZone, Sp50GroundZones.ZoneAt(distance, firstStrip));
    }

    [Fact]
    public void Split_ЗонаIVЗабираетОстатокПлощади()
    {
        var zones = Sp50GroundZones.Split(10.0, 2.0);

        Assert.Equal(4, zones.Count);
        Assert.Equal((1, 2.0), zones[0]);
        Assert.Equal((2, 2.0), zones[1]);
        Assert.Equal((3, 2.0), zones[2]);
        Assert.Equal((4, 4.0), zones[3]);
    }

    [Fact]
    public void Split_КороткийОтрезок_ЗоныУсечены()
    {
        var zones = Sp50GroundZones.Split(5.0, 1.5);

        Assert.Equal(3, zones.Count);
        Assert.Equal((1, 1.5), zones[0]);
        Assert.Equal((2, 2.0), zones[1]);
        Assert.Equal((3, 1.5), zones[2]);
    }

    [Fact]
    public void Split_НулеваяДлина_Пусто()
    {
        Assert.Empty(Sp50GroundZones.Split(0.0, 2.0));
    }

    [Theory]
    [InlineData(1, 2.1)]
    [InlineData(2, 4.3)]
    [InlineData(3, 8.6)]
    [InlineData(4, 14.2)]
    public void Resistance_БазовыеЗначенияСП50(int zone, double expected)
    {
        Assert.Equal(expected, Sp50GroundZones.Resistance(zone));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public void Resistance_ВнеДиапазона_Исключение(int zone)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Sp50GroundZones.Resistance(zone));
    }
}
