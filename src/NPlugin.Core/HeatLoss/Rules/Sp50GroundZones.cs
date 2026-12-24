using System;
using System.Collections.Generic;

namespace NPlugin.Core.HeatLoss.Rules;

public enum Sp50Edition
{
    New,
    Old,
}

public static class Sp50GroundZones
{
    public const double StripWidth = 2.0;
    public const double BaseSoilConductivityWPerMK = 1.6;

    public static readonly double[] ZoneResistances = { 2.1, 3.8, 5.2, 7.7 };
    public static readonly double[] WallZoneResistances = { 1.05, 1.9, 2.6, 3.85 };

    public static int ZoneAt(double distanceFromExteriorM, double buriedWallHeightM = 0.0)
    {
        if (!IsFiniteNonNegative(distanceFromExteriorM))
            throw new ArgumentOutOfRangeException(nameof(distanceFromExteriorM));
        if (!IsFiniteNonNegative(buriedWallHeightM))
            throw new ArgumentOutOfRangeException(nameof(buriedWallHeightM));

        var pathDistance = distanceFromExteriorM + buriedWallHeightM / 2.0;
        if (pathDistance < StripWidth)
            return 1;
        if (pathDistance < 2.0 * StripWidth)
            return 2;
        if (pathDistance < 3.0 * StripWidth)
            return 3;
        return 4;
    }

    public static List<(int Zone, double Width)> Split(double totalLength, double buriedWallHeightM = 0.0)
    {
        if (!IsFiniteNonNegative(totalLength))
            throw new ArgumentOutOfRangeException(nameof(totalLength));
        if (!IsFiniteNonNegative(buriedWallHeightM))
            throw new ArgumentOutOfRangeException(nameof(buriedWallHeightM));

        var result = new List<(int, double)>();
        if (totalLength == 0.0)
            return result;

        var offset = buriedWallHeightM / 2.0;
        for (var zone = 1; zone <= 4; zone++)
        {
            var upper = zone == 4 ? double.PositiveInfinity : zone * StripWidth;
            var from = Math.Max(0.0, (zone - 1) * StripWidth - offset);
            var to = Math.Min(totalLength, upper - offset);
            var width = Math.Max(0.0, to - from);
            if (width > 0.0)
                result.Add((zone, width));
        }
        return result;
    }

    public static double Resistance(int zone)
    {
        ValidateZone(zone);
        return ZoneResistances[zone - 1];
    }

    public static double WallResistance(int zone)
    {
        ValidateZone(zone);
        return WallZoneResistances[zone - 1];
    }

    private static void ValidateZone(int zone)
    {
        if (zone < 1 || zone > 4)
            throw new ArgumentOutOfRangeException(nameof(zone), zone, "Зона должна быть от 1 до 4.");
    }

    private static bool IsFiniteNonNegative(double value) =>
        !double.IsNaN(value) && !double.IsInfinity(value) && value >= 0.0;
}
