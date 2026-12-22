using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace NPlugin.Services.Documentation.Dimensions;

internal sealed class DimensionFootprint
{
    public List<OutlineUV> Lines { get; } = new List<OutlineUV>();
    public List<OutlineUV> Text { get; } = new List<OutlineUV>();
    public List<OutlineUV> Witnesses { get; } = new List<OutlineUV>();
    public List<OutlineUV> Leaders { get; } = new List<OutlineUV>();
    public IEnumerable<OutlineUV> Primary => Lines.Concat(Text);
    public IEnumerable<OutlineUV> Extensions => Witnesses.Concat(Leaders);
}

/// <summary>Choose a dimension-line and text location in view coordinates, keeping paper clearance constant across scales.</summary>
internal sealed class DimensionPlacement
{
    private readonly ViewPlan _view;
    private readonly Func<bool> _shouldCancel;
    private readonly Action _checkpoint;
    private readonly Plane _plane;
    private readonly PlanCropGeometry _crop;
    private readonly List<OutlineUV> _obstacles = new List<OutlineUV>();
    private readonly List<OutlineUV> _annotationText = new List<OutlineUV>();
    private readonly List<OutlineUV> _modelObstacles = new List<OutlineUV>();
    private readonly List<OutlineUV> _referenceTextObstacles = new List<OutlineUV>();
    private readonly OutlineSpatialIndex _modelIndex;
    private readonly OutlineSpatialIndex _referenceIndex;
    private readonly OutlineSpatialIndex _annotationIndex;
    private readonly Dictionary<ElementId, DimensionFootprint> _dimensions = new Dictionary<ElementId, DimensionFootprint>();
    private readonly List<DimensionFootprint> _analysisDimensions = new List<DimensionFootprint>();
    private readonly double _unit;
    private readonly bool _dense;
    private readonly bool _strictDenseText;
    public bool IsDense => _dense;
    private ElementId _ignoredDimension;
    private OutlineSpatialIndex _reservedPrimaryIndex, _reservedCompleteIndex, _reservedWitnessIndex, _reservedTextIndex;
    public ElementId IgnoredDimension { get => _ignoredDimension; set { if (_ignoredDimension != value) { _ignoredDimension = value; InvalidateReservedIndexes(); } } }
    private double IndexCellSize => Math.Max(1, _unit * 40);
    private OutlineSpatialIndex ReservedPrimaryIndex => _reservedPrimaryIndex ?? (_reservedPrimaryIndex = new OutlineSpatialIndex(ReservedDimensions.SelectMany(Primary), IndexCellSize));
    private OutlineSpatialIndex ReservedCompleteIndex => _reservedCompleteIndex ?? (_reservedCompleteIndex = new OutlineSpatialIndex(ReservedDimensions.SelectMany(Primary).Concat(ReservedWitnesses), IndexCellSize));
    private OutlineSpatialIndex ReservedWitnessIndex => _reservedWitnessIndex ?? (_reservedWitnessIndex = new OutlineSpatialIndex(ReservedWitnesses, IndexCellSize));
    private OutlineSpatialIndex ReservedTextIndex => _reservedTextIndex ?? (_reservedTextIndex = new OutlineSpatialIndex(ReservedText, IndexCellSize));
    private void InvalidateReservedIndexes() { _reservedPrimaryIndex = _reservedCompleteIndex = _reservedWitnessIndex = _reservedTextIndex = null; }
    private IEnumerable<DimensionFootprint> ReservedDimensions => _dimensions.Where(pair => pair.Key != IgnoredDimension).Select(pair => pair.Value).Concat(_analysisDimensions);
    private IEnumerable<OutlineUV> Primary(DimensionFootprint footprint) => _dense ? footprint.Primary : footprint.Primary.Concat(footprint.Leaders);
    private IEnumerable<OutlineUV> Obstacles => _obstacles.Concat(ReservedDimensions.SelectMany(Primary));
    private IEnumerable<OutlineUV> ReservedWitnesses => ReservedDimensions.SelectMany(footprint => footprint.Extensions);
    private IEnumerable<OutlineUV> ReservedText => _annotationText.Concat(ReservedDimensions.SelectMany(footprint => footprint.Text));

    public DimensionPlacement(ViewPlan view, bool avoidModelText) : this(view, avoidModelText, false) { }

    public DimensionPlacement(ViewPlan view, bool avoidModelText, bool strictDenseText) : this(view, avoidModelText, strictDenseText, false) { }

    public DimensionPlacement(ViewPlan view, bool avoidModelText, bool strictDenseText, bool densePlan) : this(view, avoidModelText, strictDenseText, densePlan, null, null) { }

    public DimensionPlacement(ViewPlan view, bool avoidModelText, bool strictDenseText, bool densePlan, Func<bool> shouldCancel, Action checkpoint)
    {
        _view = view;
        _shouldCancel = shouldCancel;
        _checkpoint = checkpoint;
        _plane = view.GetAnnotationPlane();
        _crop = new PlanCropGeometry(view);
        _unit = Math.Max(1, view.Scale) / 304.8;
        _dense = view.Scale >= 150 || densePlan;
        _strictDenseText = _dense && strictDenseText;
        var collected = 0;
        foreach (var element in new FilteredElementCollector(view.Document, view.Id).WhereElementIsNotElementType())
        {
            if (shouldCancel?.Invoke() == true) break;
            if (++collected % 50 == 0) checkpoint?.Invoke();
            if (avoidModelText && element is MEPCurve curve) AddModelCurve(curve);
            else if (avoidModelText && element is FamilyInstance family && family.Category?.CategoryType == CategoryType.Model)
            {
                var modelBounds = ProjectBounds(family);
                if (modelBounds != null) _modelObstacles.Add(modelBounds);
            }
            if (_dense && avoidModelText)
            {
                if (element is Grid grid && grid.Curve is Line gridLine) AddReferenceLine(gridLine, Transform.Identity, 0);
                else if (element is Wall wall && wall.Location is LocationCurve wallLocation && wallLocation.Curve is Line wallLine) AddReferenceLine(wallLine, Transform.Identity, wall.Width);
                else if (element is RevitLinkInstance link && link.GetLinkDocument() is Document linked)
                {
                    var transform = link.GetTotalTransform();
                    foreach (var linkedGrid in new FilteredElementCollector(linked).OfClass(typeof(Grid)).Cast<Grid>())
                        if (linkedGrid.Curve is Line axis) AddReferenceLine(axis, transform, 0);
                    foreach (var linkedWall in new FilteredElementCollector(linked).OfClass(typeof(Wall)).Cast<Wall>())
                        if (linkedWall.Location is LocationCurve location && location.Curve is Line axis) AddReferenceLine(axis, transform, linkedWall.Width);
                }
            }
            if (!(element is Dimension || element is IndependentTag || element is TextNote || (element.ViewSpecific && element.Category?.CategoryType == CategoryType.Annotation))) continue;
            try
            {
                if (element is IndependentTag tag)
                {
                    var head = tag.TagHeadPosition.ProjectToPlane(_plane);
                    var halfWidth = Math.Max(4, Math.Min(25, (tag.TagText?.Length ?? 0) * 0.8)) * _unit;
                    var headBox = new OutlineUV(head - new UV(halfWidth, 2 * _unit), head + new UV(halfWidth, 2 * _unit));
                    _obstacles.Add(headBox);
                    _annotationText.Add(headBox);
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
                    _dimensions[dimension.Id] = DimensionBoxes(dimension);
                    continue;
                }
                var box = element.get_BoundingBox(view);
                if (box == null) continue;
                var projected = Enumerable.Range(0, 8).Select(i => box.Transform.OfPoint(new XYZ((i & 1) == 0 ? box.Min.X : box.Max.X, (i & 2) == 0 ? box.Min.Y : box.Max.Y, (i & 4) == 0 ? box.Min.Z : box.Max.Z)).ProjectToPlane(_plane)).ToList();
                var bounds = new OutlineUV(new UV(projected.Min(p => p.U), projected.Min(p => p.V)), new UV(projected.Max(p => p.U), projected.Max(p => p.V)));
                _obstacles.Add(bounds);
                if (element is TextNote || element is SpotDimension) _annotationText.Add(bounds);
            }
            catch { }
        }
        var cellSize = Math.Max(1, _unit * 40);
        _modelIndex = new OutlineSpatialIndex(_modelObstacles, cellSize);
        _referenceIndex = new OutlineSpatialIndex(_referenceTextObstacles, cellSize);
        _annotationIndex = new OutlineSpatialIndex(_obstacles, cellSize);
    }

    private void AddReferenceLine(Line line, Transform transform, double width)
    {
        try
        {
            var a = transform.OfPoint(line.GetEndPoint(0));
            var b = transform.OfPoint(line.GetEndPoint(1));
            var delta = b - a;
            var axis = new XYZ(delta.X, delta.Y, 0);
            if (axis.GetLength() < 1e-6) return;
            var normal = XYZ.BasisZ.CrossProduct(axis.Normalize());
            foreach (var offset in width > 1e-6 ? new[] { -width / 2, width / 2 } : new[] { 0.0 })
            {
                var start = a + normal * offset;
                var end = b + normal * offset;
                if (_crop.ClipAxis(ref start, ref end))
                {
                    // Datum extensions can be visible in the annotation margin beyond the model crop.
                    if (width <= 1e-6) { start = a; end = b; }
                    _referenceTextObstacles.AddRange(LineBoxes(start.ProjectToPlane(_plane), end.ProjectToPlane(_plane)));
                }
            }
        }
        catch { }
    }

    private OutlineUV ProjectBounds(Element element)
    {
        try
        {
            var box = element.get_BoundingBox(_view);
            if (box == null) return null;
            var projected = Enumerable.Range(0, 8).Select(i => box.Transform.OfPoint(new XYZ((i & 1) == 0 ? box.Min.X : box.Max.X, (i & 2) == 0 ? box.Min.Y : box.Max.Y, (i & 4) == 0 ? box.Min.Z : box.Max.Z)).ProjectToPlane(_plane)).ToList();
            return new OutlineUV(new UV(projected.Min(p => p.U), projected.Min(p => p.V)), new UV(projected.Max(p => p.U), projected.Max(p => p.V)));
        }
        catch { return null; }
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
        var placedLeaders = new List<OutlineUV>();
        if (!(dimension.Curve is Line line)) return false;
        var direction = line.Direction;
        var across = XYZ.BasisZ.CrossProduct(direction).Normalize();
        var height = TextHeight(dimension);
        try
        {
            var own = DimensionBoxes(dimension);
            var obstacles = Obstacles.ToList();
            var witnessObstacles = _dense ? ReservedWitnesses.Concat(own.Witnesses).ToList() : new List<OutlineUV>();
            var textObstacles = ReservedText.ToList();
            if (dimension.Segments.Size > 0)
            {
                foreach (DimensionSegment segment in dimension.Segments)
                    if (!Arrange(segment.Origin, segment.Value ?? 0, segment.TextPosition, segment.ValueString, segment.IsTextPositionAdjustable(), position => segment.TextPosition = position, position => segment.LeaderEndPosition = position, own, obstacles, witnessObstacles, textObstacles)) return false;
                return true;
            }
            return Arrange(dimension.Origin, dimension.Value ?? 0, dimension.TextPosition, dimension.ValueString, dimension.IsTextPositionAdjustable(), position => dimension.TextPosition = position, position => dimension.LeaderEndPosition = position, own, obstacles, witnessObstacles, textObstacles);
        }
        catch { return false; }

        bool Arrange(XYZ anchor, double distance, XYZ origin, string value, bool adjustable, Action<XYZ> move, Action<XYZ> moveLeader, DimensionFootprint own, List<OutlineUV> obstacles, List<OutlineUV> witnessObstacles, List<OutlineUV> textObstacles)
        {
            if (origin == null) return false;
            var candidates = new List<XYZ> { origin };
            if (adjustable)
                foreach (var displacement in _dense ? new[] { 1.0, 2.0, 3.0, 4.0, 6.0, 8.0, 10.0, 12.0, 14.0, 16.0 } : new[] { 2.0, 4.0, 6.0, 8.0, 10.0, 12.0 })
                    foreach (var axis in _dense ? new[] { across, -across, direction, -direction, (direction + across).Normalize(), (direction - across).Normalize(), (-direction + across).Normalize(), (-direction - across).Normalize() } : new[] { direction, -direction, across, -across }) candidates.Add(origin + axis * (displacement * _unit));
            var ranked = candidates.Select(position => new { Position = position, Text = DimensionTextBox(position, direction, value, height) });
            if (_dense) ranked = ranked.OrderBy(item => _referenceIndex.Intersects(item.Text) ? 1 : 0).ThenBy(item => item.Position.IsAlmostEqualTo(origin) ? 0 : own.Lines.Any(box => box.Intersects(item.Text)) ? 2 : 1).ThenBy(item => item.Position.DistanceTo(origin));
            foreach (var item in ranked)
            {
                var candidate = item.Position;
                var text = item.Text;
                if (!_crop.AcceptsAnnotation(text) || obstacles.Any(box => box.Intersects(text)) || witnessObstacles.Any(box => box.Intersects(text)) || _modelIndex.Intersects(text) || _strictDenseText && _referenceIndex.Intersects(text) || placed.Any(box => box.Intersects(text)) || placedLeaders.Any(box => box.Intersects(text))) continue;
                // A moved value may gain a native leader. Reject routes through other readable values.
                if (!candidate.IsAlmostEqualTo(origin))
                {
                    if (!_dense) { move(candidate); placed.Add(text); return true; }
                    var leaderPoint = anchor == null ? null : anchor + direction * Math.Max(-distance / 2, Math.Min(distance / 2, (candidate - anchor).DotProduct(direction)));
                    var route = leaderPoint == null ? new List<OutlineUV>() : LineBoxes(leaderPoint.ProjectToPlane(_plane), candidate.ProjectToPlane(_plane)).ToList();
                    if (route.Any(box => textObstacles.Concat(placed).Any(other => other.Intersects(box)))) continue;
                    move(candidate);
                    // Revit supports placing the native leader endpoint on its associated segment.
                    if (leaderPoint != null)
                    {
                        try { moveLeader(leaderPoint); }
                        catch { }
                    }
                    placedLeaders.AddRange(route);
                }
                placed.Add(text);
                return true;
            }
            return false;
        }
    }

    private double TextHeight(Dimension dimension)
    {
        var type = dimension.Document.GetElement(dimension.GetTypeId());
        var height = type?.get_Parameter(BuiltInParameter.TEXT_SIZE)?.AsDouble() * _view.Scale ?? 2.5 * _unit;
        return height > 0 ? height : 2.5 * _unit;
    }

    private OutlineUV DimensionTextBox(XYZ position, XYZ direction, string value, double height) => TextBox(position, direction, Math.Max(4 * _unit, (value?.Length ?? 4) * height * 0.65) / 2 + _unit, height / 2 + (_strictDenseText ? 1.3 : 1.0) * _unit);

    public DimensionFootprint DimensionBoxes(Dimension dimension)
    {
        var footprint = new DimensionFootprint();
        if (!(dimension.Curve is Line line)) return footprint;
        var height = TextHeight(dimension);
        var ticks = new List<XYZ>();
        if (dimension.Segments.Size > 0)
            foreach (DimensionSegment segment in dimension.Segments) Add(segment.Origin, segment.Value ?? 0, segment.TextPosition, segment.ValueString, () => segment.LeaderEndPosition);
        else Add(dimension.Origin, dimension.Value ?? 0, dimension.TextPosition, dimension.ValueString, () => dimension.LeaderEndPosition);
        if (_dense) AddWitnesses(dimension, line.Direction, ticks, footprint.Witnesses);
        return footprint;

        void Add(XYZ origin, double distance, XYZ text, string value, Func<XYZ> leaderEnd)
        {
            var start = origin - line.Direction * (distance / 2);
            var endPoint = origin + line.Direction * (distance / 2);
            ticks.Add(start); ticks.Add(endPoint);
            var a = start.ProjectToPlane(_plane);
            var b = endPoint.ProjectToPlane(_plane);
            footprint.Lines.AddRange(LineBoxes(a, b));
            footprint.Lines.Add(TickBox(a)); footprint.Lines.Add(TickBox(b));
            if (text == null) return;
            footprint.Text.Add(DimensionTextBox(text, line.Direction, value, height));
            if (dimension.HasLeader)
            {
                try
                {
                    var end = leaderEnd();
                    if (end != null && end.DistanceTo(text) > _unit)
                    {
                        footprint.Leaders.AddRange(LineBoxes(text.ProjectToPlane(_plane), end.ProjectToPlane(_plane)));
                        var projected = origin + line.Direction * (end - origin).DotProduct(line.Direction);
                        if (_dense && projected.DistanceTo(end) > _unit) footprint.Leaders.AddRange(LineBoxes(end.ProjectToPlane(_plane), projected.ProjectToPlane(_plane)));
                    }
                }
                catch { }
            }
        }
    }

    private void AddWitnesses(Dimension dimension, XYZ direction, List<XYZ> ticks, List<OutlineUV> witnesses)
    {
        var doc = dimension.Document;
        var along = XYZ.BasisZ.CrossProduct(direction).Normalize();
        var available = ticks.OrderBy(p => p.DotProduct(direction)).GroupBy(p => Math.Round(p.DotProduct(direction) * 3048)).Select(group => group.First()).ToList();
        var anchors = new List<(double Axis, double Min, double Max)>();
        foreach (Reference reference in dimension.References)
        {
            try
            {
                var element = doc.GetElement(reference.ElementId);
                var transform = Transform.Identity;
                if (element is RevitLinkInstance link && reference.LinkedElementId != ElementId.InvalidElementId)
                {
                    element = link.GetLinkDocument()?.GetElement(reference.LinkedElementId);
                    transform = link.GetTotalTransform();
                }
                if (element == null) continue;
                XYZ[] points;
                if (element is Grid grid && grid.Curve is Line gridLine) points = new[] { gridLine.GetEndPoint(0), gridLine.GetEndPoint(1) };
                else if (element.Location is LocationCurve location && location.Curve is Line axis) points = new[] { axis.GetEndPoint(0), axis.GetEndPoint(1) };
                else if (element.Location is LocationPoint locationPoint) points = new[] { locationPoint.Point };
                else continue;
                var transformed = points.Select(p => transform.OfPoint(p)).ToList();
                anchors.Add((transformed.Average(p => p.DotProduct(direction)), transformed.Min(p => p.DotProduct(along)), transformed.Max(p => p.DotProduct(along))));
            }
            catch { }
        }
        if (available.Count != anchors.Count) return;
        var sorted = anchors.OrderBy(anchor => anchor.Axis).ToList();
        for (var i = 0; i < available.Count; i++)
        {
            var tick = available[i];
            var anchor = sorted[i];
            var current = tick.DotProduct(along);
            var nearest = Math.Max(anchor.Min, Math.Min(anchor.Max, current));
            // Extend only along the witness direction from the tick toward the referenced finite axis.
            var end = tick + along * (nearest - current);
            if (end.DistanceTo(tick) > 0.5 * _unit) witnesses.AddRange(LineBoxes(tick.ProjectToPlane(_plane), end.ProjectToPlane(_plane)));
        }
    }

    public void ReserveDimension(ElementId id, DimensionFootprint boxes, bool analysis)
    {
        if (IgnoredDimension != null) _dimensions.Remove(IgnoredDimension);
        if (analysis) _analysisDimensions.Add(boxes);
        else _dimensions[id] = boxes;
        InvalidateReservedIndexes();
    }

    public bool AcceptsNative(DimensionFootprint footprint)
    {
        if (!Primary(footprint).All(box => _crop.AcceptsAnnotation(box) && !_annotationIndex.Intersects(box) && !ReservedPrimaryIndex.Intersects(box))) return false;
        if (!_dense) return true;
        return !footprint.Text.Any(box => (ReservedWitnessIndex.Intersects(box) || footprint.Witnesses.Any(item => item.Intersects(box)))) &&
            (!_strictDenseText || !footprint.Text.Any(box => (_modelIndex.Intersects(box) || _referenceIndex.Intersects(box)))) &&
            !footprint.Extensions.Any(box => ReservedTextIndex.Intersects(box)) &&
            !footprint.Text.SelectMany((box, index) => footprint.Text.Skip(index + 1).Where(other => other.Intersects(box))).Any();
    }

    private OutlineUV TextBox(XYZ center, XYZ direction, double halfWidth, double halfHeight)
    {
        var tangent = direction.Normalize();
        var normal = XYZ.BasisZ.CrossProduct(tangent).Normalize();
        var points = new[] { center - tangent * halfWidth - normal * halfHeight, center + tangent * halfWidth - normal * halfHeight, center + tangent * halfWidth + normal * halfHeight, center - tangent * halfWidth + normal * halfHeight }.Select(point => point.ProjectToPlane(_plane)).ToList();
        return new OutlineUV(new UV(points.Min(point => point.U), points.Min(point => point.V)), new UV(points.Max(point => point.U), points.Max(point => point.V)));
    }
    public Line Find(XYZ point, XYZ normal, XYZ target, XYZ support, double paperOffset, double minAlong = double.NegativeInfinity, double maxAlong = double.PositiveInfinity)
        => FindCandidates(point, normal, target, support, paperOffset, minAlong, maxAlong).FirstOrDefault();

    public IEnumerable<Line> FindCandidates(XYZ point, XYZ normal, XYZ target, XYZ support, double paperOffset, double minAlong = double.NegativeInfinity, double maxAlong = double.PositiveInfinity, Func<bool> shouldStop = null)
    {
        var along = XYZ.BasisZ.CrossProduct(normal).Normalize();
        var z = _view.GenLevel?.ProjectElevation ?? point.Z;
        var candidates = new List<(Line Line, double Score, int TextPenalty, double Offset)>();
        var dense = _dense;
        var positions = dense ? 65 : 25;
        for (var index = 0; index < positions; index++)
        {
            if (_shouldCancel?.Invoke() == true || shouldStop?.Invoke() == true) break;
            if (index > 0 && index % 16 == 0) _checkpoint?.Invoke();
            var step = index == positions - 1 ? 0 : (index / 2 + 1) * paperOffset * (dense ? 0.25 : 0.5) * (index % 2 == 0 ? 1 : -1) * _unit;
            var origin = new XYZ(point.X, point.Y, z) + along * step;
            var position = origin.DotProduct(along);
            if (position < minAlong - 1e-7 || position > maxAlong + 1e-7) continue;
            var a = origin + normal * ((target - origin).DotProduct(normal));
            var b = origin + normal * ((support - origin).DotProduct(normal));
            if (a.DistanceTo(b) <= _view.Document.Application.ShortCurveTolerance) continue;
            var line = Line.CreateBound(a, b);
            if (Accepts(line)) candidates.Add((line, ModelCrossingScore(line), _dense ? TextClearancePenalty(line) : 0, Math.Abs(step)));
        }
        return candidates.OrderBy(item => item.Score).ThenBy(item => item.TextPenalty).ThenBy(item => item.Offset).Select(item => item.Line);
    }

    private int TextClearancePenalty(Line line)
    {
        var midpoint = line.Evaluate(0.5, true);
        var tangent = line.Direction;
        var normal = XYZ.BasisZ.CrossProduct(tangent);
        var value = Math.Round(line.Length * 304.8).ToString(System.Globalization.CultureInfo.InvariantCulture);
        bool Clear(XYZ center)
        {
            var box = DimensionTextBox(center, tangent, value, 2.5 * _unit);
            return _crop.AcceptsAnnotation(box) && !_annotationIndex.Intersects(box) && !_modelIndex.Intersects(box) && !_referenceIndex.Intersects(box) && !ReservedCompleteIndex.Intersects(box);
        }
        if (Clear(midpoint + normal * (3 * _unit)) || Clear(midpoint - normal * (3 * _unit))) return 0;
        foreach (var endpoint in new[] { line.GetEndPoint(0) - tangent * (4 * _unit), line.GetEndPoint(1) + tangent * (4 * _unit) })
            if (Clear(endpoint + normal * (3 * _unit)) || Clear(endpoint - normal * (3 * _unit))) return 1;
        return 2;
    }

    public double ModelCrossingScore(Line line)
    {
        var a = line.GetEndPoint(0).ProjectToPlane(_plane);
        var b = line.GetEndPoint(1).ProjectToPlane(_plane);
        var delta = b - a;
        var length = delta.GetLength();
        if (length <= 2 * _unit) return 0;
        var trim = Math.Min(0.2, _unit / length);
        return LineBoxes(a + delta * trim, b - delta * trim).Count(box => _modelIndex.Intersects(box));
    }

    public bool Accepts(Line line)
    {
        foreach (var box in Boxes(line))
            if (!_crop.AcceptsAnnotation(box) || (_annotationIndex.Intersects(box) || ReservedPrimaryIndex.Intersects(box))) return false;
        return true;
    }

    private IEnumerable<OutlineUV> Boxes(Line line)
    {
        var a = line.GetEndPoint(0).ProjectToPlane(_plane);
        var b = line.GetEndPoint(1).ProjectToPlane(_plane);
        yield return TickBox(a);
        yield return TickBox(b);
        foreach (var box in LineBoxes(a, b)) yield return box;
    }

    private OutlineUV TickBox(UV point) => new OutlineUV(point - new UV(1.5 * _unit, 1.5 * _unit), point + new UV(1.5 * _unit, 1.5 * _unit));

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
