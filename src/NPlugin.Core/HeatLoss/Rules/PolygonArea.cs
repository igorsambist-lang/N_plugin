using System;
using System.Collections.Generic;

namespace NPlugin.Core.HeatLoss.Rules;

/// <summary>Площадь полигона по координатам (формула шнуровки); вход в метрах, результат в м².</summary>
public static class PolygonArea
{
    /// <summary>Точки в порядке обхода (по/против часовой — знак не важен для площади).</summary>
    public static double Shoelace(IReadOnlyList<(double X, double Y)> points)
    {
        if (points == null || points.Count < 3)
            return 0.0;

        double sum = 0.0;
        for (var i = 0; i < points.Count; i++)
        {
            var current = points[i];
            var next = points[(i + 1) % points.Count];
            sum += current.X * next.Y - next.X * current.Y;
        }

        return Math.Abs(sum) / 2.0;
    }
}
