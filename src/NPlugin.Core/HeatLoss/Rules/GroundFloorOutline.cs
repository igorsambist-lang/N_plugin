using System;
using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.HeatLoss.Domain;

namespace NPlugin.Core.HeatLoss.Rules;

/// <summary>Наружный контур объединения фактических контуров плит. Не соединяет разрывы и разные здания.</summary>
public static class GroundFloorOutline
{
    private const double Tolerance = 0.000001;
    private sealed class Edge
    {
        public PlanarPoint A;
        public PlanarPoint B;
        public List<double> Parameters = new List<double> { 0, 1 };
        public double X => B.X - A.X;
        public double Y => B.Y - A.Y;
        public PlanarPoint At(double t) => new PlanarPoint(A.X + t * X, A.Y + t * Y);
    }

    public static PlanarPolygon Create(IReadOnlyList<PlanarPolygon> slabs)
    {
        if (slabs == null || slabs.Count == 0 || slabs.Any(slab => PlanarPolygonGeometry.Area(slab) <= Tolerance)) return null;
        var edges = new List<Edge>();
        foreach (var loop in slabs.SelectMany(slab => slab.Loops))
            for (var i = 0; i < loop.Points.Count; i++)
            {
                var edge = new Edge { A = loop.Points[i], B = loop.Points[(i + 1) % loop.Points.Count] };
                if (edge.X * edge.X + edge.Y * edge.Y > Tolerance * Tolerance) edges.Add(edge);
            }
        for (var i = 0; i < edges.Count; i++)
            for (var j = i + 1; j < edges.Count; j++) Split(edges[i], edges[j]);
        var boundary = new Dictionary<(string, string), (PlanarPoint A, PlanarPoint B)>();
        foreach (var edge in edges)
        {
            var ts = edge.Parameters.OrderBy(t => t).ToList();
            for (var i = 0; i + 1 < ts.Count; i++)
            {
                var a = edge.At(ts[i]); var b = edge.At(ts[i + 1]);
                var dx = b.X - a.X; var dy = b.Y - a.Y; var length = Math.Sqrt(dx * dx + dy * dy);
                if (length <= Tolerance) continue;
                var middle = new PlanarPoint((a.X + b.X) / 2, (a.Y + b.Y) / 2);
                var epsilon = Math.Min(0.00001, length / 20);
                var left = new PlanarPoint(middle.X - dy / length * epsilon, middle.Y + dx / length * epsilon);
                var right = new PlanarPoint(middle.X + dy / length * epsilon, middle.Y - dx / length * epsilon);
                var insideLeft = slabs.Any(slab => PlanarPolygonGeometry.Contains(slab, left));
                var insideRight = slabs.Any(slab => PlanarPolygonGeometry.Contains(slab, right));
                if (insideLeft == insideRight) continue;
                if (!insideLeft) { var swap = a; a = b; b = swap; }
                boundary[(Key(a), Key(b))] = (a, b);
            }
        }
        var outgoing = boundary.GroupBy(item => item.Key.Item1).ToDictionary(group => group.Key, group => group.ToList());
        if (outgoing.Values.Any(items => items.Count != 1) || boundary.GroupBy(item => item.Key.Item2).Any(group => group.Count() != 1)) return null;
        var loops = new List<PlanarLoop>();
        while (boundary.Count > 0)
        {
            var first = boundary.First(); var current = first; var points = new List<PlanarPoint>();
            do
            {
                points.Add(current.Value.A);
                boundary.Remove(current.Key);
                if (current.Key.Item2 == first.Key.Item1) break;
                if (!outgoing.TryGetValue(current.Key.Item2, out var next) || !boundary.ContainsKey(next[0].Key)) return null;
                current = next[0];
            } while (true);
            if (points.Count < 3) return null;
            double signed = 0;
            for (var i = 0; i < points.Count; i++)
            {
                var a = points[i]; var b = points[(i + 1) % points.Count];
                signed += a.X * b.Y - a.Y * b.X;
            }
            if (Math.Abs(signed) <= Tolerance) return null;
            loops.Add(new PlanarLoop { Points = points, IsHole = signed < 0 });
        }
        if (loops.Count(loop => !loop.IsHole) != 1) return null;
        var outline = new PlanarPolygon { Loops = loops };
        var unionArea = PlanarPolygonSetGeometry.CommonArea(slabs.ToList());
        return Math.Abs(PlanarPolygonGeometry.Area(outline) - unionArea) <= Math.Max(0.0001, unionArea * 0.000001) ? outline : null;
    }

    private static void Split(Edge a, Edge b)
    {
        var den = Cross(a.X, a.Y, b.X, b.Y);
        var qx = b.A.X - a.A.X; var qy = b.A.Y - a.A.Y;
        if (Math.Abs(den) > Tolerance * Tolerance)
        {
            var t = Cross(qx, qy, b.X, b.Y) / den;
            var u = Cross(qx, qy, a.X, a.Y) / den;
            if (t >= -Tolerance && t <= 1 + Tolerance && u >= -Tolerance && u <= 1 + Tolerance)
            { Add(a, t); Add(b, u); }
        }
        else if (Math.Abs(Cross(qx, qy, a.X, a.Y)) <= Tolerance * Math.Sqrt(a.X * a.X + a.Y * a.Y))
        {
            Add(a, Projection(a, b.A)); Add(a, Projection(a, b.B));
            Add(b, Projection(b, a.A)); Add(b, Projection(b, a.B));
        }
    }

    private static double Projection(Edge edge, PlanarPoint point) => ((point.X - edge.A.X) * edge.X + (point.Y - edge.A.Y) * edge.Y) / (edge.X * edge.X + edge.Y * edge.Y);
    private static double Cross(double ax, double ay, double bx, double by) => ax * by - ay * bx;
    private static string Key(PlanarPoint point) => Math.Round(point.X / Tolerance).ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + Math.Round(point.Y / Tolerance).ToString(System.Globalization.CultureInfo.InvariantCulture);
    private static void Add(Edge edge, double t)
    {
        if (t >= -Tolerance && t <= 1 + Tolerance && !edge.Parameters.Any(value => Math.Abs(value - t) < 1e-9)) edge.Parameters.Add(Math.Max(0, Math.Min(1, t)));
    }
}
