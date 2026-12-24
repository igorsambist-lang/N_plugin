using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Analysis;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Rules;

namespace NPlugin.Services;

internal sealed class BoundarySurfaceFrame
{
    public XYZ Origin;
    public XYZ XAxis;
    public XYZ YAxis;
    public XYZ Normal;

    public static BoundarySurfaceFrame From(PlanarFace face, XYZ outward)
    {
        var x = face.XVector.Normalize();
        var y = face.YVector.Normalize();
        return new BoundarySurfaceFrame { Origin = face.Origin, XAxis = x, YAxis = y, Normal = outward.Normalize() };
    }

    public PlanarPoint Project(XYZ point)
    {
        var offset = point - Origin;
        return new PlanarPoint(ToMeters(offset.DotProduct(XAxis)), ToMeters(offset.DotProduct(YAxis)));
    }

    public XYZ Restore(PlanarPoint point)
    {
        return Origin + XAxis * ToFeet(point.X) + YAxis * ToFeet(point.Y);
    }

    internal static double ToMeters(double feet) => UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Meters);
    internal static double ToFeet(double meters) => UnitUtils.ConvertToInternalUnits(meters, UnitTypeId.Meters);
}

internal sealed class BoundarySourceGeometry
{
    public Element Element;
    public Document Document;
    public RevitLinkInstance Link;
    public Transform ToHost;
    public string SourceKey;
    public string TransformRevision;
    public List<Solid> Solids = new List<Solid>();
    public List<List<XYZ>> Triangles = new List<List<XYZ>>();
    public List<Face> Faces = new List<Face>();
    public BoundingBoxXYZ Box;
    private readonly Dictionary<(double X, double Y, double Z), double> _depthProjections = new Dictionary<(double, double, double), double>();

    public double DepthFrom(BoundarySurfaceFrame frame)
    {
        var direction = (frame.Normal.X, frame.Normal.Y, frame.Normal.Z);
        if (!_depthProjections.TryGetValue(direction, out var projection))
        {
            projection = double.NegativeInfinity;
            foreach (var solid in Solids)
            {
                foreach (Face face in solid.Faces)
                {
                    var mesh = face.Triangulate(0.2);
                    if (mesh == null) continue;
                    foreach (var vertex in mesh.Vertices)
                        projection = Math.Max(projection, vertex.DotProduct(frame.Normal));
                }
            }
            if (double.IsNegativeInfinity(projection) && Box != null)
                foreach (var corner in Corners(Box)) projection = Math.Max(projection, corner.DotProduct(frame.Normal));
            _depthProjections[direction] = projection;
        }
        var maximum = double.IsNegativeInfinity(projection) ? 0.0 : Math.Max(0.0, projection - frame.Origin.DotProduct(frame.Normal));
        return Math.Max(BoundarySurfaceFrame.ToFeet(0.15), maximum + BoundarySurfaceFrame.ToFeet(0.15));
    }

    public static BoundingBoxXYZ WorldBounds(BoundingBoxXYZ box)
    {
        if (box == null) return null;
        var points = Corners(box).Select(box.Transform.OfPoint).ToList();
        return new BoundingBoxXYZ
        {
            Min = new XYZ(points.Min(point => point.X), points.Min(point => point.Y), points.Min(point => point.Z)),
            Max = new XYZ(points.Max(point => point.X), points.Max(point => point.Y), points.Max(point => point.Z)),
        };
    }

    public static BoundingBoxXYZ Union(BoundingBoxXYZ first, BoundingBoxXYZ second)
    {
        if (first == null)
            return second;
        if (second == null)
            return first;
        return new BoundingBoxXYZ
        {
            Min = new XYZ(Math.Min(first.Min.X, second.Min.X), Math.Min(first.Min.Y, second.Min.Y), Math.Min(first.Min.Z, second.Min.Z)),
            Max = new XYZ(Math.Max(first.Max.X, second.Max.X), Math.Max(first.Max.Y, second.Max.Y), Math.Max(first.Max.Z, second.Max.Z)),
        };
    }

    public static bool BoxesOverlap(BoundingBoxXYZ first, BoundingBoxXYZ second, double tolerance = 0.02)
    {
        if (first == null || second == null)
            return false;
        return first.Max.X >= second.Min.X - tolerance && second.Max.X >= first.Min.X - tolerance
               && first.Max.Y >= second.Min.Y - tolerance && second.Max.Y >= first.Min.Y - tolerance
               && first.Max.Z >= second.Min.Z - tolerance && second.Max.Z >= first.Min.Z - tolerance;
    }

    private static IEnumerable<XYZ> Corners(BoundingBoxXYZ box)
    {
        yield return new XYZ(box.Min.X, box.Min.Y, box.Min.Z);
        yield return new XYZ(box.Min.X, box.Min.Y, box.Max.Z);
        yield return new XYZ(box.Min.X, box.Max.Y, box.Min.Z);
        yield return new XYZ(box.Min.X, box.Max.Y, box.Max.Z);
        yield return new XYZ(box.Max.X, box.Min.Y, box.Min.Z);
        yield return new XYZ(box.Max.X, box.Min.Y, box.Max.Z);
        yield return new XYZ(box.Max.X, box.Max.Y, box.Min.Z);
        yield return new XYZ(box.Max.X, box.Max.Y, box.Max.Z);
    }
}

internal sealed class BoundarySourceIndex
{
    private static readonly HashSet<int> Categories = new HashSet<int>
    {
        (int)BuiltInCategory.OST_Walls,
        (int)BuiltInCategory.OST_Floors,
        (int)BuiltInCategory.OST_Roofs,
        (int)BuiltInCategory.OST_Ceilings,
        (int)BuiltInCategory.OST_CurtainWallPanels,
        (int)BuiltInCategory.OST_Windows,
        (int)BuiltInCategory.OST_Doors,
        (int)BuiltInCategory.OST_GenericModel,
        (int)BuiltInCategory.OST_StructuralFraming,
        (int)BuiltInCategory.OST_StructuralColumns,
        (int)BuiltInCategory.OST_Columns,
        (int)BuiltInCategory.OST_Railings,
    };

    private readonly Document _hostDoc;
    private readonly HashSet<string> _envelope = new HashSet<string>(StringComparer.Ordinal);
    private readonly Dictionary<(ElementId Link, ElementId Element), BoundarySourceGeometry> _byId = new Dictionary<(ElementId, ElementId), BoundarySourceGeometry>();

    public BoundarySourceIndex(Document hostDoc, Document architecture, SessionLog log)
    {
        _hostDoc = hostDoc;
        AddDocument(hostDoc, null, Transform.Identity);
        foreach (var link in Infrastructure.ArSource.LinksOf(hostDoc))
        {
            try
            {
                var document = link.GetLinkDocument();
                if (document != null)
                    AddDocument(document, link, link.GetTotalTransform());
            }
            catch (Exception ex)
            {
                log.Warn("HeatLoss 3D: связь не загружена: " + ex.Message);
            }
        }
        ReadEnvelope(_hostDoc, log);
        if (architecture != null && architecture != hostDoc)
            ReadEnvelope(architecture, log);
    }

    public List<BoundarySourceGeometry> Sources { get; } = new List<BoundarySourceGeometry>();
    public List<BoundarySourceGeometry> Topography { get; } = new List<BoundarySourceGeometry>();

    public bool IsEnvelope(BoundarySourceGeometry source)
    {
        return source != null && _envelope.Contains(source.SourceKey);
    }

    public BoundarySourceGeometry Resolve(LinkElementId elementId, Face boundingFace)
    {
        if (elementId == null)
            return null;
        var hostElementId = elementId.LinkInstanceId != null && elementId.LinkInstanceId != ElementId.InvalidElementId
            ? elementId.LinkInstanceId : elementId.HostElementId;
        var link = _hostDoc.GetElement(hostElementId) as RevitLinkInstance;
        if (link != null && elementId.LinkedElementId != null && elementId.LinkedElementId != ElementId.InvalidElementId)
        {
            _byId.TryGetValue((link.Id, elementId.LinkedElementId), out var exact);
            if (exact != null)
                return exact;
        }
        return Resolve(hostElementId, boundingFace);
    }

    public BoundarySourceGeometry Resolve(ElementId elementId, Face boundingFace)
    {
        if (elementId == null || elementId == ElementId.InvalidElementId)
            return null;
        var direct = _hostDoc.GetElement(elementId);
        if (direct != null && !(direct is RevitLinkInstance))
        {
            _byId.TryGetValue((ElementId.InvalidElementId, elementId), out var match);
            if (match != null)
                return match;
        }

        IEnumerable<BoundarySourceGeometry> candidates;
        if (direct is RevitLinkInstance link)
            candidates = Sources.Where(item => item.Link?.Id == link.Id);
        else
            candidates = Sources.Where(item => item.Element.Id == elementId);
        return NearestFace(candidates, boundingFace);
    }

    public BoundarySourceGeometry FindByElement(Document document, RevitLinkInstance link, ElementId elementId)
    {
        return _byId.TryGetValue((link?.Id ?? ElementId.InvalidElementId, elementId), out var source) && source.Document == document ? source : null;
    }

    public BoundarySourceGeometry FindByIntersection(Face face, BoundarySurfaceFrame frame, out bool ambiguous)
    {
        ambiguous = false;
        var probe = BoundaryGeometrySolids.Probe(face, frame, BoundarySurfaceFrame.ToFeet(1.0));
        if (probe == null)
            return null;
        var scores = new List<KeyValuePair<BoundarySourceGeometry, double>>();
        var probeBox = BoundarySourceGeometry.WorldBounds(probe.GetBoundingBox());
        foreach (var source in Sources)
        {
            if (!BoundarySourceGeometry.BoxesOverlap(probeBox, source.Box))
                continue;
            var score = 0.0;
            foreach (var solid in source.Solids)
            {
                var intersection = BoundaryGeometrySolids.Boolean(probe, solid, BooleanOperationsType.Intersect);
                if (intersection != null)
                    score += Math.Abs(intersection.Volume);
            }
            if (score > 1e-8)
                scores.Add(new KeyValuePair<BoundarySourceGeometry, double>(source, score));
        }
        if (scores.Count == 0)
            return null;
        var ordered = scores.OrderByDescending(item => item.Value).ToList();
        ambiguous = ordered.Count > 1 && Math.Abs(ordered[0].Value - ordered[1].Value) <= ordered[0].Value * 0.02;
        return ordered[0].Key;
    }

    private void AddDocument(Document document, RevitLinkInstance link, Transform toHost)
    {
        var documentKey = DocumentKey(document);
        var transformRevision = TransformRevision(toHost);
        foreach (var element in new FilteredElementCollector(document).WhereElementIsNotElementType())
        {
            var category = CategoryInt(element.Category);
            if (!category.HasValue)
                continue;
            var isTopography = category.Value == (int)BuiltInCategory.OST_Topography
                || Enum.TryParse<BuiltInCategory>("OST_Toposolid", out var toposolid) && category.Value == (int)toposolid;
            if (!isTopography && !Categories.Contains(category.Value))
                continue;
            var source = new BoundarySourceGeometry
            {
                Element = element,
                Document = document,
                Link = link,
                ToHost = toHost,
                SourceKey = documentKey + "|" + (link?.UniqueId ?? "") + "|" + element.UniqueId,
                TransformRevision = transformRevision,
            };
            try
            {
                var options = new Options { DetailLevel = ViewDetailLevel.Fine, IncludeNonVisibleObjects = true };
                AddGeometry(element.get_Geometry(options), toHost, source.Solids, source.Triangles);
                foreach (var solid in source.Solids)
                {
                    source.Box = BoundarySourceGeometry.Union(source.Box, BoundarySourceGeometry.WorldBounds(solid.GetBoundingBox()));
                    foreach (Face face in solid.Faces)
                        source.Faces.Add(face);
                }
            }
            catch
            {
                continue;
            }
            if (source.Solids.Count == 0 && source.Triangles.Count == 0)
                continue;
            if (isTopography)
                Topography.Add(source);
            else
            {
                Sources.Add(source);
                _byId[(link?.Id ?? ElementId.InvalidElementId, element.Id)] = source;
            }
        }
    }

    private void ReadEnvelope(Document document, SessionLog log)
    {
        try
        {
            var options = new BuildingEnvelopeAnalyzerOptions { AnalyzeEnclosedSpaceVolumes = true, OptimizeGridCellSize = true };
            using (var analyzer = BuildingEnvelopeAnalyzer.Create(document, options))
            {
                foreach (var item in (IEnumerable)analyzer.GetBoundingElements())
                    AddEnvelopeId(document, item);
            }
        }
        catch (Exception ex)
        {
            log.Warn("HeatLoss 3D: наружная оболочка не подтверждена для " + document.Title + ": " + ex.Message);
        }
    }

    private void AddEnvelopeId(Document document, object item)
    {
        if (item is ElementId directId)
        {
            foreach (var source in Sources.Where(candidate => candidate.Document == document && candidate.Element.Id == directId))
                _envelope.Add(source.SourceKey);
            return;
        }
        if (item == null)
            return;
        var type = item.GetType();
        var linkId = type.GetProperty("LinkInstanceId")?.GetValue(item, null) as ElementId;
        var hostId = type.GetProperty("HostElementId")?.GetValue(item, null) as ElementId;
        var linkedId = type.GetProperty("LinkedElementId")?.GetValue(item, null) as ElementId;
        if (linkId == null || linkId == ElementId.InvalidElementId)
        {
            if (hostId != null)
                AddEnvelopeId(document, hostId);
            return;
        }
        if (document != _hostDoc || linkedId == null)
            return; // вложенные экземпляры не входят в индекс источников первого уровня
        foreach (var source in Sources.Where(candidate => candidate.Link?.Id == linkId && candidate.Element.Id == linkedId))
            _envelope.Add(source.SourceKey);
    }

    private static BoundarySourceGeometry NearestFace(IEnumerable<BoundarySourceGeometry> candidates, Face boundingFace)
    {
        if (boundingFace == null)
            return candidates.FirstOrDefault();
        var centroid = FaceCentroid(boundingFace);
        var area = boundingFace.Area;
        return candidates
            .SelectMany(source => source.Faces.Select(face => new { source, face }))
            .Select(item => new
            {
                item.source,
                Score = Math.Abs(item.face.Area - area) * 10.0 + (FaceCentroid(item.face) - centroid).GetLength(),
            })
            .OrderBy(item => item.Score)
            .Select(item => item.source)
            .FirstOrDefault() ?? candidates.FirstOrDefault();
    }

    internal static XYZ FaceCentroid(Face face)
    {
        var mesh = face.Triangulate();
        if (mesh == null || mesh.Vertices.Count == 0)
            return XYZ.Zero;
        var result = new XYZ(0, 0, 0);
        foreach (var vertex in mesh.Vertices)
            result += vertex;
        return result / mesh.Vertices.Count;
    }

    private static void AddGeometry(GeometryElement geometry, Transform transform, List<Solid> solids, List<List<XYZ>> triangles)
    {
        if (geometry == null)
            return;
        foreach (var item in geometry)
        {
            if (item is Solid solid && solid.Volume > 1e-9)
            {
                solids.Add(transform.IsIdentity ? solid : SolidUtils.CreateTransformed(solid, transform));
            }
            else if (item is Mesh mesh)
            {
                for (var i = 0; i < mesh.NumTriangles; i++)
                {
                    var triangle = mesh.get_Triangle(i);
                    triangles.Add(new List<XYZ>
                    {
                        transform.OfPoint(triangle.get_Vertex(0)),
                        transform.OfPoint(triangle.get_Vertex(1)),
                        transform.OfPoint(triangle.get_Vertex(2)),
                    });
                }
            }
            else if (item is GeometryInstance instance)
            {
                AddGeometry(instance.GetSymbolGeometry(), transform * instance.Transform, solids, triangles);
            }
        }
    }

    internal static string DocumentKey(Document document) => string.IsNullOrEmpty(document.PathName) ? document.Title : document.PathName;

    internal static string TransformRevision(Transform transform)
    {
        var values = new[]
        {
            transform.BasisX.X, transform.BasisX.Y, transform.BasisX.Z,
            transform.BasisY.X, transform.BasisY.Y, transform.BasisY.Z,
            transform.BasisZ.X, transform.BasisZ.Y, transform.BasisZ.Z,
            transform.Origin.X, transform.Origin.Y, transform.Origin.Z,
            transform.Scale,
        };
        return PhysicalBoundaryIdentity.CreateTransformRevision(new TransformSnapshot { Values = values.ToList() });
    }

    internal static int? CategoryInt(Category category)
    {
        if (category == null)
            return null;
#if REVIT2024_OR_GREATER
        return (int)category.Id.Value;
#else
        return category.Id.IntegerValue;
#endif
    }
}

internal static class BoundaryGeometrySolids
{
    public static Solid Probe(Face face, BoundarySurfaceFrame frame, double depth)
    {
        if (!(face is PlanarFace))
            return null;
        try
        {
            var loops = face.GetEdgesAsCurveLoops();
            var solid = GeometryCreationUtilities.CreateExtrusionGeometry(loops, frame.Normal, depth);
            return solid != null && Math.Abs(solid.Volume) > 1e-9 ? solid : null;
        }
        catch
        {
            return null;
        }
    }

    public static PlanarFace FragmentFace(PlanarPolygon polygon, BoundarySurfaceFrame frame, double minimumCurveLength)
    {
        try
        {
            var loops = new List<CurveLoop>();
            foreach (var loop in polygon.Loops)
            {
                var points = new List<XYZ>();
                foreach (var point in loop.Points.Select(frame.Restore))
                    if (points.Count == 0 || points[points.Count - 1].DistanceTo(point) > minimumCurveLength) points.Add(point);
                if (points.Count > 1 && points[0].DistanceTo(points[points.Count - 1]) <= minimumCurveLength) points.RemoveAt(points.Count - 1);
                if (points.Count < 3) return null;
                var curves = new CurveLoop();
                for (var i = 0; i < points.Count; i++) curves.Append(Line.CreateBound(points[i], points[(i + 1) % points.Count]));
                loops.Add(curves);
            }
            var extrusion = GeometryCreationUtilities.CreateExtrusionGeometry(loops, -frame.Normal, ToProbeDepth());
            return extrusion.Faces.Cast<Face>().OfType<PlanarFace>()
                .FirstOrDefault(candidate => candidate.FaceNormal.DotProduct(frame.Normal) > 0.999
                    && Math.Abs((candidate.Origin - frame.Origin).DotProduct(frame.Normal)) < 0.0001);
        }
        catch { return null; }
    }

    private static double ToProbeDepth() => BoundarySurfaceFrame.ToFeet(0.02);
    public static Solid Boolean(Solid first, Solid second, BooleanOperationsType operation)
    {
        if (first == null || second == null)
            return null;
        try
        {
            var result = BooleanOperationsUtils.ExecuteBooleanOperation(first, second, operation);
            return result != null && Math.Abs(result.Volume) > 1e-9 ? result : null;
        }
        catch
        {
            return null;
        }
    }

    public static List<PlanarPolygon> BasePolygons(Solid solid, BoundarySurfaceFrame frame)
    {
        var result = new List<PlanarPolygon>();
        if (solid == null)
            return result;
        foreach (var face in solid.Faces.Cast<Face>().OfType<PlanarFace>())
        {
            if (Math.Abs(face.FaceNormal.DotProduct(frame.Normal)) < 0.999)
                continue;
            if (Math.Abs((face.Origin - frame.Origin).DotProduct(frame.Normal)) > 0.0001)
                continue;
            var polygon = ToPolygon(face, frame);
            if (PlanarPolygonGeometry.Area(polygon) > 1e-8)
                result.Add(polygon);
        }
        return result;
    }

    public static List<PlanarPolygon> ContactPolygons(Solid intersection, BoundarySurfaceFrame frame)
    {
        var candidates = intersection.Faces.Cast<Face>().OfType<PlanarFace>()
            .Where(face => Math.Abs(face.FaceNormal.DotProduct(frame.Normal)) >= 0.999)
            .Select(face => new { Face = face, Depth = (face.Origin - frame.Origin).DotProduct(frame.Normal) })
            .Where(item => item.Depth >= -0.0001).ToList();
        if (candidates.Count == 0)
            return new List<PlanarPolygon>();
        var nearestDepth = candidates.Min(item => item.Depth);
        return candidates.Where(item => Math.Abs(item.Depth - nearestDepth) <= 0.0001)
            .Select(item => ToPolygon(item.Face, frame))
            .Where(polygon => PlanarPolygonGeometry.Area(polygon) > 1e-8).ToList();
    }

    public static PlanarPolygon ToPolygon(Face face, BoundarySurfaceFrame frame)
    {
        var polygon = new PlanarPolygon();
        foreach (var loop in face.GetEdgesAsCurveLoops())
        {
            var points = new List<PlanarPoint>();
            foreach (var curve in loop)
            {
                foreach (var point in curve.Tessellate())
                {
                    var projected = frame.Project(point);
                    if (points.Count == 0 || Math.Abs(points[points.Count - 1].X - projected.X) > 1e-8
                        || Math.Abs(points[points.Count - 1].Y - projected.Y) > 1e-8)
                        points.Add(projected);
                }
            }
            if (points.Count >= 3)
                polygon.Loops.Add(new PlanarLoop { Points = points });
        }
        if (polygon.Loops.Count <= 1)
            return polygon;
        var areas = polygon.Loops.Select(loop => PolygonArea.Shoelace(loop.Points.Select(point => (point.X, point.Y)).ToList())).ToList();
        var outer = areas.Select((area, index) => new { area, index }).OrderByDescending(item => item.area).First().index;
        for (var i = 0; i < polygon.Loops.Count; i++)
            polygon.Loops[i].IsHole = i != outer;
        return polygon;
    }

    public static PlanarPolygon ProjectOpening(Opening opening, Transform transform, BoundarySurfaceFrame frame)
    {
        try
        {
            if (opening.IsRectBoundary)
            {
                var points = opening.BoundaryRect.Select(point => frame.Project(transform.OfPoint(point))).ToList();
                if (points.Count != 2) return new PlanarPolygon();
                var minX = points.Min(point => point.X); var maxX = points.Max(point => point.X);
                var minY = points.Min(point => point.Y); var maxY = points.Max(point => point.Y);
                return new PlanarPolygon { Loops = new List<PlanarLoop> { new PlanarLoop { Points = new List<PlanarPoint>
                    { new PlanarPoint(minX,minY), new PlanarPoint(maxX,minY), new PlanarPoint(maxX,maxY), new PlanarPoint(minX,maxY) } } } };
            }
            var projected = new List<PlanarPoint>();
            foreach (Curve curve in opening.BoundaryCurves)
                foreach (var point in curve.Tessellate()) projected.Add(frame.Project(transform.OfPoint(point)));
            return new PlanarPolygon { Loops = new List<PlanarLoop> { new PlanarLoop { Points = projected } } };
        }
        catch { return new PlanarPolygon(); }
    }
    public static PlanarPolygon ProjectSolid(BoundarySourceGeometry source, BoundarySurfaceFrame frame)
    {
        var points = new List<PlanarPoint>();
        foreach (var solid in source.Solids)
        {
            foreach (Face face in solid.Faces)
            {
                var mesh = face.Triangulate(0.5);
                if (mesh == null)
                    continue;
                for (var i = 0; i < mesh.NumTriangles; i++)
                {
                    var triangle = mesh.get_Triangle(i);
                    points.Add(frame.Project(triangle.get_Vertex(0)));
                    points.Add(frame.Project(triangle.get_Vertex(1)));
                    points.Add(frame.Project(triangle.get_Vertex(2)));
                }
            }
        }
        var result = new PlanarPolygon();
        if (points.Count == 0)
            return result;
        var minX = points.Min(point => point.X);
        var maxX = points.Max(point => point.X);
        var minY = points.Min(point => point.Y);
        var maxY = points.Max(point => point.Y);
        if (maxX - minX <= 1e-8 || maxY - minY <= 1e-8)
            return result;
        result.Loops.Add(new PlanarLoop
        {
            Points = new List<PlanarPoint>
            {
                new PlanarPoint(minX, minY), new PlanarPoint(maxX, minY),
                new PlanarPoint(maxX, maxY), new PlanarPoint(minX, maxY),
            },
        });
        return result;
    }
}
