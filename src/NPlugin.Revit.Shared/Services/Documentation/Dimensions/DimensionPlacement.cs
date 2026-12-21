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
    private readonly List<OutlineUV> _modelObstacles = new List<OutlineUV>();
    private readonly double _unit;

    public DimensionPlacement(ViewPlan view, bool avoidModelText)
    {
        _view = view;
        _plane = view.GetAnnotationPlane();
        _crop = new PlanCropGeometry(view);
        _unit = Math.Max(1, view.Scale) / 304.8;
        foreach (var element in new FilteredElementCollector(view.Document, view.Id).WhereElementIsNotElementType())
        {
            if (avoidModelText && element is MEPCurve curve) AddModelCurve(curve);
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

    private void AddModelCurve(MEPCurve curve)
    {
        try
        {
            if (!(curve.Location is LocationCurve location) || !TagElementExtensions.TryGetVisibleAxis(_view, location.Curve, out var start, out var end)) return;
            var connector = curve.GetConnectors().FirstOrDefault();
            var radius = connector == null ? _unit : connector.Shape == ConnectorProfileType.Round ? connector.Radius : Math.Max(connector.Width, connector.Height) / 2;
            var a = start.ProjectToPlane(_plane);
            var b = end.ProjectToPlane(_plane);
            var pieces = Math.Max(1, Math.Min(80, (int)Math.Ceiling(a.DistanceTo(b) / Math.Max(0.05, radius * 2))));
            for (var i = 0; i < pieces; i++)
            {
                var left = a + (b - a) * ((double)i / pieces);
                var right = a + (b - a) * ((double)(i + 1) / pieces);
                _modelObstacles.Add(new OutlineUV(new UV(Math.Min(left.U, right.U) - radius, Math.Min(left.V, right.V) - radius), new UV(Math.Max(left.U, right.U) + radius, Math.Max(left.V, right.V) + radius)));
            }
        }
        catch { }
    }

    public bool TryArrangeText(Dimension dimension, out List<OutlineUV> occupied)
    {
        occupied = new List<OutlineUV>();
        var placed = occupied;
        if (!(dimension.Curve is Line line)) return false;
        var direction = line.Direction;
        var across = XYZ.BasisZ.CrossProduct(direction).Normalize();
        var type = dimension.Document.GetElement(dimension.GetTypeId());
        var height = type?.get_Parameter(BuiltInParameter.TEXT_SIZE)?.AsDouble() * _view.Scale ?? 2.5 * _unit;
        if (height <= 0) height = 2.5 * _unit;
        try
        {
            if (dimension.Segments.Size > 0)
            {
                foreach (DimensionSegment segment in dimension.Segments)
                    if (!Arrange(segment.TextPosition, segment.ValueString, segment.IsTextPositionAdjustable(), position => segment.TextPosition = position)) return false;
                return true;
            }
            return Arrange(dimension.TextPosition, dimension.ValueString, dimension.IsTextPositionAdjustable(), position => dimension.TextPosition = position);
        }
        catch { return false; }

        bool Arrange(XYZ origin, string value, bool adjustable, Action<XYZ> move)
        {
            if (origin == null) return false;
            var candidates = new List<XYZ> { origin };
            if (adjustable)
                foreach (var distance in new[] { 2.0, 4.0, 6.0, 8.0 })
                    foreach (var axis in new[] { direction, -direction, across, -across }) candidates.Add(origin + axis * (distance * _unit));
            foreach (var candidate in candidates)
            {
                var text = TextBox(candidate, direction, Math.Max(4 * _unit, (value?.Length ?? 4) * height * 0.65) / 2 + _unit, height / 2 + _unit);
                if (!_crop.AcceptsAnnotation(text) || _obstacles.Any(item => item.Intersects(text)) || _modelObstacles.Any(item => item.Intersects(text)) || placed.Any(item => item.Intersects(text))) continue;
                if (!candidate.IsAlmostEqualTo(origin)) move(candidate);
                placed.Add(text);
                return true;
            }
            return false;
        }
    }

    public void ReserveText(IEnumerable<OutlineUV> boxes) => _obstacles.AddRange(boxes);

    private OutlineUV TextBox(XYZ center, XYZ direction, double halfWidth, double halfHeight)
    {
        var tangent = direction.Normalize();
        var normal = XYZ.BasisZ.CrossProduct(tangent).Normalize();
        var points = new[] { center - tangent * halfWidth - normal * halfHeight, center + tangent * halfWidth - normal * halfHeight, center + tangent * halfWidth + normal * halfHeight, center - tangent * halfWidth + normal * halfHeight }.Select(point => point.ProjectToPlane(_plane)).ToList();
        return new OutlineUV(new UV(points.Min(point => point.U), points.Min(point => point.V)), new UV(points.Max(point => point.U), points.Max(point => point.V)));
    }
    public Line Find(XYZ point, XYZ normal, XYZ target, XYZ support, double paperOffset, double minAlong = double.NegativeInfinity, double maxAlong = double.PositiveInfinity)
    {
        var along = XYZ.BasisZ.CrossProduct(normal).Normalize();
        var z = _view.GenLevel?.ProjectElevation ?? point.Z;
        for (var index = 0; index < 13; index++)
        {
            var step = index == 12 ? 0 : (index / 2 + 1) * paperOffset * (index % 2 == 0 ? 1 : -1) * _unit;
            var origin = new XYZ(point.X, point.Y, z) + along * step;
            var position = origin.DotProduct(along);
            if (position < minAlong - 1e-7 || position > maxAlong + 1e-7) continue;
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
