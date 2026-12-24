using System;
using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.HeatLoss.Domain;

namespace NPlugin.Core.HeatLoss.Rules;

/// <summary>Площадь и пересечение многоугольников с внутренними контурами без привязки к Revit API.</summary>
public static class PlanarPolygonGeometry
{
    private const double Epsilon = 1e-9;

    public static double Area(PlanarPolygon polygon)
    {
        var loops = polygon?.Loops?
            .Where(loop => loop.Points != null && loop.Points.Count >= 3)
            .ToList();
        if (loops == null || loops.Count == 0)
            return 0.0;

        var outerArea = loops.Where(loop => !loop.IsHole)
            .Sum(loop => PolygonArea.Shoelace(loop.Points.Select(p => (p.X, p.Y)).ToList()));
        var holeArea = loops.Where(loop => loop.IsHole)
            .Sum(loop => PolygonArea.Shoelace(loop.Points.Select(p => (p.X, p.Y)).ToList()));
        return Math.Max(0.0, outerArea - holeArea);
    }

    /// <summary>Раздельные внешние контуры и вложенные отверстия определяются по глубине вложенности.</summary>
    public static void ClassifyLoops(PlanarPolygon polygon)
    {
        foreach (var loop in polygon.Loops)
        {
            if (loop.Points.Count < 3) continue;
            var depth = polygon.Loops.Count(other => !ReferenceEquals(loop, other) && other.Points.Count >= 3
                && loop.Points.All(point => Contains(new PlanarPolygon { Loops = new List<PlanarLoop> { other } }, point)));
            loop.IsHole = depth % 2 != 0;
        }
    }

    public static bool TryGetBounds(PlanarPolygon polygon, out double minX, out double minY, out double maxX, out double maxY)
    {
        minX = minY = maxX = maxY = 0.0;
        var points = polygon?.Loops?.Where(loop => loop.Points != null).SelectMany(loop => loop.Points).ToList();
        if (points == null || points.Count == 0)
            return false;

        minX = points.Min(point => point.X);
        minY = points.Min(point => point.Y);
        maxX = points.Max(point => point.X);
        maxY = points.Max(point => point.Y);
        return true;
    }

    public static bool Contains(PlanarPolygon polygon, PlanarPoint point)
    {
        if (polygon == null || point == null)
            return false;

        var inside = false;
        foreach (var edge in EdgesOf(polygon))
        {
            if ((edge.Y0 > point.Y) == (edge.Y1 > point.Y))
                continue;
            var x = (edge.X1 - edge.X0) * (point.Y - edge.Y0) / (edge.Y1 - edge.Y0) + edge.X0;
            if (point.X < x)
                inside = !inside;
        }

        return inside;
    }

    /// <summary>Точная площадь пересечения линейных сегментов; кривые Revit должны быть предварительно тесселлированы.</summary>
    public static double IntersectionArea(PlanarPolygon first, PlanarPolygon second)
    {
        if (Area(first) <= Epsilon || Area(second) <= Epsilon)
            return 0.0;
        if (!TryGetBounds(first, out var aMinX, out var aMinY, out var aMaxX, out var aMaxY)
            || !TryGetBounds(second, out var bMinX, out var bMinY, out var bMaxX, out var bMaxY)
            || aMaxX <= bMinX || bMaxX <= aMinX || aMaxY <= bMinY || bMaxY <= aMinY)
            return 0.0;

        var firstEdges = EdgesOf(first);
        var secondEdges = EdgesOf(second);
        var xs = new List<double>();
        foreach (var edge in firstEdges.Concat(secondEdges))
        {
            AddUnique(xs, edge.X0);
            AddUnique(xs, edge.X1);
        }

        AddEdgeIntersections(xs, firstEdges, secondEdges);
        xs.Sort();
        var ordered = new List<double>();
        foreach (var x in xs)
            AddUnique(ordered, x);

        var result = 0.0;
        for (var i = 0; i + 1 < ordered.Count; i++)
        {
            var x0 = Math.Max(ordered[i], Math.Max(aMinX, bMinX));
            var x1 = Math.Min(ordered[i + 1], Math.Min(aMaxX, bMaxX));
            if (x1 - x0 <= Epsilon)
                continue;

            var middle = (x0 + x1) / 2.0;
            var firstBands = BandsAt(firstEdges, middle);
            var secondBands = BandsAt(secondEdges, middle);
            foreach (var a in firstBands)
            {
                foreach (var b in secondBands)
                {
                    var lowMiddle = Math.Max(a.Low.YAt(middle), b.Low.YAt(middle));
                    var highMiddle = Math.Min(a.High.YAt(middle), b.High.YAt(middle));
                    if (highMiddle - lowMiddle <= Epsilon)
                        continue;

                    var width0 = Math.Max(0.0, Math.Min(a.High.YAt(x0), b.High.YAt(x0)) - Math.Max(a.Low.YAt(x0), b.Low.YAt(x0)));
                    var width1 = Math.Max(0.0, Math.Min(a.High.YAt(x1), b.High.YAt(x1)) - Math.Max(a.Low.YAt(x1), b.Low.YAt(x1)));
                    result += (width0 + width1) * (x1 - x0) / 2.0;
                }
            }
        }

        return result;
    }

    private static List<Edge> EdgesOf(PlanarPolygon polygon)
    {
        var result = new List<Edge>();
        foreach (var loop in polygon?.Loops ?? new List<PlanarLoop>())
        {
            var points = loop.Points;
            if (points == null || points.Count < 2)
                continue;
            for (var i = 0; i < points.Count; i++)
            {
                var start = points[i];
                var end = points[(i + 1) % points.Count];
                if (Math.Abs(start.X - end.X) <= Epsilon && Math.Abs(start.Y - end.Y) <= Epsilon)
                    continue;
                result.Add(new Edge(start, end));
            }
        }

        return result;
    }

    private static void AddEdgeIntersections(List<double> xs, List<Edge> first, List<Edge> second)
    {
        foreach (var a in first)
        {
            foreach (var b in second)
            {
                var rx = a.X1 - a.X0;
                var ry = a.Y1 - a.Y0;
                var sx = b.X1 - b.X0;
                var sy = b.Y1 - b.Y0;
                var denominator = Cross(rx, ry, sx, sy);
                if (Math.Abs(denominator) <= Epsilon)
                    continue;

                var qx = b.X0 - a.X0;
                var qy = b.Y0 - a.Y0;
                var t = Cross(qx, qy, sx, sy) / denominator;
                var u = Cross(qx, qy, rx, ry) / denominator;
                if (t < -Epsilon || t > 1.0 + Epsilon || u < -Epsilon || u > 1.0 + Epsilon)
                    continue;
                AddUnique(xs, a.X0 + t * rx);
            }
        }
    }

    private static List<Band> BandsAt(List<Edge> edges, double x)
    {
        var crossings = new List<Crossing>();
        foreach (var edge in edges)
        {
            if (Math.Abs(edge.X1 - edge.X0) <= Epsilon || x < Math.Min(edge.X0, edge.X1) || x > Math.Max(edge.X0, edge.X1))
                continue;
            crossings.Add(new Crossing(edge, edge.YAt(x)));
        }

        crossings.Sort((a, b) => a.Y.CompareTo(b.Y));
        var result = new List<Band>();
        for (var i = 0; i + 1 < crossings.Count; i += 2)
            result.Add(new Band(crossings[i].Edge, crossings[i + 1].Edge));
        return result;
    }

    private static void AddUnique(List<double> values, double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
            return;
        if (!values.Any(existing => Math.Abs(existing - value) <= Epsilon))
            values.Add(value);
    }

    private static double Cross(double ax, double ay, double bx, double by) => ax * by - ay * bx;

    private sealed class Band
    {
        public Band(Edge low, Edge high) { Low = low; High = high; }
        public Edge Low { get; }
        public Edge High { get; }
    }

    private sealed class Crossing
    {
        public Crossing(Edge edge, double y) { Edge = edge; Y = y; }
        public Edge Edge { get; }
        public double Y { get; }
    }

    private sealed class Edge
    {
        public Edge(PlanarPoint start, PlanarPoint end)
        {
            X0 = start.X;
            Y0 = start.Y;
            X1 = end.X;
            Y1 = end.Y;
        }

        public double X0 { get; }
        public double Y0 { get; }
        public double X1 { get; }
        public double Y1 { get; }

        public double YAt(double x)
        {
            if (Math.Abs(X1 - X0) <= Epsilon)
                return (Y0 + Y1) / 2.0;
            return Y0 + (Y1 - Y0) * (x - X0) / (X1 - X0);
        }
    }
}
