using System;
using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.HeatLoss.Domain;

namespace NPlugin.Core.HeatLoss.Rules;

/// <summary>Точная разбивка линейного контура плоской стены по горизонтальной отметке грунта.</summary>
public static class GroundPlaneGeometry
{
    public static List<PlanarPolygon> Below(PlanarPolygon face, double originElevationM, double axisXZ, double axisYZ, double elevationM)
    {
        if (!PlanarPolygonGeometry.TryGetBounds(face, out var minX, out var minY, out var maxX, out var maxY)) return new List<PlanarPolygon>();
        var rectangle = new[] { new PlanarPoint(minX, minY), new PlanarPoint(maxX, minY), new PlanarPoint(maxX, maxY), new PlanarPoint(minX, maxY) };
        var clipped = new List<PlanarPoint>();
        double Relative(PlanarPoint point) => originElevationM + axisXZ * point.X + axisYZ * point.Y - elevationM;
        for (var i = 0; i < rectangle.Length; i++)
        {
            var first = rectangle[i]; var second = rectangle[(i + 1) % rectangle.Length];
            var a = Relative(first); var b = Relative(second);
            if (a <= 0) clipped.Add(first);
            if ((a < 0 && b > 0) || (a > 0 && b < 0))
            {
                var t = a / (a - b);
                clipped.Add(new PlanarPoint(first.X + t * (second.X - first.X), first.Y + t * (second.Y - first.Y)));
            }
        }
        if (clipped.Count < 3) return new List<PlanarPolygon>();
        var mask = new PlanarPolygon { Loops = new List<PlanarLoop> { new PlanarLoop { Points = clipped } } };
        return PlanarPolygonSetGeometry.Intersection(face, new[] { mask });
    }

    public static List<PlanarPolygon> Band(PlanarPolygon face, double originElevationM, double axisXZ, double axisYZ,
        double groundM, int zone)
    {
        if (zone < 1 || zone > 4) throw new ArgumentOutOfRangeException(nameof(zone));
        var upper = Below(face, originElevationM, axisXZ, axisYZ, groundM - (zone - 1) * Sp50GroundZones.StripWidth);
        if (zone == 4) return upper;
        var lower = Below(face, originElevationM, axisXZ, axisYZ, groundM - zone * Sp50GroundZones.StripWidth);
        return upper.SelectMany(part => PlanarPolygonSetGeometry.Difference(part, lower)).ToList();
    }
}
