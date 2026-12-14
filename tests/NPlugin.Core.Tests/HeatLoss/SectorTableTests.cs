using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Rules;
using Xunit;

namespace NPlugin.Core.Tests.HeatLoss;

public class SectorTableTests
{
    [Fact]
    public void ПоУмолчанию_СектораПо45Градусов_СВверх()
    {
        var table = new SectorTable();

        Assert.Equal(0.0, table.BaseAzimuth, 6);
        Assert.Equal(8, table.Sectors.Count);
        Assert.Equal(337.5, table.Sectors[0].Start, 6); // С
        Assert.Equal(22.5, table.Sectors[1].Start, 6);  // СВ
    }

    [Theory]
    [InlineData(0.0, Rumb.N)]
    [InlineData(22.4, Rumb.N)]
    [InlineData(22.5, Rumb.NE)]   // граница — по часовой стрелке
    [InlineData(67.5, Rumb.E)]    // граница — по часовой
    [InlineData(90.0, Rumb.E)]
    [InlineData(180.0, Rumb.S)]
    [InlineData(270.0, Rumb.W)]
    [InlineData(292.5, Rumb.NW)]  // граница — по часовой
    [InlineData(337.5, Rumb.N)]   // граница — по часовой (начало сектора «С»)
    [InlineData(359.9, Rumb.N)]
    public void GetRumb_СтандартнаяТаблица(double azimuth, Rumb expected)
    {
        Assert.Equal(expected, new SectorTable().GetRumb(azimuth));
    }

    [Fact]
    public void SetBase_СмещаетВсеСектораСинхронно()
    {
        var table = new SectorTable();
        table.SetBase(30.0);

        Assert.Equal(Rumb.N, table.GetRumb(30.0));
        Assert.Equal(Rumb.NW, table.GetRumb(0.0));
        Assert.Equal(Rumb.NE, table.GetRumb(60.0));
    }

    [Fact]
    public void РучнаяПравка_ОтвязываетСекторОтОпорногоУгла()
    {
        var table = new SectorTable();
        table.SetSectorStart(Rumb.N, 200.0);
        table.SetBase(100.0);

        Assert.Equal(200.0, table.Sectors[0].Start, 6);
        Assert.True(table.Sectors[0].IsManual);
        Assert.Equal(122.5, table.Sectors[1].Start, 6); // СВ сместился с опорным углом
        Assert.Equal(Rumb.N, table.GetRumb(200.0));
    }

    [Fact]
    public void ResetToStandard_ВозвращаетСВверхИСнимаетРучныеПравки()
    {
        var table = new SectorTable();
        table.SetSectorStart(Rumb.E, 10.0);
        table.SetBase(45.0);
        table.ResetToStandard();

        Assert.Equal(0.0, table.BaseAzimuth, 6);
        Assert.Equal(337.5, table.Sectors[0].Start, 6);
        Assert.False(table.Sectors[1].IsManual);
        Assert.All(table.Sectors, s => Assert.False(s.IsManual));
    }

    [Theory]
    [InlineData(45.0)]
    [InlineData(-120.0)]
    [InlineData(400.0)]
    public void CreateStandard_НормализуетОпорныйУгол(double baseAzimuth)
    {
        var table = SectorTable.CreateStandard(baseAzimuth);
        Assert.Equal(Rumb.N, table.GetRumb(OrientationMath.Normalize360(baseAzimuth)));
    }
}
