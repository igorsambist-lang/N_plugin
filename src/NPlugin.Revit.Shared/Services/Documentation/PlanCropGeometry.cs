using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace NPlugin.Services.Documentation;

/// <summary>Crop boundaries projected to the same coordinates used by the tagging solver.</summary>
public sealed class PlanCropGeometry
{
    private readonly Plane _plane;
    private readonly List<List<UV>> _model;
    private readonly List<UV> _annotation;

    public PlanCropGeometry(ViewPlan view)
    {
        _plane = view.GetAnnotationPlane();
        var manager = view.GetCropRegionShapeManager();
        _model = view.CropBoxActive ? manager.GetCropShape().Select(Project).ToList() : new List<List<UV>>();
        if (view.get_Parameter(BuiltInParameter.VIEWER_ANNOTATION_CROP_ACTIVE)?.AsInteger() == 1)
            _annotation = Project(manager.GetAnnotationCropShape());
    }

    private List<UV> Project(CurveLoop loop) => loop.Select(c => c.GetEndPoint(0).ProjectToPlane(_plane)).ToList();

    public bool AcceptsAnchor(XYZ point) => point != null && (_model.Count == 0 || _model.Any(polygon => Contains(polygon, point.ProjectToPlane(_plane))));

    public bool AcceptsAnnotation(OutlineUV box) => _annotation == null || new[]
    {
        box.Min, box.Max, new UV(box.Min.U, box.Max.V), new UV(box.Max.U, box.Min.V)
    }.All(point => Contains(_annotation, point));

    public bool ClipAxis(ref XYZ start, ref XYZ end)
    {
        if (_model.Count == 0) return true;
        var a = start.ProjectToPlane(_plane);
        var b = end.ProjectToPlane(_plane);
        var direction = b - a;
        if (direction.GetLength() < 1e-9) return AcceptsAnchor(start);
        var parameters = new List<double> { 0, 1 };
        foreach (var polygon in _model)
        for (var i = 0; i < polygon.Count; i++)
        {
            var c = polygon[i];
            var edge = polygon[(i + 1) % polygon.Count] - c;
            var denominator = Cross(direction, edge);
            if (Math.Abs(denominator) < 1e-10) continue;
            var t = Cross(c - a, edge) / denominator;
            var u = Cross(c - a, direction) / denominator;
            if (t > 0 && t < 1 && u >= 0 && u <= 1) parameters.Add(t);
        }
        parameters.Sort();
        var bestStart = 0.0;
        var bestEnd = 0.0;
        for (var i = 1; i < parameters.Count; i++)
        {
            var left = parameters[i - 1];
            var right = parameters[i];
            if (right - left <= bestEnd - bestStart) continue;
            var midpoint = a + direction * ((left + right) / 2);
            if (_model.Any(polygon => Contains(polygon, midpoint)))
            {
                bestStart = left;
                bestEnd = right;
            }
        }
        if (bestEnd <= bestStart) return false;
        var axis = end - start;
        end = start + axis * bestEnd;
        start += axis * bestStart;
        return true;
    }

    private static bool Contains(IReadOnlyList<UV> polygon, UV point)
    {
        var inside = false;
        for (var i = 0; i < polygon.Count; i++)
        {
            var a = polygon[i];
            var b = polygon[(i + 1) % polygon.Count];
            var edge = b - a;
            var relative = point - a;
            if (Math.Abs(Cross(edge, relative)) < 1e-7 && relative.DotProduct(edge) >= -1e-7 && relative.DotProduct(edge) <= edge.DotProduct(edge) + 1e-7)
                return true;
            if ((a.V > point.V) != (b.V > point.V) && point.U < a.U + (b.U - a.U) * (point.V - a.V) / (b.V - a.V)) inside = !inside;
        }
        return inside;
    }

    private static double Cross(UV a, UV b) => a.U * b.V - a.V * b.U;
}
