using NPlugin.Core.HeatLoss.Rules;
using Xunit;

namespace NPlugin.Core.Tests.HeatLoss;

public class OrientationMathTests
{
    [Theory]
    [InlineData(0.0, 1.0, 0.0)]   // север
    [InlineData(1.0, 0.0, 90.0)]  // восток
    [InlineData(0.0, -1.0, 180.0)] // юг
    [InlineData(-1.0, 0.0, 270.0)] // запад
    public void Azimuth_ОсновныеНаправления(double x, double y, double expected)
    {
        Assert.Equal(expected, OrientationMath.Azimuth(x, y), 6);
    }

    [Theory]
    [InlineData(370.0, 10.0)]
    [InlineData(-90.0, 270.0)]
    [InlineData(360.0, 0.0)]
    public void Normalize360_ПриводитКДиапазону(double azimuth, double expected)
    {
        Assert.Equal(expected, OrientationMath.Normalize360(azimuth), 6);
    }

    [Theory]
    [InlineData(350.0, 20.0, 10.0)]
    [InlineData(10.0, -20.0, 350.0)]
    public void Offset_СдвигаетСНормализацией(double azimuth, double offset, double expected)
    {
        Assert.Equal(expected, OrientationMath.Offset(azimuth, offset), 6);
    }

    [Theory]
    [InlineData(350.0, 10.0, 20.0)]
    [InlineData(0.0, 180.0, 180.0)]
    [InlineData(90.0, 270.0, 180.0)]
    [InlineData(10.0, 10.0, 0.0)]
    public void AngleBetween_ВозвращаетМинимальныйУгол(double a, double b, double expected)
    {
        Assert.Equal(expected, OrientationMath.AngleBetween(a, b), 6);
    }
}
