using System;
using System.Collections.Generic;

namespace NPlugin.Core.HeatLoss.Rules;

/// <summary>
/// Автоопределение углового помещения (ТЗ п. 3.4.4): помещение угловое, если имеет ≥ 2 наружные стены
/// на разных сторонах. Стороны различны, когда угол между нормалями больше порога (по умолчанию 10°).
/// По одним нормалям нельзя отличить смежные стороны от противоположных — редкий случай
/// «сквозного» помещения помечается как угловое; пользователь может подправить вручную.
/// </summary>
public static class CornerRoomDetector
{
    public const double DefaultSideAngleThreshold = 10.0;

    /// <summary>outwardNormals — горизонтальные нормали наружных стен наружу (от помещения к конструкции).</summary>
    public static bool IsCorner(IEnumerable<(double X, double Y)> outwardNormals, double sideAngleThresholdDeg = DefaultSideAngleThreshold)
    {
        var sides = new List<double>();
        foreach (var normal in outwardNormals)
        {
            var length = Math.Sqrt(normal.X * normal.X + normal.Y * normal.Y);
            if (length < 1e-9)
                continue;

            var azimuth = OrientationMath.Azimuth(normal.X, normal.Y);
            var newSide = true;
            foreach (var side in sides)
            {
                if (OrientationMath.AngleBetween(side, azimuth) <= sideAngleThresholdDeg)
                {
                    newSide = false;
                    break;
                }
            }

            if (newSide)
                sides.Add(azimuth);
        }

        return sides.Count >= 2;
    }
}
