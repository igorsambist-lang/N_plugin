using System;
using System.Collections.Generic;
using System.Linq;

namespace NPlugin.Core.ClashAnalysis;

public sealed class MeshIntersectionResult
{
    public string State { get; set; } = "Clear";
    public double MinimumDistanceMillimeters { get; set; } = double.PositiveInfinity;
    public int TestedPairs { get; set; }
    public string Details { get; set; } = "";
}

public sealed class TriangleMeshIndex
{
    private readonly GeometryMesh _mesh;
    private readonly List<MeshTriangle> _triangles = new List<MeshTriangle>();
    private Node _root;

    public TriangleMeshIndex(GeometryMesh mesh)
    {
        _mesh = mesh ?? throw new ArgumentNullException(nameof(mesh));
        if (!mesh.IsValid()) { IsUsable = false; return; }
        for (var i = 0; i < mesh.TriangleIndices.Count; i += 3)
        {
            var triangle = new MeshTriangle(mesh.Vertices[mesh.TriangleIndices[i]], mesh.Vertices[mesh.TriangleIndices[i + 1]], mesh.Vertices[mesh.TriangleIndices[i + 2]]);
            if (triangle.Normal.LengthSquared <= 1e-16) continue;
            _triangles.Add(triangle);
        }
        IsUsable = _triangles.Count == mesh.TriangleIndices.Count / 3;
        if (_triangles.Count > 0) _root = Build(Enumerable.Range(0, _triangles.Count).ToList());
    }

    public bool IsUsable { get; }
    public int TriangleCount => _triangles.Count;
    public GeometryBoundingBox Bounds => _root?.Bounds;

    public MeshIntersectionResult Check(GeometryMesh moving, ClashVectorMillimeters translation, double clearanceMillimeters,
        int maximumPairs)
    {
        if (!IsUsable) return new MeshIntersectionResult { State = "Incomplete", Details = "Индекс препятствия содержит некорректные или вырожденные треугольники." };
        if (moving?.IsValid() != true) return new MeshIntersectionResult { State = "Incomplete", Details = "Перемещаемый mesh некорректен." };
        var result = new MeshIntersectionResult();
        for (var i = 0; i < moving.TriangleIndices.Count; i += 3)
        {
            var triangle = new MeshTriangle(moving.Vertices[moving.TriangleIndices[i]], moving.Vertices[moving.TriangleIndices[i + 1]],
                moving.Vertices[moving.TriangleIndices[i + 2]]).Translate(translation);
            if (triangle.Normal.LengthSquared <= 1e-16) return new MeshIntersectionResult { State = "Incomplete", Details = "Перемещаемый mesh содержит вырожденный треугольник." };
            foreach (var obstacle in Query(triangle.Bounds, clearanceMillimeters))
            {
                result.TestedPairs++;
                if (result.TestedPairs > maximumPairs)
                    return new MeshIntersectionResult { State = "Incomplete", Details = "Достигнут лимит проверок треугольников." };
                if (MeshTriangle.Intersects(triangle, obstacle))
                    return new MeshIntersectionResult { State = "Intersect", TestedPairs = result.TestedPairs, MinimumDistanceMillimeters = 0 };
                if (clearanceMillimeters > 0)
                {
                    var distance = MeshTriangle.Distance(triangle, obstacle);
                    result.MinimumDistanceMillimeters = Math.Min(result.MinimumDistanceMillimeters, distance);
                    if (distance < clearanceMillimeters)
                        return new MeshIntersectionResult { State = "Clearance", TestedPairs = result.TestedPairs, MinimumDistanceMillimeters = distance };
                }
            }
        }
        return result;
    }

    private IEnumerable<MeshTriangle> Query(GeometryBoundingBox bounds, double clearance)
    {
        var query = bounds.Expand(clearance);
        var result = new List<MeshTriangle>();
        Query(_root, query, result);
        return result;
    }

    private static void Query(Node node, GeometryBoundingBox bounds, List<MeshTriangle> result)
    {
        if (node == null || !node.Bounds.Intersects(bounds)) return;
        if (node.TriangleIndex >= 0) { result.Add(node.Triangle); return; }
        Query(node.Left, bounds, result);
        Query(node.Right, bounds, result);
    }

    private Node Build(List<int> indices)
    {
        var triangles = indices.Select(index => _triangles[index]).ToList();
        var bounds = GeometryBoundingBox.FromPoints(triangles.SelectMany(triangle => triangle.Points));
        if (indices.Count == 1) return new Node { Bounds = bounds, TriangleIndex = indices[0], Triangle = _triangles[indices[0]] };
        var size = new[] { bounds.Max.X - bounds.Min.X, bounds.Max.Y - bounds.Min.Y, bounds.Max.Z - bounds.Min.Z };
        var axis = size[0] >= size[1] && size[0] >= size[2] ? 0 : size[1] >= size[2] ? 1 : 2;
        indices.Sort((left, right) => _triangles[left].Center(axis).CompareTo(_triangles[right].Center(axis)));
        var middle = indices.Count / 2;
        return new Node
        {
            Bounds = bounds,
            TriangleIndex = -1,
            Left = Build(indices.Take(middle).ToList()),
            Right = Build(indices.Skip(middle).ToList()),
        };
    }

    private sealed class Node
    {
        public GeometryBoundingBox Bounds { get; set; }
        public int TriangleIndex { get; set; }
        public MeshTriangle Triangle { get; set; }
        public Node Left { get; set; }
        public Node Right { get; set; }
    }
}

internal sealed class MeshTriangle
{
    public MeshTriangle(ClashPointMillimeters a, ClashPointMillimeters b, ClashPointMillimeters c)
    {
        A = new Vector3(a); B = new Vector3(b); C = new Vector3(c);
        Normal = Vector3.Cross(B - A, C - A);
        Bounds = GeometryBoundingBox.FromPoints(Points);
    }
    public Vector3 A { get; }
    public Vector3 B { get; }
    public Vector3 C { get; }
    public Vector3 Normal { get; }
    public GeometryBoundingBox Bounds { get; }
    public IEnumerable<ClashPointMillimeters> Points => new[] { A.Point(), B.Point(), C.Point() };
    public double Center(int axis)
    {
        var center = (A + B + C) / 3;
        return axis == 0 ? center.X : axis == 1 ? center.Y : center.Z;
    }
    public MeshTriangle Translate(ClashVectorMillimeters value)
    {
        var delta = new Vector3(value);
        return new MeshTriangle((A + delta).Point(), (B + delta).Point(), (C + delta).Point());
    }

    public static bool Intersects(MeshTriangle left, MeshTriangle right)
    {
        if (!left.Bounds.Intersects(right.Bounds)) return false;
        foreach (var axis in Axes(left, right)) if (Separated(axis, left, right)) return false;
        return true;
    }

    public static double Distance(MeshTriangle left, MeshTriangle right)
    {
        var minimum = double.PositiveInfinity;
        foreach (var point in new[] { left.A, left.B, left.C }) minimum = Math.Min(minimum, PointTriangle(point, right));
        foreach (var point in new[] { right.A, right.B, right.C }) minimum = Math.Min(minimum, PointTriangle(point, left));
        foreach (var a in Edges(left))
            foreach (var b in Edges(right)) minimum = Math.Min(minimum, SegmentSegment(a.Item1, a.Item2, b.Item1, b.Item2));
        return Math.Sqrt(Math.Max(0, minimum));
    }

    private static IEnumerable<Vector3> Axes(MeshTriangle left, MeshTriangle right)
    {
        if (left.Normal.LengthSquared > 1e-16) yield return left.Normal;
        if (right.Normal.LengthSquared > 1e-16) yield return right.Normal;
        foreach (var a in Edges(left))
            foreach (var b in Edges(right))
            {
                var axis = Vector3.Cross(a.Item2 - a.Item1, b.Item2 - b.Item1);
                if (axis.LengthSquared > 1e-16) yield return axis;
            }
    }

    private static bool Separated(Vector3 axis, MeshTriangle left, MeshTriangle right)
    {
        if (axis.LengthSquared <= 1e-16) return false;
        var a = Project(left, axis);
        var b = Project(right, axis);
        const double epsilon = 1e-8;
        return a.Item2 < b.Item1 - epsilon || b.Item2 < a.Item1 - epsilon;
    }

    private static Tuple<double, double> Project(MeshTriangle triangle, Vector3 axis)
    {
        var values = new[] { Vector3.Dot(triangle.A, axis), Vector3.Dot(triangle.B, axis), Vector3.Dot(triangle.C, axis) };
        return Tuple.Create(values.Min(), values.Max());
    }

    private static double PointTriangle(Vector3 point, MeshTriangle triangle)
    {
        var normal = triangle.Normal;
        var length = normal.LengthSquared;
        if (length <= 1e-16) return Math.Min(PointSegment(point, triangle.A, triangle.B),
            Math.Min(PointSegment(point, triangle.B, triangle.C), PointSegment(point, triangle.C, triangle.A)));
        var projection = point - normal * (Vector3.Dot(point - triangle.A, normal) / length);
        if (Inside(projection, triangle)) return (point - projection).LengthSquared;
        return Math.Min(PointSegment(point, triangle.A, triangle.B),
            Math.Min(PointSegment(point, triangle.B, triangle.C), PointSegment(point, triangle.C, triangle.A)));
    }

    private static bool Inside(Vector3 point, MeshTriangle triangle)
    {
        var normal = triangle.Normal;
        return Vector3.Dot(Vector3.Cross(triangle.B - triangle.A, point - triangle.A), normal) >= -1e-10 &&
               Vector3.Dot(Vector3.Cross(triangle.C - triangle.B, point - triangle.B), normal) >= -1e-10 &&
               Vector3.Dot(Vector3.Cross(triangle.A - triangle.C, point - triangle.C), normal) >= -1e-10;
    }

    private static double PointSegment(Vector3 point, Vector3 a, Vector3 b)
    {
        var direction = b - a;
        var length = direction.LengthSquared;
        if (length <= 1e-20) return (point - a).LengthSquared;
        var t = Math.Max(0, Math.Min(1, Vector3.Dot(point - a, direction) / length));
        return (point - (a + direction * t)).LengthSquared;
    }

    private static double SegmentSegment(Vector3 p1, Vector3 q1, Vector3 p2, Vector3 q2)
    {
        var d1 = q1 - p1;
        var d2 = q2 - p2;
        var r = p1 - p2;
        var a = d1.LengthSquared;
        var e = d2.LengthSquared;
        var f = Vector3.Dot(d2, r);
        double s;
        double t;
        if (a <= 1e-20 && e <= 1e-20) return r.LengthSquared;
        if (a <= 1e-20) return PointSegment(p1, p2, q2);
        if (e <= 1e-20) return PointSegment(p2, p1, q1);
        var c = Vector3.Dot(d1, r);
        var b = Vector3.Dot(d1, d2);
        var denominator = a * e - b * b;
        s = denominator > 1e-20 ? Math.Max(0, Math.Min(1, (b * f - c * e) / denominator)) : 0;
        t = (b * s + f) / e;
        if (t < 0) { t = 0; s = Math.Max(0, Math.Min(1, -c / a)); }
        else if (t > 1) { t = 1; s = Math.Max(0, Math.Min(1, (b - c) / a)); }
        return (p1 + d1 * s - (p2 + d2 * t)).LengthSquared;
    }

    private static IEnumerable<Tuple<Vector3, Vector3>> Edges(MeshTriangle triangle)
    {
        yield return Tuple.Create(triangle.A, triangle.B);
        yield return Tuple.Create(triangle.B, triangle.C);
        yield return Tuple.Create(triangle.C, triangle.A);
    }
}

internal struct Vector3
{
    public Vector3(ClashPointMillimeters point) { X = point.X; Y = point.Y; Z = point.Z; }
    public Vector3(ClashVectorMillimeters value) { X = value.X; Y = value.Y; Z = value.Z; }
    public Vector3(double x, double y, double z) { X = x; Y = y; Z = z; }
    public double X { get; }
    public double Y { get; }
    public double Z { get; }
    public double LengthSquared => X * X + Y * Y + Z * Z;
    public static Vector3 operator +(Vector3 a, Vector3 b) => new Vector3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vector3 operator -(Vector3 a, Vector3 b) => new Vector3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vector3 operator *(Vector3 a, double b) => new Vector3(a.X * b, a.Y * b, a.Z * b);
    public static Vector3 operator /(Vector3 a, double b) => new Vector3(a.X / b, a.Y / b, a.Z / b);
    public static double Dot(Vector3 a, Vector3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    public static Vector3 Cross(Vector3 a, Vector3 b) => new Vector3(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    public ClashPointMillimeters Point() => new ClashPointMillimeters { X = X, Y = Y, Z = Z };
}
