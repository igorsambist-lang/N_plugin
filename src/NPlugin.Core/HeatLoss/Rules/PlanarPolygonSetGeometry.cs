using System;
using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.HeatLoss.Domain;

namespace NPlugin.Core.HeatLoss.Rules;

/// <summary>Площадь общего покрытия нескольких наборов многоугольников; внутри одного набора площади объединяются.</summary>
public static class PlanarPolygonSetGeometry
{
    private const double Epsilon = 1e-9;

    public static double CommonArea(params IList<PlanarPolygon>[] sets)
    {
        var geometries = sets?.Select(set => new Geometry(set)).ToList();
        if (geometries == null || geometries.Count == 0 || geometries.Any(item => item.Polygons.Count == 0))
            return 0.0;

        var minX = geometries.Max(item => item.MinX);
        var maxX = geometries.Min(item => item.MaxX);
        var minY = geometries.Max(item => item.MinY);
        var maxY = geometries.Min(item => item.MaxY);
        if (maxX - minX <= Epsilon || maxY - minY <= Epsilon)
            return 0.0;

        var allEdges = geometries.SelectMany(item => item.Edges).ToList();
        var xs = new List<double>();
        foreach (var edge in allEdges)
        {
            AddUnique(xs, edge.X0);
            AddUnique(xs, edge.X1);
        }
        AddEdgeIntersections(xs, allEdges);
        xs.Sort();
        var ordered = new List<double>();
        foreach (var x in xs)
            AddUnique(ordered, x);

        var result = 0.0;
        for (var i = 0; i + 1 < ordered.Count; i++)
        {
            var x0 = Math.Max(ordered[i], minX);
            var x1 = Math.Min(ordered[i + 1], maxX);
            if (x1 - x0 <= Epsilon)
                continue;

            var middle = (x0 + x1) / 2.0;
            var bands = geometries.Select(item => item.UnionBands(middle)).ToList();
            if (bands.Any(item => item.Count == 0))
                continue;
            result += CommonSlabArea(bands, 0, new List<Band>(), x0, x1);
        }
        return result;
    }

    /// <summary>Разбиение разности на неперекрывающиеся линейные фрагменты.</summary>
    public static List<PlanarPolygon> Difference(PlanarPolygon face, IList<PlanarPolygon> removed)
        => Partition(face, removed, true);

    public static List<PlanarPolygon> Intersection(PlanarPolygon face, IList<PlanarPolygon> mask)
        => Partition(face, mask, false);

    private static List<PlanarPolygon> Partition(PlanarPolygon face, IList<PlanarPolygon> mask, bool subtract)
    {
        var result = new List<PlanarPolygon>();
        var subject = new Geometry(new[] { face });
        var clips = new Geometry(mask);
        if (subject.Polygons.Count == 0) return result;
        if (clips.Polygons.Count == 0) return subtract ? new List<PlanarPolygon> { face } : result;
        var edges = subject.Edges.Concat(clips.Edges).ToList();
        var xs = new List<double>();
        foreach (var edge in edges) { AddUnique(xs, edge.X0); AddUnique(xs, edge.X1); }
        AddEdgeIntersections(xs, edges);
        xs.Sort();
        for (var i = 0; i + 1 < xs.Count; i++)
        {
            var x0 = xs[i];
            var x1 = xs[i + 1];
            if (x1 - x0 <= Epsilon) continue;
            var mid = (x0 + x1) / 2.0;
            var cuts = clips.UnionBands(mid);
            foreach (var band in subject.UnionBands(mid))
            {
                var low = band.Low;
                foreach (var cut in cuts)
                {
                    if (cut.High.YAt(mid) <= band.Low.YAt(mid) + Epsilon) continue;
                    if (cut.Low.YAt(mid) >= band.High.YAt(mid) - Epsilon) break;
                    var overlapLow = cut.Low.YAt(mid) > band.Low.YAt(mid) ? cut.Low : band.Low;
                    var overlapHigh = cut.High.YAt(mid) < band.High.YAt(mid) ? cut.High : band.High;
                    if (subtract)
                    {
                        if (overlapLow.YAt(mid) > low.YAt(mid) + Epsilon) AddBand(result, low, overlapLow, x0, x1);
                        low = overlapHigh;
                    }
                    else AddBand(result, overlapLow, overlapHigh, x0, x1);
                }
                if (subtract && band.High.YAt(mid) > low.YAt(mid) + Epsilon) AddBand(result, low, band.High, x0, x1);
            }
        }
        return result;
    }

    private static void AddBand(List<PlanarPolygon> result, Edge low, Edge high, double x0, double x1)
    {
        var polygon = new PlanarPolygon { Loops = new List<PlanarLoop> { new PlanarLoop { Points = new List<PlanarPoint>
        {
            new PlanarPoint(x0, low.YAt(x0)), new PlanarPoint(x1, low.YAt(x1)),
            new PlanarPoint(x1, high.YAt(x1)), new PlanarPoint(x0, high.YAt(x0)),
        } } } };
        if (PlanarPolygonGeometry.Area(polygon) > Epsilon) result.Add(polygon);
    }
    private static double CommonSlabArea(List<List<Band>> sets, int index, List<Band> selected, double x0, double x1)
    {
        if (index == sets.Count)
        {
            var low0 = selected.Max(band => band.Low.YAt(x0));
            var low1 = selected.Max(band => band.Low.YAt(x1));
            var high0 = selected.Min(band => band.High.YAt(x0));
            var high1 = selected.Min(band => band.High.YAt(x1));
            var width0 = Math.Max(0.0, high0 - low0);
            var width1 = Math.Max(0.0, high1 - low1);
            return (width0 + width1) * (x1 - x0) / 2.0;
        }

        var result = 0.0;
        foreach (var band in sets[index])
        {
            selected.Add(band);
            result += CommonSlabArea(sets, index + 1, selected, x0, x1);
            selected.RemoveAt(selected.Count - 1);
        }
        return result;
    }

    private static void AddEdgeIntersections(List<double> xs, List<Edge> edges)
    {
        for (var i = 0; i < edges.Count; i++)
        {
            for (var j = i + 1; j < edges.Count; j++)
            {
                var a = edges[i];
                var b = edges[j];
                var denominator = Cross(a.X1 - a.X0, a.Y1 - a.Y0, b.X1 - b.X0, b.Y1 - b.Y0);
                if (Math.Abs(denominator) <= Epsilon)
                    continue;
                var qx = b.X0 - a.X0;
                var qy = b.Y0 - a.Y0;
                var t = Cross(qx, qy, b.X1 - b.X0, b.Y1 - b.Y0) / denominator;
                var u = Cross(qx, qy, a.X1 - a.X0, a.Y1 - a.Y0) / denominator;
                if (t < -Epsilon || t > 1.0 + Epsilon || u < -Epsilon || u > 1.0 + Epsilon)
                    continue;
                AddUnique(xs, a.X0 + t * (a.X1 - a.X0));
            }
        }
    }

    private static void AddUnique(List<double> values, double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
            return;
        if (!values.Any(existing => Math.Abs(existing - value) <= Epsilon))
            values.Add(value);
    }

    private static double Cross(double ax, double ay, double bx, double by) => ax * by - ay * bx;

    private sealed class Geometry
    {
        public Geometry(IList<PlanarPolygon> polygons)
        {
            Polygons = polygons?.Where(item => PlanarPolygonGeometry.Area(item) > Epsilon).ToList()
                       ?? new List<PlanarPolygon>();
            Edges = Polygons.SelectMany(EdgesOf).ToList();
            var points = Polygons.SelectMany(item => item.Loops).SelectMany(item => item.Points).ToList();
            if (points.Count > 0)
            {
                MinX = points.Min(point => point.X);
                MaxX = points.Max(point => point.X);
                MinY = points.Min(point => point.Y);
                MaxY = points.Max(point => point.Y);
            }
        }

        public List<PlanarPolygon> Polygons { get; }
        public List<Edge> Edges { get; }
        public double MinX { get; }
        public double MaxX { get; }
        public double MinY { get; }
        public double MaxY { get; }

        public List<Band> UnionBands(double x)
        {
            var bands = Polygons.SelectMany(polygon => BandsAt(EdgesOf(polygon), x))
                .OrderBy(band => band.Low.YAt(x)).ToList();
            var result = new List<Band>();
            foreach (var band in bands)
            {
                if (result.Count == 0)
                {
                    result.Add(band);
                    continue;
                }
                var previous = result[result.Count - 1];
                if (band.Low.YAt(x) > previous.High.YAt(x) + Epsilon)
                {
                    result.Add(band);
                    continue;
                }
                if (band.High.YAt(x) > previous.High.YAt(x))
                    result[result.Count - 1] = new Band(previous.Low, band.High);
            }
            return result;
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
