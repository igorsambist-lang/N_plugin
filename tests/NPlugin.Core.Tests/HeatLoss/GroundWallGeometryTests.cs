using System;
using System.Linq;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Rules;
using Xunit;

namespace NPlugin.Core.Tests.HeatLoss;

public class GroundWallGeometryTests
{
    [Fact]
    public void ПлоскийГрунт_ДелитСтенуНаВоздухИЗоныI_III()
    {
        var result = GroundWallGeometry.Split(Wall(
            Profile(GroundElevationSourceKind.ConfirmedPlane, true, 0.0, 0.0)));

        Assert.True(result.IsVerified);
        Assert.Equal(60.0, result.TotalAreaM2, 9);
        Assert.Equal(10.0, result.OutdoorAirAreaM2, 9);
        Assert.Equal(50.0, result.GroundAreaM2, 9);
        AssertAreas(result, 20.0, 20.0, 10.0, 0.0);
        Assert.Equal(result.TotalAreaM2, result.OutdoorAirAreaM2 + result.GroundAreaM2, 9);
    }

    [Fact]
    public void НаклонныйМестныйГрунт_СовпадаетСРучнойРазбивкой()
    {
        var result = GroundWallGeometry.Split(Wall(
            Profile(GroundElevationSourceKind.TopographyOrToposolid, false, -1.0, 1.0)));

        Assert.True(result.IsVerified);
        Assert.Equal(60.0, result.TotalAreaM2, 9);
        Assert.Equal(10.0, result.OutdoorAirAreaM2, 9);
        Assert.Equal(50.0, result.GroundAreaM2, 9);
        AssertAreas(result, 20.0, 20.0, 10.0, 0.0);
        Assert.All(result.Fragments, fragment => Assert.True(fragment.AreaM2 > 0.0));
        Assert.Equal(result.TotalAreaM2, result.Fragments.Sum(fragment => fragment.AreaM2), 9);
    }

    [Fact]
    public void НеподтверждённаяПлоскость_БлокируетРезультат()
    {
        var result = GroundWallGeometry.Split(Wall(
            Profile(GroundElevationSourceKind.ConfirmedPlane, false, 0.0, 0.0)));

        Assert.False(result.IsVerified);
        Assert.Contains(result.Problems, problem => problem.Code == "UnconfirmedGroundPlane");
        Assert.Empty(result.Fragments);
    }

    [Fact]
    public void ФактическийРельеф_ТребуетИсточникНоНеРучноеПодтверждениеПлоскости()
    {
        var result = GroundWallGeometry.Split(Wall(
            Profile(GroundElevationSourceKind.TopographyOrToposolid, false, 0.0, 0.0)));

        Assert.True(result.IsVerified);
    }

    [Fact]
    public void ОтсутствующийРельеф_БлокируетРасчётБезПодстановкиНулевойОтметки()
    {
        var input = Wall(null);
        var result = GroundWallGeometry.Split(input);

        Assert.False(result.IsVerified);
        Assert.Contains(result.Problems, problem => problem.Code == "MissingGroundProfile");
        Assert.Empty(result.Fragments);
    }

    [Fact]
    public void НеполныйПрофиль_НеЭкстраполируетсяНаСтену()
    {
        var profile = Profile(GroundElevationSourceKind.TopographyOrToposolid, false, 0.0, 0.0);
        profile.Points.RemoveAt(profile.Points.Count - 1);
        profile.Points.Add(new GroundElevationPoint(8.0, 0.0));

        var result = GroundWallGeometry.Split(Wall(profile));

        Assert.False(result.IsVerified);
        Assert.Contains(result.Problems, problem => problem.Code == "IncompleteGroundProfile");
    }

    private static GroundWallGeometryInput Wall(GroundElevationProfile profile) =>
        new GroundWallGeometryInput
        {
            WallId = "wall-1",
            ZoneId = "zone-1",
            LengthM = 10.0,
            BottomElevationM = -5.0,
            TopElevationM = 1.0,
            GroundProfile = profile,
        };

    private static GroundElevationProfile Profile(
        GroundElevationSourceKind sourceKind,
        bool confirmed,
        double start,
        double end) =>
        new GroundElevationProfile
        {
            SourceKind = sourceKind,
            Source = sourceKind == GroundElevationSourceKind.ConfirmedPlane ? "section-A" : "toposolid-1",
            Revision = "geometry-rev-1",
            IsConfirmed = confirmed,
            Points =
            {
                new GroundElevationPoint(0.0, start),
                new GroundElevationPoint(10.0, end),
            },
        };

    private static void AssertAreas(GroundWallGeometryResult result, double first, double second, double third, double fourth)
    {
        var expected = new[] { first, second, third, fourth };
        Assert.Equal(4, result.Zones.Count);
        for (var i = 0; i < 4; i++)
            Assert.True(Math.Abs(expected[i] - result.Zones[i].AreaM2) < 1e-8,
                "Zone " + (i + 1) + ": expected " + expected[i] + ", actual " + result.Zones[i].AreaM2);
    }
}
