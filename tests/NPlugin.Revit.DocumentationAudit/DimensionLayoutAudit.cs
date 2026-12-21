using Autodesk.Revit.DB;
using NPlugin.Services;

namespace NPlugin.Revit.DocumentationAudit;

/// <summary>Measures projected native annotation geometry identically for both comparison builds.</summary>
internal static class DimensionLayoutAudit
{
    private sealed record Label(ElementId Owner, OutlineUV Box);
    private sealed record Stroke(ElementId Owner, OutlineUV Box);

    public static string Measure(ViewPlan view, string name)
    {
        var doc = view.Document;
        var plane = view.GetAnnotationPlane();
        var unit = view.Scale / 304.8;
        var labels = new List<Label>();
        var strokes = new List<Stroke>();
        var nativeGeometry = 0;
        var leaderLengths = new List<double>();
        var dimensions = new FilteredElementCollector(doc, view.Id).OfClass(typeof(Dimension)).Cast<Dimension>().Where(dimension => dimension is not SpotDimension).ToList();
        foreach (var dimension in dimensions)
        {
            if (dimension.Curve is not Line line) continue;
            var direction = line.Direction;
            var normal = XYZ.BasisZ.CrossProduct(direction);
            var height = doc.GetElement(dimension.GetTypeId())?.get_Parameter(BuiltInParameter.TEXT_SIZE)?.AsDouble() * view.Scale ?? 2.5 * unit;
            if (height <= 0) height = 2.5 * unit;
            var ticks = new List<XYZ>();
            var segments = dimension.Segments.Cast<DimensionSegment>().ToList();
            if (segments.Count > 0)
                foreach (var segment in segments) Add(segment.Origin, segment.Value ?? 0, segment.TextPosition, segment.ValueString, () => segment.LeaderEndPosition);
            else Add(dimension.Origin, dimension.Value ?? 0, dimension.TextPosition, dimension.ValueString, () => dimension.LeaderEndPosition);

            var uniqueTicks = ticks.OrderBy(point => point.DotProduct(direction)).GroupBy(point => Math.Round(point.DotProduct(direction) * 3048)).Select(group => group.First()).ToList();
            var anchors = new List<(double Position, double Min, double Max)>();
            foreach (Reference reference in dimension.References)
            {
                var element = doc.GetElement(reference.ElementId);
                var transform = Transform.Identity;
                if (element is RevitLinkInstance link && reference.LinkedElementId != ElementId.InvalidElementId)
                {
                    element = link.GetLinkDocument()?.GetElement(reference.LinkedElementId);
                    transform = link.GetTotalTransform();
                }
                if (element == null) continue;
                var axis = (element as Grid)?.Curve ?? (element.Location as LocationCurve)?.Curve;
                var points = axis is Line straight ? new[] { straight.GetEndPoint(0), straight.GetEndPoint(1) } : element.Location is LocationPoint point ? new[] { point.Point } : Array.Empty<XYZ>();
                if (points.Length == 0) continue;
                var world = points.Select(point => transform.OfPoint(point)).ToList();
                anchors.Add((world.Average(point => point.DotProduct(direction)), world.Min(point => point.DotProduct(normal)), world.Max(point => point.DotProduct(normal))));
            }
            if (uniqueTicks.Count == anchors.Count)
            {
                var sorted = anchors.OrderBy(anchor => anchor.Position).ToList();
                for (var index = 0; index < sorted.Count; index++)
                {
                    var tick = uniqueTicks[index];
                    var coordinate = tick.DotProduct(normal);
                    var anchor = sorted[index];
                    var nearest = Math.Clamp(coordinate, anchor.Min, anchor.Max);
                    if (Math.Abs(nearest - coordinate) > 0.5 * unit) AddStroke(dimension.Id, tick, tick + normal * (nearest - coordinate));
                }
            }
            try
            {
                var geometry = dimension.get_Geometry(new Options { View = view });
                if (geometry != null && geometry.OfType<Curve>().Any()) nativeGeometry++;
            }
            catch { }

            void Add(XYZ origin, double distance, XYZ text, string value, Func<XYZ> leaderEnd)
            {
                var start = origin - direction * (distance / 2);
                var end = origin + direction * (distance / 2);
                ticks.Add(start); ticks.Add(end);
                AddStroke(dimension.Id, start, end);
                if (text == null) return;
                var width = Math.Max(4 * unit, (value?.Length ?? 4) * height * 0.65) / 2 + unit;
                var halfHeight = height / 2 + unit;
                var corners = new[] { text + direction * width + normal * halfHeight, text + direction * width - normal * halfHeight, text - direction * width + normal * halfHeight, text - direction * width - normal * halfHeight }.Select(p => p.ProjectToPlane(plane)).ToList();
                labels.Add(new Label(dimension.Id, new OutlineUV(new UV(corners.Min(p => p.U), corners.Min(p => p.V)), new UV(corners.Max(p => p.U), corners.Max(p => p.V)))));
                if (!dimension.HasLeader) return;
                try
                {
                    var endpoint = leaderEnd();
                    if (endpoint == null || endpoint.DistanceTo(text) <= unit) return;
                    var projected = origin + direction * (endpoint - origin).DotProduct(direction);
                    leaderLengths.Add((endpoint.DistanceTo(text) + endpoint.DistanceTo(projected)) / unit);
                    AddStroke(dimension.Id, text, endpoint);
                    if (projected.DistanceTo(endpoint) > unit) AddStroke(dimension.Id, endpoint, projected);
                }
                catch { }
            }
        }
        var textPairs = labels.SelectMany((label, index) => labels.Skip(index + 1).Where(other => label.Box.Intersects(other.Box))).Count();
        var crossedLabels = labels.Count(label => strokes.Any(stroke => stroke.Owner != label.Owner && stroke.Box.Intersects(label.Box)));
        return $"DENSE TEXT {name} labels={labels.Count} textPairs={textPairs} crossedByOtherDimension={crossedLabels} nativeCurveGeometry={nativeGeometry}/{dimensions.Count} leaders={leaderLengths.Count} leaderMeanPaperMm={(leaderLengths.Count == 0 ? 0 : leaderLengths.Average()):F2} leaderMaxPaperMm={(leaderLengths.Count == 0 ? 0 : leaderLengths.Max()):F2}";

        void AddStroke(ElementId owner, XYZ first, XYZ last)
        {
            var a = first.ProjectToPlane(plane);
            var b = last.ProjectToPlane(plane);
            var count = Math.Max(1, Math.Min(100, (int)Math.Ceiling(a.DistanceTo(b) / (6 * unit))));
            var gap = 0.5 * unit;
            for (var i = 0; i < count; i++)
            {
                var p = a + (b - a) * ((double)i / count);
                var q = a + (b - a) * ((double)(i + 1) / count);
                strokes.Add(new Stroke(owner, new OutlineUV(new UV(Math.Min(p.U, q.U) - gap, Math.Min(p.V, q.V) - gap), new UV(Math.Max(p.U, q.U) + gap, Math.Max(p.V, q.V) + gap))));
            }
        }
    }
}
