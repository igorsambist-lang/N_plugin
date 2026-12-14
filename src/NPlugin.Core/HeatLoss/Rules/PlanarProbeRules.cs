using System;
using System.Collections.Generic;

namespace NPlugin.Core.HeatLoss.Rules;

/// <summary>Чистые геометрические правила для проб в плоскости плана.</summary>
public static class PlanarProbeRules
{
    /// <summary>
    /// Возвращает true, если перпендикуляр нужно развернуть, чтобы он смотрел от точки внутри помещения.
    /// Если две пробы по разные стороны границы не дали однозначного ответа, используется направление
    /// от внутренней точки к середине сегмента.
    /// </summary>
    public static bool ShouldReverseNormal(
        double normalX, double normalY,
        bool positiveProbeInside, bool negativeProbeInside,
        double midpointX, double midpointY,
        double interiorPointX, double interiorPointY)
    {
        if (positiveProbeInside != negativeProbeInside)
            return positiveProbeInside;

        var towardOutsideX = midpointX - interiorPointX;
        var towardOutsideY = midpointY - interiorPointY;
        return normalX * towardOutsideX + normalY * towardOutsideY < 0.0;
    }

    /// <summary>
    /// Ищет первый полигон, пересечённый лучом на заданном интервале.
    /// Для защиты от касания контура требует, чтобы две соседние точки луча
    /// с шагом не больше stepDistance находились внутри одного полигона.
    /// Возвращает индекс полигона либо -1.
    /// </summary>
    public static int FindFirstPolygonAlongRay(
        IReadOnlyList<IReadOnlyList<(double X, double Y)>> polygons,
        double originX, double originY,
        double directionX, double directionY,
        double startDistance, double endDistance, double stepDistance,
        out double hitDistance)
    {
        hitDistance = 0.0;
        if (polygons == null || polygons.Count == 0
            || !IsFinite(originX) || !IsFinite(originY)
            || !IsFinite(directionX) || !IsFinite(directionY)
            || !IsFinite(startDistance) || !IsFinite(endDistance) || !IsFinite(stepDistance)
            || startDistance < 0.0 || endDistance <= startDistance || stepDistance <= 0.0)
            return -1;

        var length = Math.Sqrt(directionX * directionX + directionY * directionY);
        if (length < 1e-9)
            return -1;
        directionX /= length;
        directionY /= length;

        for (var distance = startDistance; distance < endDistance; distance += stepDistance)
        {
            var nextDistance = Math.Min(distance + stepDistance, endDistance);
            if (nextDistance - distance < 1e-9)
                break;

            var x0 = originX + directionX * distance;
            var y0 = originY + directionY * distance;
            var x1 = originX + directionX * nextDistance;
            var y1 = originY + directionY * nextDistance;

            for (var i = 0; i < polygons.Count; i++)
            {
                var polygon = polygons[i];
                if (polygon == null || polygon.Count < 3)
                    continue;

                if (Contains(polygon, x0, y0) && Contains(polygon, x1, y1))
                {
                    hitDistance = distance;
                    return i;
                }
            }
        }

        return -1;
    }

    private static bool Contains(IReadOnlyList<(double X, double Y)> polygon, double x, double y)
    {
        var inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var a = polygon[i];
            var b = polygon[j];
            if ((a.Y > y) != (b.Y > y)
                && x < (b.X - a.X) * (y - a.Y) / (b.Y - a.Y) + a.X)
                inside = !inside;
        }

        return inside;
    }

    private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
}
