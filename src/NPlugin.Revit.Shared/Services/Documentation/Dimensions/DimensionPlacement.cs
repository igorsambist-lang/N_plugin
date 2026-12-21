using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace NPlugin.Services.Documentation.Dimensions;

/// <summary>Choose a dimension-line and text location in view coordinates, keeping paper clearance constant across scales.</summary>
internal sealed class DimensionPlacement
{
    private readonly ViewPlan _view;
    private readonly Plane _plane;
    private readonly PlanCropGeometry _crop;
    private readonly List<OutlineUV> _obstacles = new List<OutlineUV>();
    private readonly double _unit;

    public DimensionPlacement(ViewPlan view)
    {
        _view = view;
        _plane = view.GetAnnotationPlane();
        _crop = new PlanCropGeometry(view);
        _unit = Math.Max(1, view.Scale) / 304.8;
        foreach (var element in new FilteredElementCollector(view.Document, view.Id).WhereElementIsNotElementType())
        {
            if (!(element is Dimension || element is IndependentTag || element is TextNote || (element.ViewSpecific && element.Category?.CategoryType == CategoryType.Annotation))) continue;
            try
            {
                if (element is IndependentTag tag)
                {
                    var head = tag.TagHeadPosition.ProjectToPlane(_plane);
                    var halfWidth = Math.Max(4, Math.Min(25, (tag.TagText?.Length ?? 0) * 0.8)) * _unit;
                    _obstacles.Add(new OutlineUV(head - new UV(halfWidth, 2 * _unit), head + new UV(halfWidth, 2 * _unit)));
                    if (tag.HasLeader)
                        foreach (var reference in tag.GetTaggedReferences())
                        {
                            try
                            {
                                var end = tag.GetLeaderEnd(reference).ProjectToPlane(_plane);
                                if (tag.HasLeaderElbow(reference))
                                {
                                    var elbow = tag.GetLeaderElbow(reference).ProjectToPlane(_plane);
                                    _obstacles.AddRange(LineBoxes(end, elbow));
                                    _obstacles.AddRange(LineBoxes(elbow, head));
                                }
                                else _obstacles.AddRange(LineBoxes(end, head));
                            }
                            catch { }
                        }
                    continue;
                }
                if (element is Dimension dimension && !(dimension is SpotDimension) && dimension.Curve is Line dimensionLine)
                {
                    if (dimension.Segments.Size > 0)
                        foreach (DimensionSegment segment in dimension.Segments) AddDimensionSegment(segment.Origin, dimensionLine.Direction, segment.Value ?? 0);
                    else AddDimensionSegment(dimension.Origin, dimensionLine.Direction, dimension.Value ?? 0);
                    continue;
                }
                var box = element.get_BoundingBox(view);
                if (box == null) continue;
                var projected = Enumerable.Range(0, 8).Select(i => box.Transform.OfPoint(new XYZ((i & 1) == 0 ? box.Min.X : box.Max.X, (i & 2) == 0 ? box.Min.Y : box.Max.Y, (i & 4) == 0 ? box.Min.Z : box.Max.Z)).ProjectToPlane(_plane)).ToList();
                _obstacles.Add(new OutlineUV(new UV(projected.Min(p => p.U), projected.Min(p => p.V)), new UV(projected.Max(p => p.U), projected.Max(p => p.V))));
            }
            catch { }
        }
    }

    public Line Find(XYZ point, XYZ normal, XYZ target, XYZ support, double paperOffset)
    {
        var along = XYZ.BasisZ.CrossProduct(normal).Normalize();
        var z = _view.GenLevel?.ProjectElevation ?? point.Z;
        for (var index = 0; index < 12; index++)
        {
            var step = (index / 2 + 1) * paperOffset * (index % 2 == 0 ? 1 : -1) * _unit;
            var origin = new XYZ(point.X, point.Y, z) + along * step;
            var a = origin + normal * ((target - origin).DotProduct(normal));
            var b = origin + normal * ((support - origin).DotProduct(normal));
            if (a.DistanceTo(b) <= _view.Document.Application.ShortCurveTolerance) continue;
            var line = Line.CreateBound(a, b);
            if (Accepts(line)) return line;
        }
        return null;
    }

    public bool Accepts(Line line)
    {
        foreach (var box in Boxes(line))
            if (!_crop.AcceptsAnnotation(box) || _obstacles.Any(obstacle => obstacle.Intersects(box))) return false;
        return true;
    }

    public void Reserve(Line line) => _obstacles.AddRange(Boxes(line));

    private void AddDimensionSegment(XYZ origin, XYZ direction, double distance)
    {
        var midpoint = origin.ProjectToPlane(_plane);
        _obstacles.Add(new OutlineUV(midpoint - new UV(4 * _unit, 2 * _unit), midpoint + new UV(4 * _unit, 2 * _unit)));
        var a = (origin - direction * (distance / 2)).ProjectToPlane(_plane);
        var b = (origin + direction * (distance / 2)).ProjectToPlane(_plane);
        _obstacles.AddRange(LineBoxes(a, b));
    }
    private IEnumerable<OutlineUV> Boxes(Line line)
    {
        var a = line.GetEndPoint(0).ProjectToPlane(_plane);
        var b = line.GetEndPoint(1).ProjectToPlane(_plane);
        var midpoint = (a + b) / 2;
        // Text extent is a deliberately conservative paper-space estimate until Revit creates the native dimension.
        yield return new OutlineUV(midpoint - new UV(4 * _unit, 2 * _unit), midpoint + new UV(4 * _unit, 2 * _unit));
        foreach (var box in LineBoxes(a, b)) yield return box;
    }

    private IEnumerable<OutlineUV> LineBoxes(UV a, UV b)
    {
        var count = Math.Max(1, Math.Min(100, (int)Math.Ceiling(a.DistanceTo(b) / (6 * _unit))));
        var gap = 0.5 * _unit;
        for (var i = 0; i < count; i++)
        {
            var p = a + (b - a) * ((double)i / count);
            var q = a + (b - a) * ((double)(i + 1) / count);
            yield return new OutlineUV(new UV(Math.Min(p.U, q.U) - gap, Math.Min(p.V, q.V) - gap), new UV(Math.Max(p.U, q.U) + gap, Math.Max(p.V, q.V) + gap));
        }
    }
}
