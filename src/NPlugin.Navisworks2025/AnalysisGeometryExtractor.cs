using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.ComApi;
using Autodesk.Navisworks.Api.Interop.ComApi;
using NPlugin.Core;
using NPlugin.Core.ClashAnalysis;
using NPlugin.Core.Coordination;

namespace NPlugin.Navisworks2025;

public sealed partial class ClashAutomationAddIn
{
    private static int ExecuteExtractAnalysisGeometry(NavisworksAdapterRequest request, NavisworksAdapterResponse response)
    {
        VerifyExpectedNwfHash(request);
        var document = Application.ActiveDocument;
        document.Clear();
        if (!TryOpenWorkingNwf(document, request, request.WorkingNwfPath))
            throw new IOException("Архивный NWF не открывается для read-only извлечения геометрии.");
        VerifyModelFiles(document, request);
        var factorMillimeters = UnitConversion.ScaleFactor(document.Units, Units.Meters) * 1000;
        var snapshot = new AnalysisGeometrySnapshot
        {
            SourceNwfSha256 = ClashAnalysisHash.File(request.WorkingNwfPath),
            TriangleLimitPerElement = request.GeometryTriangleLimitPerElement,
            TriangleLimitTotal = request.GeometryTriangleLimitTotal,
            CoverageComplete = false,
        };
        var models = document.Models.Cast<Model>().ToList();
        var triangleBudget = new TriangleBudget(request.GeometryTriangleLimitTotal);
        for (var modelIndex = 0; modelIndex < models.Count; modelIndex++)
        {
            CheckCancellation(request);
            var modelId = modelIndex < request.ModelIds.Count ? request.ModelIds[modelIndex] : "";
            var section = modelIndex < request.ModelSections.Count ? request.ModelSections[modelIndex] : "";
            var coverage = new GeometryModelCoverage
            {
                ModelId = modelId,
                NwcSha256 = File.Exists(models[modelIndex].FileName) ? HashFile(models[modelIndex].FileName) : "",
            };
            var logical = LogicalItems(document, models[modelIndex], request);
            for (var index = 0; index < logical.Count; index++)
            {
                CheckCancellation(request);
                var element = ExtractElement(document, logical[index], modelIndex, modelId, section, factorMillimeters,
                    request.GeometryTriangleLimitPerElement, triangleBudget, snapshot.Warnings);
                snapshot.Elements.Add(element);
                if (element.Mesh.IsValid() && element.GeometryQuality == "SolidMesh") coverage.MeshElementCount++;
                coverage.ElementCount++;
                if (index % 100 == 0) ReportAnalysisProgress(request, 95 * (modelIndex + 1) / Math.Max(1, models.Count),
                    $"Геометрия: {modelId} · {index + 1}/{logical.Count}");
            }
            coverage.ScanCompleted = true;
            snapshot.Models.Add(coverage);
        }
        snapshot.CoverageComplete = snapshot.Models.Count == models.Count && snapshot.Models.All(model => model.ScanCompleted);
        snapshot.SnapshotId = GeometrySnapshotStore.CreateSnapshotId(snapshot.SourceNwfSha256, snapshot.ExtractorVersion,
            snapshot.TriangleLimitPerElement, snapshot.TriangleLimitTotal);
        using (var stream = new FileStream(request.AnalysisJsonPath, FileMode.Create, FileAccess.Write, FileShare.None))
            System.Text.Json.JsonSerializer.Serialize(stream, snapshot, new System.Text.Json.JsonSerializerOptions { WriteIndented = false });
        response.AnalysisJsonPath = request.AnalysisJsonPath;
        response.GeometrySnapshotId = snapshot.SnapshotId;
        response.WorkingNwfPath = request.WorkingNwfPath;
        response.Succeeded = true;
        response.Warnings.Add("Read-only snapshot: NWF не сохранялся; RVT/NWC не изменялись.");
        response.Warnings.AddRange(snapshot.Warnings.Take(100));
        SaveResponse(request, response);
        return 0;
    }

    private static List<ModelItem> LogicalItems(Document document, Model model, NavisworksAdapterRequest request)
    {
        var result = new List<ModelItem>();
        var paths = new HashSet<string>(StringComparer.Ordinal);
        var visited = 0;
        foreach (var item in model.RootItem.DescendantsAndSelf.Cast<ModelItem>())
        {
            if (visited++ % 50 == 0) CheckCancellation(request);
            if (!IsLeafObject(item)) continue;
            if (paths.Add(string.Join(".", document.Models.CreateIndexPath(item)))) result.Add(item);
        }
        return result;
    }

    private static AnalysisGeometryElement ExtractElement(Document document, ModelItem owner, int modelIndex, string modelId,
        string section, double factorMillimeters, int triangleLimit, TriangleBudget triangleBudget, List<string> warnings)
    {
        var path = document.Models.CreateIndexPath(owner);
        var linkPath = LogicalLinkPath(owner);
        var logical = LogicalItem(owner);
        var identity = new ClashElementIdentity
        {
            ModelId = modelId,
            UniqueId = LogicalPropertyValue(owner, "Unique ID", "UniqueId", "Уникальный идентификатор"),
            LinkInstanceId = linkPath.LastOrDefault() ?? "",
            LinkInstancePath = linkPath,
            StableItemGuid = logical.InstanceGuid.ToString(),
            InstancePath = string.Join(".", path),
            DisplayName = owner.DisplayName ?? "",
        };
        var stableKey = new ClashElementAnalysis { Identity = identity, LinkInstancePath = linkPath }.StableKey();
        var bounds = owner.BoundingBox();
        var element = new AnalysisGeometryElement
        {
            StableKey = stableKey,
            Identity = identity,
            LinkInstancePath = linkPath,
            Category = FindPropertyValue(owner, "Category", "Категория"),
            System = FindPropertyValue(owner, "System", "Система", "System Name", "Имя системы"),
            Level = FindPropertyValue(owner, "Level", "Уровень"),
            Zone = FindPropertyValue(owner, "Zone", "Зона"),
            Section = section,
            Bounds = Bounds(bounds, factorMillimeters),
            IsStraightSegment = BoolProperty(owner, "NPlugin Straight Segment", "Straight Segment", "Прямой сегмент") == true,
            EndpointsAllowTranslation = BoolProperty(owner, "NPlugin Endpoints Allow Translation", "Endpoints Allow Translation"),
            ConnectorTopologyVerified = BoolProperty(owner, "NPlugin Connector Topology Verified", "Connector Topology Verified"),
        };
        element.SourceQuality["identity"] = !string.IsNullOrWhiteSpace(identity.UniqueId) && !string.IsNullOrWhiteSpace(modelId) ? "RevitUniqueId" :
            !string.IsNullOrWhiteSpace(identity.StableItemGuid) && identity.StableItemGuid != Guid.Empty.ToString() && !string.IsNullOrWhiteSpace(modelId) ? "NativeInstanceGuid" :
            !string.IsNullOrWhiteSpace(identity.InstancePath) && !string.IsNullOrWhiteSpace(modelId) ? "NativePathOnly" : "Incomplete";
        element.SourceQuality["bounds"] = element.Bounds?.IsValid() == true ? "NavisworksBoundingBox" : "Missing";
        element.SourceQuality["straightness"] = element.IsStraightSegment ? "ExplicitProperty" : "Unknown";

        var callback = new MeshCallback(factorMillimeters, Math.Max(1, triangleLimit), triangleBudget);
        var leaves = owner.DescendantsAndSelf.Cast<ModelItem>().Where(IsLeafObject).ToList();
        foreach (var leaf in leaves)
        {
            if (leaf.Geometry != null)
            {
                element.IsSolid |= leaf.Geometry.IsSolid;
                element.PrimitiveCount += leaf.Geometry.PrimitiveCount;
            }
            try
            {
                var fragments = ComApiBridge.ToInwOaPath(leaf).Fragments();
                foreach (var item in fragments)
                {
                    if (item is InwOaFragment3 fragment)
                    {
                        callback.SetTransform(fragment.GetLocalToWorldMatrix());
                        fragment.GenerateSimplePrimitives(nwEVertexProperty.eNONE, callback);
                    }
                    else callback.UnsupportedFragments++;
                }
            }
            catch (Exception ex)
            {
                callback.Errors.Add(ex.Message);
            }
        }
        element.Mesh = callback.Mesh;
        if (callback.Errors.Count > 0 || callback.UnsupportedFragments > 0)
            warnings.Add(stableKey + ": mesh извлечён частично; ошибок " + callback.Errors.Count + ", неподдержанных фрагментов " + callback.UnsupportedFragments + ".");
        if (callback.Truncated) warnings.Add(stableKey + ": превышен лимит треугольников; mesh не используется для подтверждения свободного маршрута.");
        if (callback.Errors.Count > 0 || callback.UnsupportedFragments > 0) element.GeometryQuality = "MeshIncomplete";
        else if (callback.Truncated) element.GeometryQuality = "MeshTruncated";
        else if (element.Mesh.IsValid() && element.IsSolid) element.GeometryQuality = "SolidMesh";
        else if (element.Mesh.IsValid()) element.GeometryQuality = "Mesh";
        else element.GeometryQuality = "BoundingBoxOnly";

        var meshBounds = GeometryBoundingBox.FromPoints(element.Mesh.Vertices);
        if (element.Mesh.IsValid() && (meshBounds == null || !SameBounds(meshBounds, element.Bounds)))
        {
            element.GeometryQuality = "MeshBoundsMismatch";
            warnings.Add(stableKey + ": габарит mesh не совпал с ModelItem.BoundingBox; координаты/трансформации требуют проверки.");
        }
        if (element.IsStraightSegment) SetSegmentAxis(element);
        element.SourceQuality["mesh"] = element.GeometryQuality;
        return element;
    }

    private static void SetSegmentAxis(AnalysisGeometryElement element)
    {
        if (element.Bounds?.IsValid() != true) return;
        var min = element.Bounds.Min;
        var max = element.Bounds.Max;
        var center = element.Bounds.Center();
        var x = max.X - min.X;
        var y = max.Y - min.Y;
        var z = max.Z - min.Z;
        element.SegmentStart = new ClashPointMillimeters { X = center.X, Y = center.Y, Z = center.Z };
        element.SegmentEnd = new ClashPointMillimeters { X = center.X, Y = center.Y, Z = center.Z };
        if (x >= y && x >= z) { element.SegmentStart.X = min.X; element.SegmentEnd.X = max.X; }
        else if (y >= z) { element.SegmentStart.Y = min.Y; element.SegmentEnd.Y = max.Y; }
        else { element.SegmentStart.Z = min.Z; element.SegmentEnd.Z = max.Z; }
        element.AxisSource = "ExplicitStraightFlag+BoundingBoxLongestAxis";
    }

    private static bool SameBounds(GeometryBoundingBox mesh, GeometryBoundingBox item)
    {
        if (mesh == null || item?.IsValid() != true) return false;
        var scale = Math.Max(1, Math.Max(item.Max.X - item.Min.X, Math.Max(item.Max.Y - item.Min.Y, item.Max.Z - item.Min.Z)));
        var tolerance = Math.Max(1, scale * 0.01);
        return Math.Abs(mesh.Min.X - item.Min.X) <= tolerance && Math.Abs(mesh.Max.X - item.Max.X) <= tolerance &&
               Math.Abs(mesh.Min.Y - item.Min.Y) <= tolerance && Math.Abs(mesh.Max.Y - item.Max.Y) <= tolerance &&
               Math.Abs(mesh.Min.Z - item.Min.Z) <= tolerance && Math.Abs(mesh.Max.Z - item.Max.Z) <= tolerance;
    }

    private static GeometryBoundingBox Bounds(BoundingBox3D box, double factor)
    {
        if (box == null) return null;
        return new GeometryBoundingBox
        {
            Min = new ClashPointMillimeters { X = box.Min.X * factor, Y = box.Min.Y * factor, Z = box.Min.Z * factor },
            Max = new ClashPointMillimeters { X = box.Max.X * factor, Y = box.Max.Y * factor, Z = box.Max.Z * factor },
        };
    }

    private static bool? BoolProperty(ModelItem item, params string[] names)
    {
        var value = FindPropertyValue(item, names);
        if (bool.TryParse(value, out var parsed)) return parsed;
        if (value == "1" || value.Equals("yes", StringComparison.OrdinalIgnoreCase) || value.Equals("да", StringComparison.OrdinalIgnoreCase)) return true;
        if (value == "0" || value.Equals("no", StringComparison.OrdinalIgnoreCase) || value.Equals("нет", StringComparison.OrdinalIgnoreCase)) return false;
        return null;
    }

    private sealed class MeshCallback : InwSimplePrimitivesCB
    {
        private readonly double _factor;
        private readonly int _triangleLimit;
        private readonly TriangleBudget _budget;
        private readonly Dictionary<VertexKey, int> _vertexIndices = new Dictionary<VertexKey, int>();
        private double[] _transform = IdentityMatrix();
        public MeshCallback(double factor, int triangleLimit, TriangleBudget budget)
        {
            _factor = factor;
            _triangleLimit = triangleLimit;
            _budget = budget;
        }
        public GeometryMesh Mesh { get; } = new GeometryMesh();
        public bool Truncated { get; private set; }
        public int UnsupportedFragments { get; set; }
        public List<string> Errors { get; } = new List<string>();

        public void Triangle(InwSimpleVertex first, InwSimpleVertex second, InwSimpleVertex third)
        {
            if (Mesh.TriangleIndices.Count / 3 >= _triangleLimit || !_budget.TryConsume()) { Truncated = true; return; }
            Mesh.TriangleIndices.Add(VertexIndex(first));
            Mesh.TriangleIndices.Add(VertexIndex(second));
            Mesh.TriangleIndices.Add(VertexIndex(third));
        }

        public void SetTransform(InwLTransform3f transform)
        {
            var values = (transform?.Matrix as IEnumerable)?.Cast<object>().Select(Convert.ToDouble).ToArray();
            if (values == null || values.Length != 16 || values.Any(value => double.IsNaN(value) || double.IsInfinity(value)))
                throw new InvalidDataException("Fragment.GetLocalToWorldMatrix не вернул матрицу 4×4.");
            _transform = values;
        }

        private int VertexIndex(InwSimpleVertex vertex)
        {
            var point = ReadPoint(vertex);
            var key = new VertexKey(point);
            if (_vertexIndices.TryGetValue(key, out var index)) return index;
            index = Mesh.Vertices.Count;
            Mesh.Vertices.Add(point);
            _vertexIndices.Add(key, index);
            return index;
        }

        public void Line(InwSimpleVertex first, InwSimpleVertex second) { Mesh.LineCount++; }
        public void Point(InwSimpleVertex point) { Mesh.PointCount++; }
        public void SnapPoint(InwSimpleVertex point) { Mesh.PointCount++; }

        private ClashPointMillimeters ReadPoint(InwSimpleVertex vertex)
        {
            var coordinates = vertex.coord as IEnumerable;
            if (coordinates == null) throw new InvalidDataException("InwSimpleVertex.coord не содержит массив координат.");
            var values = coordinates.Cast<object>().Take(3).Select(Convert.ToDouble).ToArray();
            if (values.Length != 3 || values.Any(value => double.IsNaN(value) || double.IsInfinity(value)))
                throw new InvalidDataException("Некорректная вершина mesh.");
            var x = values[0]; var y = values[1]; var z = values[2];
            var m = _transform;
            return new ClashPointMillimeters
            {
                X = (m[0] * x + m[4] * y + m[8] * z + m[12]) * _factor,
                Y = (m[1] * x + m[5] * y + m[9] * z + m[13]) * _factor,
                Z = (m[2] * x + m[6] * y + m[10] * z + m[14]) * _factor,
            };
        }

        private static double[] IdentityMatrix() => new double[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };
    }

    private sealed class TriangleBudget
    {
        private int _remaining;
        public TriangleBudget(int total) { _remaining = Math.Max(1, total); }
        public bool TryConsume()
        {
            if (_remaining <= 0) return false;
            _remaining--;
            return true;
        }
    }

    private struct VertexKey : IEquatable<VertexKey>
    {
        public VertexKey(ClashPointMillimeters point) { X = point.X; Y = point.Y; Z = point.Z; }
        public double X { get; }
        public double Y { get; }
        public double Z { get; }
        public bool Equals(VertexKey other) => X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z);
        public override bool Equals(object obj) => obj is VertexKey other && Equals(other);
        public override int GetHashCode() => unchecked((X.GetHashCode() * 397 ^ Y.GetHashCode()) * 397 ^ Z.GetHashCode());
    }
}
