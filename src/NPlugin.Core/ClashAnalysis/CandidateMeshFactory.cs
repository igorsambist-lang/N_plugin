using System;
using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.Coordination;

namespace NPlugin.Core.ClashAnalysis;

public static class CandidateMeshFactory
{
    public static List<GeometryMesh> Meshes(SolutionCandidate candidate, AnalysisGeometrySnapshot geometry)
    {
        if (candidate == null) throw new ArgumentNullException(nameof(candidate));
        var target = geometry.Elements.SingleOrDefault(item => SameTarget(item.Identity, candidate.Target));
        if (target?.Mesh?.IsValid() != true || target.Bounds == null) return new List<GeometryMesh>();
        if (candidate.Kind == ClashDisposition.Move)
            return candidate.Translation == null ? new List<GeometryMesh>() : new List<GeometryMesh> { Translate(target.Mesh, candidate.Translation) };
        if (candidate.Kind == ClashDisposition.LocalReroute && candidate.ProposedCenterline.Count >= 2)
        {
            var result = new List<GeometryMesh>();
            for (var i = 1; i < candidate.ProposedCenterline.Count; i++)
                result.Add(SweptBox(candidate.ProposedCenterline[i - 1], candidate.ProposedCenterline[i], target.Bounds));
            return result;
        }
        return new List<GeometryMesh>();
    }

    public static GeometryBoundingBox Bounds(IEnumerable<GeometryMesh> meshes) => GeometryBoundingBox.FromPoints(
        (meshes ?? Enumerable.Empty<GeometryMesh>()).Where(mesh => mesh != null).SelectMany(mesh => mesh.Vertices));

    private static bool SameTarget(ClashElementIdentity left, ClashElementIdentity right)
    {
        if (left == null || right == null || left.ModelId != right.ModelId) return false;
        if (!string.IsNullOrWhiteSpace(left.UniqueId) && left.UniqueId == right.UniqueId && left.LinkInstanceId == right.LinkInstanceId) return true;
        return !string.IsNullOrWhiteSpace(left.InstancePath) && left.InstancePath == right.InstancePath;
    }

    private static GeometryMesh Translate(GeometryMesh source, ClashVectorMillimeters value)
    {
        return new GeometryMesh
        {
            Vertices = source.Vertices.Select(point => new ClashPointMillimeters
            {
                X = point.X + value.X,
                Y = point.Y + value.Y,
                Z = point.Z + value.Z,
            }).ToList(),
            TriangleIndices = source.TriangleIndices.ToList(),
        };
    }

    private static GeometryMesh SweptBox(ClashPointMillimeters start, ClashPointMillimeters end, GeometryBoundingBox sourceBounds)
    {
        var direction = new Vector3(end) - new Vector3(start);
        var length = Math.Sqrt(direction.LengthSquared);
        if (length <= 1e-6) return new GeometryMesh();
        direction = direction / length;
        var reference = Math.Abs(direction.Z) < 0.9 ? new Vector3(0, 0, 1) : new Vector3(0, 1, 0);
        var u = Vector3.Cross(direction, reference);
        u = u / Math.Sqrt(u.LengthSquared);
        var v = Vector3.Cross(direction, u);
        var x = sourceBounds.Max.X - sourceBounds.Min.X;
        var y = sourceBounds.Max.Y - sourceBounds.Min.Y;
        var z = sourceBounds.Max.Z - sourceBounds.Min.Z;
        var halfU = x >= y && x >= z ? Math.Max(y, z) / 2 : y >= z ? Math.Max(x, z) / 2 : Math.Max(x, y) / 2;
        var halfV = halfU;
        var vertices = new List<ClashPointMillimeters>();
        foreach (var center in new[] { new Vector3(start), new Vector3(end) })
            foreach (var signU in new[] { -1.0, 1.0 })
                foreach (var signV in new[] { -1.0, 1.0 })
                {
                    var point = center + u * (halfU * signU) + v * (halfV * signV);
                    vertices.Add(point.Point());
                }
        var indices = new[]
        {
            0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7,
            0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5,
            2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7,
        };
        return new GeometryMesh { Vertices = vertices, TriangleIndices = indices.ToList() };
    }
}
