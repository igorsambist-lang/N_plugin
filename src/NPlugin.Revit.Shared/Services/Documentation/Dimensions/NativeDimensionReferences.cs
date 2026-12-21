using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using NPlugin.Core.Documentation;
using NPlugin.Infrastructure;

namespace NPlugin.Services.Documentation.Dimensions;

public sealed class DimensionSource
{
    public RevitLinkInstance Link { get; set; }
    public DimensionSourceKind Kind { get; set; }
    public int Priority { get; set; }
    public Document Document(Document host) => Link == null ? host : Link.GetLinkDocument();
    public Transform Transform => Link == null ? Transform.Identity : Link.GetTotalTransform();
}

internal sealed class NativeDimensionReference
{
    public Reference Reference;
    public ElementId ElementId;
    public ElementId LinkId;
    public XYZ Point;
    public XYZ Normal;
    public double MinAlong;
    public double MaxAlong;
    public double MinZ = double.NegativeInfinity;
    public double MaxZ = double.PositiveInfinity;
    public DimensionSupport Support;
    public int Priority;
    public string Name;
    public Func<XYZ, double, bool> ContainsFace;

    public bool IsParallel(NativeDimensionReference other, double cosine) => Math.Abs(Normal.DotProduct(other.Normal)) >= cosine;
    public double DistanceTo(NativeDimensionReference other) => Math.Abs((other.Point - Point).DotProduct(Normal));
    public bool Covers(XYZ point, double tolerance, double? planElevation = null)
    {
        var along = XYZ.BasisZ.CrossProduct(Normal);
        var coordinate = point.DotProduct(along);
        var probe = planElevation.HasValue ? new XYZ(point.X, point.Y, planElevation.Value) : point;
        return coordinate >= MinAlong - tolerance && coordinate <= MaxAlong + tolerance && probe.Z >= MinZ - tolerance && probe.Z <= MaxZ + tolerance &&
            (ContainsFace == null || ContainsFace(probe, tolerance));
    }
}

internal static class NativeDimensionReferences
{
    private static XYZ Horizontal(XYZ vector) => new XYZ(vector.X, vector.Y, 0);

    public static NativeDimensionReference FromLine(Element element, Line line, Reference reference, DimensionSource source, DimensionSupport support)
    {
        if (reference == null) return null;
        var a = source.Transform.OfPoint(line.GetEndPoint(0));
        var b = source.Transform.OfPoint(line.GetEndPoint(1));
        var axis = Horizontal(b - a);
        if (axis.GetLength() < 1e-7) return null;
        axis = axis.Normalize();
        var normal = XYZ.BasisZ.CrossProduct(axis).Normalize();
        return Make(element, reference, (a + b) / 2, normal, new[] { a, b }, source, support);
    }

    public static NativeDimensionReference FromFace(Element element, PlanarFace face, Transform local, DimensionSource source, DimensionSupport support, Reference nativeReference = null)
    {
        var reference = nativeReference ?? face.Reference;
        if (reference == null) return null;
        var transform = source.Transform.Multiply(local);
        var normal = transform.OfVector(face.FaceNormal).Normalize();
        if (Math.Abs(normal.Z) > 0.01) return null;
        normal = Horizontal(normal).Normalize();
        var bounds = face.GetBoundingBox();
        var points = new[] { bounds.Min, bounds.Max, new UV(bounds.Min.U, bounds.Max.V), new UV(bounds.Max.U, bounds.Min.V) }
            .Select(uv => transform.OfPoint(face.Evaluate(uv))).ToArray();
        var result = Make(element, reference, transform.OfPoint(face.Origin), normal, points, source, support);
        result.MinZ = points.Min(p => p.Z);
        result.MaxZ = points.Max(p => p.Z);
        if (support == DimensionSupport.Wall) result.ContainsFace = FaceCoverage(face, transform);
        return result;
    }

    private static Func<XYZ, double, bool> FaceCoverage(PlanarFace face, Transform transform)
    {
        var origin = face.Origin;
        var x = face.XVector.Normalize();
        var y = face.YVector.Normalize();
        var inverse = transform.Inverse;
        UV Project(XYZ point) => new UV((point - origin).DotProduct(x), (point - origin).DotProduct(y));
        var boundaries = face.GetEdgesAsCurveLoops().Select(loop => loop.SelectMany(curve => curve.Tessellate()).Select(Project).ToList()).Where(loop => loop.Count >= 3).ToList();
        return (point, tolerance) =>
        {
            var probe = Project(inverse.OfPoint(point));
            var inside = false;
            foreach (var loop in boundaries)
            for (var index = 0; index < loop.Count; index++)
            {
                var a = loop[index];
                var b = loop[(index + 1) % loop.Count];
                var segment = b - a;
                var length = segment.GetLength();
                if (length > 1e-7)
                {
                    var t = Math.Max(0, Math.Min(1, (probe - a).DotProduct(segment) / (length * length)));
                    if (probe.DistanceTo(a + segment * t) <= Math.Max(tolerance, 1e-7)) return true;
                }
                if ((a.V > probe.V) != (b.V > probe.V) && probe.U < a.U + (b.U - a.U) * (probe.V - a.V) / (b.V - a.V)) inside = !inside;
            }
            return inside;
        };
    }

    public static double? PlanCutElevation(ViewPlan view)
    {
        try
        {
            using (var range = view.GetViewRange())
            {
                var level = view.Document.GetElement(range.GetLevelId(PlanViewPlane.CutPlane)) as Level ?? view.GenLevel;
                return level == null ? null : (double?)(level.ProjectElevation + range.GetOffset(PlanViewPlane.CutPlane));
            }
        }
        catch { return view.GenLevel?.ProjectElevation; }
    }

    private static NativeDimensionReference Make(Element element, Reference reference, XYZ point, XYZ normal, IReadOnlyList<XYZ> endpoints,
        DimensionSource source, DimensionSupport support)
    {
        var direction = XYZ.BasisZ.CrossProduct(normal);
        return new NativeDimensionReference
        {
            Reference = source.Link == null ? reference : LinkDimensionReference(reference, source.Link),
            ElementId = element.Id, LinkId = source.Link?.Id,
            Point = point, Normal = normal, MinAlong = endpoints.Min(p => p.DotProduct(direction)), MaxAlong = endpoints.Max(p => p.DotProduct(direction)),
            Support = support, Priority = source.Priority, Name = element.Name
        };
    }

    // NewDimension requires the native dimensioning representation of the linked reference.
    // Preserve the geometry path produced by CreateLinkReference and normalize only the RVTLINK token.
    private static Reference LinkDimensionReference(Reference reference, RevitLinkInstance link)
    {
        var linked = reference.CreateLinkReference(link);
        var document = link.Document;
        var stable = linked.ConvertToStableRepresentation(document);
        var tokens = stable.Split(':');
        var index = Array.FindIndex(tokens, token => token.StartsWith("RVTLINK/", StringComparison.Ordinal));
        if (index < 0) return linked;
        var parts = tokens.Take(index).ToList();
        if (parts.Count == 0 || parts.Last() != "0") parts.Add("0");
        parts.Add("RVTLINK");
        parts.AddRange(tokens.Skip(index + 1));
        try
        {
            var normalized = Reference.ParseFromStableRepresentation(document, string.Join(":", parts));
            if (normalized.ElementId == linked.ElementId && normalized.LinkedElementId == linked.LinkedElementId) return normalized;
        }
        catch (Exception ex) { NPlugin.Core.Log.Warn("SmartDimension linked reference: " + ex.Message); }
        return linked;
    }

    public static Reference RecreateReference(Document document, Reference reference)
    {
        if (reference.LinkedElementId != ElementId.InvalidElementId && document.GetElement(reference.ElementId) is RevitLinkInstance link)
        {
            try { return LinkDimensionReference(reference.CreateReferenceInLink(), link); }
            catch (Exception ex) { NPlugin.Core.Log.Warn("SmartDimension recreate linked reference: " + ex.Message); }
        }
        return Reference.ParseFromStableRepresentation(document, reference.ConvertToStableRepresentation(document));
    }
    public static IEnumerable<NativeDimensionReference> Sides(Element element, DimensionSource source, DimensionSupport support)
    {
        var options = new Options { ComputeReferences = true, IncludeNonVisibleObjects = false, DetailLevel = ViewDetailLevel.Fine };
        var geometry = element.get_Geometry(options);
        if (geometry == null) yield break;
        foreach (var reference in Faces(element, geometry, Transform.Identity, source, support)) yield return reference;
    }

    private static IEnumerable<NativeDimensionReference> Faces(Element element, GeometryElement geometry, Transform transform,
        DimensionSource source, DimensionSupport support)
    {
        foreach (var item in geometry)
        {
            if (item is Solid solid && solid.Faces.Size > 0)
            {
                foreach (var face in solid.Faces.OfType<PlanarFace>())
                {
                    var candidate = FromFace(element, face, transform, source, support);
                    if (candidate != null) yield return candidate;
                }
                foreach (var cylinder in solid.Faces.OfType<CylindricalFace>())
                {
                    if (cylinder.Reference == null || cylinder.Axis.GetLength() < 1e-7) continue;
                    var combined = source.Transform.Multiply(transform);
                    var axis = Horizontal(combined.OfVector(cylinder.Axis));
                    if (axis.GetLength() < 1e-7) continue;
                    var normal = XYZ.BasisZ.CrossProduct(axis.Normalize());
                    var radius = cylinder.get_Radius(0).GetLength();
                    if (radius <= 1e-7) continue;
                    var center = combined.OfPoint(cylinder.Origin);
                    foreach (var sign in new[] { -1, 1 })
                    {
                        var point = center + normal * (sign * radius);
                        yield return Make(element, cylinder.Reference, point, normal, new[] { point - axis, point + axis }, source, support);
                    }
                }
            }
            else if (item is GeometryInstance instance)
                foreach (var candidate in Faces(element, instance.GetSymbolGeometry(), transform.Multiply(instance.Transform), source, support))
                    yield return candidate;
        }
    }

    public static IEnumerable<NativeDimensionReference> Wall(Wall wall, DimensionSource source, WallAnchor anchor)
    {
        if (anchor == WallAnchor.CoreFace) yield break; // Native internal core face is not guaranteed by the API.
        if (anchor == WallAnchor.Center)
        {
            if (wall.Location is LocationCurve location && location.Curve is Line line)
            {
                var center = FromLine(wall, line, line.Reference ?? new Reference(wall), source, DimensionSupport.Wall);
                if (center != null) yield return center;
            }
            yield break;
        }
        foreach (var side in new[] { ShellLayerType.Interior, ShellLayerType.Exterior })
        foreach (var reference in HostObjectUtils.GetSideFaces(wall, side))
            if (wall.GetGeometryObjectFromReference(reference) is PlanarFace face)
            {
                var candidate = FromFace(wall, face, Transform.Identity, source, DimensionSupport.Wall, reference);
                if (candidate != null) yield return candidate;
            }
    }

    public static IEnumerable<NativeDimensionReference> Center(Element element, DimensionSource source)
    {
        if (element.Location is LocationCurve location && location.Curve is Line axis)
        {
            var candidate = FromLine(element, axis, axis.Reference ?? new Reference(element), source, DimensionSupport.Any);
            if (candidate != null) yield return candidate;
            // A coarse representation can expose an actual centerline reference when LocationCurve has none.
            var geometry = element.get_Geometry(new Options { ComputeReferences = true, DetailLevel = ViewDetailLevel.Coarse });
            if (geometry != null)
                foreach (var line in geometry.OfType<Line>())
                {
                    if (line.Reference == null || Math.Abs(line.Direction.DotProduct(axis.Direction)) < 0.9999 || axis.Distance(line.GetEndPoint(0)) > 1.0 / 304.8) continue;
                    var native = FromLine(element, line, line.Reference, source, DimensionSupport.Any);
                    if (native != null) yield return native;
                }
            yield break;
        }
        if (!(element is FamilyInstance instance) || !(instance.Location is LocationPoint locationPoint)) yield break;
        var transform = instance.GetTransform();
        foreach (var pair in new[] { (FamilyInstanceReferenceType.CenterLeftRight, transform.BasisX), (FamilyInstanceReferenceType.CenterFrontBack, transform.BasisY), (FamilyInstanceReferenceType.CenterElevation, transform.BasisZ) })
        {
            // Face-hosted or rotated families can expose their second plan reference on local Z.
            if (Math.Abs(pair.Item2.Z) > 0.01) continue;
            var normal = Horizontal(pair.Item2);
            if (normal.GetLength() < 1e-7) continue;
            normal = normal.Normalize();
            var direction = XYZ.BasisZ.CrossProduct(normal);
            var center = locationPoint.Point;
            foreach (var reference in instance.GetReferences(pair.Item1) ?? new List<Reference>())
            {
                var line = Line.CreateBound(center - direction, center + direction);
                var candidate = FromLine(element, line, reference, source, DimensionSupport.Any);
                if (candidate != null) yield return candidate;
            }
        }
    }
}
