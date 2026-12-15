using System;
using System.Collections.Generic;
using System.Linq;

namespace NPlugin.Core.Geometry;

public readonly struct Point3
{
    public readonly double X;
    public readonly double Y;
    public readonly double Z;

    public Point3(double x, double y, double z)
    {
        X = x;
        Y = y;
        Z = z;
    }

    public double this[int axis] => axis == 0 ? X : axis == 1 ? Y : Z;

    public static Point3 operator +(Point3 a, Point3 b) => new Point3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Point3 operator -(Point3 a, Point3 b) => new Point3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Point3 operator *(Point3 a, double s) => new Point3(a.X * s, a.Y * s, a.Z * s);

    public double Dot(Point3 b) => X * b.X + Y * b.Y + Z * b.Z;
    public Point3 Cross(Point3 b) => new Point3(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X);
    public double Length() => Math.Sqrt(X * X + Y * Y + Z * Z);
    public double DistanceTo(Point3 b) => (this - b).Length();

    public Point3 Normalized()
    {
        var len = Length();
        return len < 1e-12 ? new Point3(0, 0, 0) : new Point3(X / len, Y / len, Z / len);
    }
}

public sealed class BypassBox
{
    public Point3 Min { get; set; }
    public Point3 Max { get; set; }
}

public sealed class BypassPlan
{
    public Point3[] Points { get; set; }
    public double Offset { get; set; }
    public double Run { get; set; }
}

/// <summary>
/// Расчёт обходного контура из 5 сегментов. Препятствие расширяется на (радиус + зазор)
/// по всем направлениям, поэтому и диагональные участки, и прямые стояки (90°)
/// выдерживают заданный зазор от габарита препятствия.
/// </summary>
public static class BypassPlanner
{
    public static bool TryPlan(
        Point3 start,
        Point3 end,
        double radius,
        double clearance,
        IEnumerable<BypassBox> obstacles,
        Point3 sideDirection,
        double angleDegrees,
        out BypassPlan plan,
        out string error)
    {
        plan = null;
        error = null;
        var delta = end - start;
        var length = delta.Length();
        if (length < 1e-6)
        {
            error = "zero-length";
            return false;
        }

        var direction = delta * (1.0 / length);
        var expansion = Math.Max(0.0, radius + clearance);
        var intervals = new List<Tuple<double, double>>();
        var boxes = obstacles?.Where(b => b != null).ToList() ?? new List<BypassBox>();

        foreach (var box in boxes)
        {
            if (TryIntersectExpandedBox(start, direction, length, box, expansion, out var enter, out var exit))
                intervals.Add(Tuple.Create(enter, exit));
        }

        if (intervals.Count == 0)
        {
            error = "no-intersection";
            return false;
        }

        var enterAll = intervals.Min(i => i.Item1);
        var exitAll = intervals.Max(i => i.Item2);
        var side = sideDirection.Normalized();
        if (side.Length() < 0.5)
        {
            error = "no-side";
            return false;
        }

        var projections = boxes.SelectMany(Corners).Select(p => (p - start).Dot(side)).ToList();
        var offset = Math.Max(0.05, projections.Max() + expansion);
        var run = Math.Abs(angleDegrees - 90.0) < 0.001 ? 0.0 : offset / Math.Tan(angleDegrees * Math.PI / 180.0);
        var aDistance = enterAll - run;
        var dDistance = exitAll + run;
        if (aDistance < 0.08 || dDistance > length - 0.08)
        {
            error = "insufficient-length";
            return false;
        }

        var a = start + direction * aDistance;
        var b = a + direction * run + side * offset;
        var d = start + direction * dDistance;
        var c = d - direction * run + side * offset;
        plan = new BypassPlan
        {
            Points = new[] { start, a, b, c, d, end },
            Offset = offset,
            Run = run,
        };
        return true;
    }

    public static Point3 GetSideDirection(Point3 direction, bool right)
    {
        var d = direction.Normalized();
        var horizontal = new Point3(d.X, d.Y, 0);
        Point3 side;
        if (horizontal.Length() < 0.001)
        {
            // Для вертикальной трассы берём ось X как условное «вперёд»
            side = new Point3(0, d.Z >= 0 ? 1 : -1, 0);
        }
        else
        {
            side = new Point3(0, 0, 1).Cross(horizontal).Normalized();
        }

        return right ? side * -1.0 : side;
    }

    public static bool TryIntersectExpandedBox(
        Point3 origin,
        Point3 direction,
        double length,
        BypassBox box,
        double expansion,
        out double enter,
        out double exit)
    {
        enter = 0;
        exit = length;
        for (var axis = 0; axis < 3; axis++)
        {
            var o = origin[axis];
            var d = direction[axis];
            var min = box.Min[axis] - expansion;
            var max = box.Max[axis] + expansion;
            if (Math.Abs(d) < 1e-9)
            {
                if (o < min || o > max)
                    return false;
                continue;
            }

            var t0 = (min - o) / d;
            var t1 = (max - o) / d;
            if (t0 > t1) { var tmp = t0; t0 = t1; t1 = tmp; }
            enter = Math.Max(enter, t0);
            exit = Math.Min(exit, t1);
            if (enter > exit)
                return false;
        }

        return exit > 0.02 && enter < length - 0.02;
    }

    public static double DistanceToBox(Point3 point, BypassBox box)
    {
        var dx = Math.Max(0, Math.Max(box.Min.X - point.X, point.X - box.Max.X));
        var dy = Math.Max(0, Math.Max(box.Min.Y - point.Y, point.Y - box.Max.Y));
        var dz = Math.Max(0, Math.Max(box.Min.Z - point.Z, point.Z - box.Max.Z));
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    private static IEnumerable<Point3> Corners(BypassBox box)
    {
        foreach (var x in new[] { box.Min.X, box.Max.X })
            foreach (var y in new[] { box.Min.Y, box.Max.Y })
                foreach (var z in new[] { box.Min.Z, box.Max.Z })
                    yield return new Point3(x, y, z);
    }
}
