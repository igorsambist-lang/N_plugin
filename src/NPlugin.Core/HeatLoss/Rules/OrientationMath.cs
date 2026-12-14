using System;

namespace NPlugin.Core.HeatLoss.Rules;

/// <summary>Чистая математика ориентации: азимуты отсчитываются по часовой стрелке от севера (0° — север, 90° — восток).</summary>
public static class OrientationMath
{
    /// <summary>Приводит азимут к диапазону [0, 360).</summary>
    public static double Normalize360(double azimuth)
    {
        var result = azimuth % 360.0;
        if (result < 0.0)
            result += 360.0;
        return result;
    }

    /// <summary>Азимут горизонтальной проекции вектора (x, y): 0° — север (+Y), 90° — восток (+X).</summary>
    public static double Azimuth(double x, double y)
    {
        var degrees = Math.Atan2(x, y) * 180.0 / Math.PI;
        return Normalize360(degrees);
    }

    /// <summary>Азимут со сдвигом (например, поворот проектного севера к истинному), градусы.</summary>
    public static double Offset(double azimuth, double offsetDegrees)
    {
        return Normalize360(azimuth + offsetDegrees);
    }

    /// <summary>Угловое расстояние между азимутами, градусы [0, 180].</summary>
    public static double AngleBetween(double azimuth1, double azimuth2)
    {
        var diff = Math.Abs(Normalize360(azimuth1) - Normalize360(azimuth2));
        return diff > 180.0 ? 360.0 - diff : diff;
    }
}
