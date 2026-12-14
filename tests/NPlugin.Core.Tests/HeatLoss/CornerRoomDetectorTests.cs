using System.Collections.Generic;
using NPlugin.Core.HeatLoss.Rules;
using Xunit;

namespace NPlugin.Core.Tests.HeatLoss;

public class CornerRoomDetectorTests
{
    [Fact]
    public void ДвеСтеныПодПрямымУглом_Угловое()
    {
        var normals = new[] { (X: 0.0, Y: 1.0), (X: 1.0, Y: 0.0) };

        Assert.True(CornerRoomDetector.IsCorner(normals));
    }

    [Fact]
    public void ОднаСтена_НеУгловое()
    {
        Assert.False(CornerRoomDetector.IsCorner(new[] { (X: 0.0, Y: 1.0) }));
    }

    [Fact]
    public void СтеныОднойСтороны_НеУгловое()
    {
        var normals = new[] { (X: 0.0, Y: 1.0), (X: 0.05, Y: 1.0), (X: -0.05, Y: 1.0) };

        Assert.False(CornerRoomDetector.IsCorner(normals));
    }

    [Fact]
    public void ТриРазныеСтороны_Угловое()
    {
        var normals = new[] { (X: 0.0, Y: 1.0), (X: 1.0, Y: 0.0), (X: 0.0, Y: -1.0) };

        Assert.True(CornerRoomDetector.IsCorner(normals));
    }

    [Fact]
    public void НулевойВектор_Пропускается()
    {
        var normals = new[] { (X: 0.0, Y: 0.0), (X: 1.0, Y: 0.0) };

        Assert.False(CornerRoomDetector.IsCorner(normals));
    }

    [Fact]
    public void ПорогУглаНастраиваемый()
    {
        // разница азимутов ~5.7°: при пороге 10° — одна сторона, при пороге 3° — две
        var normals = new[] { (X: 0.0, Y: 1.0), (X: 0.1, Y: 1.0) };

        Assert.False(CornerRoomDetector.IsCorner(normals, sideAngleThresholdDeg: 10.0));
        Assert.True(CornerRoomDetector.IsCorner(normals, sideAngleThresholdDeg: 3.0));
    }
}
