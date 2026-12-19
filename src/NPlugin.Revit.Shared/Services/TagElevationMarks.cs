using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.DB.Mechanical;
using NPlugin.Core;
using NPlugin.Infrastructure;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Services;

/// <summary>Настройки расстановки высотных отметок.</summary>
public class ElevationMarkOptions
{
    public bool OnEquipment;   // оборудование: одна отметка в нижней точке
    public bool OnTerminals;   // воздухораспределители: одна отметка в нижней точке
    public bool OnDucts;       // воздуховоды: нижняя и верхняя точка участка
    public bool OnPipes;       // трубы: нижняя и верхняя точка участка
    public ElementId TypeId;   // тип высотной отметки (SpotDimensionType)
}

/// <summary>
/// Расстановка высотных отметок (SpotDimension). Простое правило:
/// оборудование и воздухораспределители — одна отметка в нижней точке;
/// воздуховоды и трубы — одна отметка в нижней точке каждого негоризонтального
/// участка (перепад высот). Горизонтальные прогоны и фитинги пропускаются.
/// Отметки, близкие на виде, объединяются в одну.
/// </summary>
public static class TagElevationMarks
{
    private const double ElevationTolerance = 0.032;  // ~10 мм — один уровень

    public static int Place(View view, List<TagGroup> groups, ElevationMarkOptions options, Action<string> progress, ISet<ElementId> createdIds = null)
    {
        var doc = view.Document;
        var candidates = new List<(XYZ Point, Element Element)>();

        // Оборудование и воздухораспределители — одна отметка в нижней точке.
        if (options.OnEquipment || options.OnTerminals)
        {
            foreach (var element in groups.Where(g => g.Kind == TagGroupKind.Generic).SelectMany(g => g.Elements))
            {
                var bic = element.Category == null
                    ? (BuiltInCategory)(-1)
                    : (BuiltInCategory)(int)Ids.GetValue(element.Category.Id);
                var isTerminal = bic == BuiltInCategory.OST_DuctTerminal;
                var isEquipment = bic == BuiltInCategory.OST_MechanicalEquipment || bic == BuiltInCategory.OST_PipeAccessory ||
                    bic == BuiltInCategory.OST_DuctAccessory || bic == BuiltInCategory.OST_PlumbingFixtures || bic == BuiltInCategory.OST_Sprinklers;
                if (isTerminal && !options.OnTerminals)
                    continue;
                if (isEquipment && !options.OnEquipment)
                    continue;
                if (!isTerminal && !isEquipment)
                    continue;

                try
                {
                    progress?.Invoke(Loc.Get("Tag_ElevationMarksPrefix") + element.Name);
                    var connections = element.GetConnectors().Where(connector => connector.IsConnected && connector.ConnectorType == ConnectorType.End).OrderBy(connector => connector.Origin.Z).ToList();
                    XYZ point = connections.FirstOrDefault()?.Origin;
                    if (point != null || TryGetBottomPoint(element, out point))
                        candidates.Add((point, element));
                }
                catch (Exception ex)
                {
                    Log.Error($"TagSolver: ошибка высотной отметки элемента {element.Id}: " + ex.Message);
                }
            }
        }

        // Group level runs by physical connectivity and the actual elevation basis.
        var curves = groups.SelectMany(g => g.Elements).OfType<MEPCurve>().Distinct()
            .Where(curve => (curve is Pipe && options.OnPipes) || (curve is Duct && options.OnDucts))
            .Where(curve => curve.Location is LocationCurve lc && lc.Curve is Line && !curve.IsVertical()).ToList();
        var horizontal = curves.Where(curve =>
        {
            var line = ((LocationCurve)curve.Location).Curve;
            return Math.Abs(line.GetEndPoint(0).Z - line.GetEndPoint(1).Z) <= ElevationTolerance;
        }).ToList();
        foreach (var curve in TagNetworkTracer.PickLevelRuns(horizontal, item => ElevationPoint(item, 0.5).Z, ElevationTolerance))
            candidates.Add((ElevationPoint(curve, 0.5), curve));
        foreach (var curve in curves.Except(horizontal))
        {
            candidates.Add((ElevationPoint(curve, 0), curve));
            candidates.Add((ElevationPoint(curve, 1), curve));
        }

        var plane = view.GetAnnotationPlane();
        var mergeDistance = 5.0.MillimetersToFeet() * Math.Max(1, view.Scale);
        var existing = new FilteredElementCollector(doc, view.Id).OfClass(typeof(SpotDimension)).Cast<SpotDimension>().ToList();
        var kept = new List<(XYZ Point, Element Element)>();
        foreach (var candidate in candidates)
        {
            if (!TagElementExtensions.IsPointWithinSection(view, candidate.Point)) continue;
            var uv = candidate.Point.ProjectToPlane(plane);
            if (existing.Any(spot => SameExistingSpot(spot, candidate.Element, candidate.Point))) continue;
            if (kept.Any(k => Math.Abs(k.Point.Z - candidate.Point.Z) <= ElevationTolerance &&
                k.Point.DistanceTo(candidate.Point) <= mergeDistance &&
                k.Point.ProjectToPlane(plane).DistanceTo(uv) < mergeDistance &&
                SameNetwork(k.Element, candidate.Element)))
                continue;
            kept.Add(candidate);
        }
        var pending = new List<(ElementId Id, XYZ Point, Element Element, int NextWitness)>();
        foreach (var (point, element) in kept)
        {
            try
            {
                progress?.Invoke(Loc.Get("Tag_ElevationMarkPrefix") + element.Name);
                var spot = PlaceSpot(doc, view, element, point, options.TypeId, 0, out var nextWitness);
                if (spot == null) continue;
                createdIds?.Add(spot.Id);
                pending.Add((spot.Id, point, element, nextWitness));
            }
            catch (Exception ex)
            {
                Log.Error($"TagSolver: ошибка высотной отметки элемента {element.Id}: {ex.Message}");
            }
        }

        var created = 0;
        // Revit may accept a geometry reference on creation but reject it when rebuilding the view.
        // Validate the new spot IDs after regeneration and try the next physical reference at the same elevation.
        for (var attempt = 0; attempt < 3 && pending.Count > 0; attempt++)
        {
            doc.Regenerate();
            var visible = new HashSet<ElementId>(new FilteredElementCollector(doc, view.Id)
                .OfClass(typeof(SpotDimension)).ToElementIds());
            var retry = new List<(ElementId Id, XYZ Point, Element Element, int NextWitness)>();
            foreach (var candidate in pending)
            {
                if (visible.Contains(candidate.Id) && doc.GetElement(candidate.Id) is SpotDimension spot &&
                    MatchesElevation(spot, candidate.Point))
                {
                    created++;
                    continue;
                }
                if (doc.GetElement(candidate.Id) != null) doc.Delete(candidate.Id);
                createdIds?.Remove(candidate.Id);
                if (attempt == 2) continue;
                var replacement = PlaceSpot(doc, view, candidate.Element, candidate.Point, options.TypeId,
                    candidate.NextWitness, out var nextWitness);
                if (replacement == null) continue;
                createdIds?.Add(replacement.Id);
                retry.Add((replacement.Id, candidate.Point, candidate.Element, nextWitness));
            }
            pending = retry;
        }
        return created;
    }

    private static bool MatchesElevation(SpotDimension spot, XYZ expected)
    {
        try { return Math.Abs(spot.Origin.Z - expected.Z) <= ElevationTolerance; }
        catch (Autodesk.Revit.Exceptions.InvalidOperationException) { return true; }
    }
    private static XYZ ElevationPoint(MEPCurve curve, double fraction)
    {
        var point = ((LocationCurve)curve.Location).Curve.Evaluate(fraction, true);
        var offset = 0.0;
        if (curve is Pipe pipe && pipe.MEPSystem is PipingSystem system && system.SystemType == PipeSystemType.Sanitary)
        {
            var inner = pipe.get_Parameter(BuiltInParameter.RBS_PIPE_INNER_DIAM_PARAM)?.AsDouble() ?? 0;
            offset = inner > 0 ? inner / 2 : pipe.Diameter / 2;
        }
        else if (curve is Duct)
        {
            var connector = curve.GetConnectors().FirstOrDefault();
            if (connector != null && connector.Shape == ConnectorProfileType.Rectangular)
                offset = connector.Height / 2;
        }
        return point - XYZ.BasisZ * offset;
    }

    private static bool SameNetwork(Element first, Element second)
    {
        if (first.Id == second.Id) return true;
        var firstSystems = first.GetConnectors().Select(c => c.MEPSystem?.Id).Where(id => id != null && id != ElementId.InvalidElementId).ToList();
        return firstSystems.Count > 0 && second.GetConnectors().Any(c => c.MEPSystem != null && firstSystems.Contains(c.MEPSystem.Id));
    }

    private static bool SameExistingSpot(SpotDimension spot, Element element, XYZ point)
    {
        try
        {
            return spot.References.Cast<Reference>().Any(reference => reference.ElementId == element.Id) &&
                spot.Origin.DistanceTo(point) <= ElevationTolerance;
        }
        catch { return false; }
    }
    /// <summary>Нижняя точка элемента: минимальный по Z конец самого низкого линейного ребра твердого тела.</summary>
    private static bool TryGetBottomPoint(Element element, out XYZ point)
    {
        point = null;
        var geometry = element.get_Geometry(new Options
        {
            ComputeReferences = true,
            DetailLevel = ViewDetailLevel.Fine,
        });
        if (geometry != null)
        {
            double bestZ = double.MaxValue;
            foreach (var geo in geometry)
            {
                if (!(geo is Solid solid) || solid.Volume <= 0.0)
                    continue;
                foreach (Edge edge in solid.Edges)
                {
                    if (!(edge.AsCurve() is Line line))
                        continue;
                    var p0 = line.GetEndPoint(0);
                    var p1 = line.GetEndPoint(1);
                    var low = p0.Z <= p1.Z ? p0 : p1;
                    if (low.Z < bestZ)
                    {
                        bestZ = low.Z;
                        point = low;
                    }
                }
            }
        }

        if (point != null)
            return true;

        var box = element.get_BoundingBox(null);
        if (box == null)
            return false;
        point = new XYZ((box.Min.X + box.Max.X) / 2.0, (box.Min.Y + box.Max.Y) / 2.0, box.Min.Z);
        return true;
    }

    /// <summary>Создаёт высотную отметку в точке элемента и задаёт её тип.
    /// Геометрия выноски явная: полка под текстом, чтобы текст не уползал
    /// под полку при последующих перемещениях отметки. Ссылка: ближайшая
    /// кромка, при неудаче — весь элемент.</summary>
    private static SpotDimension PlaceSpot(Document doc, View view, Element element, XYZ point, ElementId typeId, int startWitness, out int nextWitness)
    {
        var up = view.UpDirection;
        var scale = view.Scale;
        var bend = point + up * (3.0.MillimetersToFeet() * scale);
        var textPos = bend + view.RightDirection * (5.0.MillimetersToFeet() * scale);

        var witnesses = new List<(Reference Reference, XYZ Point)>();
        if (element.Location is LocationCurve location && location.Curve.Reference != null)
            witnesses.Add((location.Curve.Reference, point));
        witnesses.AddRange(GetGeometryWitnesses(element, view, point));

        string lastError = null;
        nextWitness = startWitness;
        for (var index = startWitness; index < witnesses.Count; index++)
        {
            nextWitness = index + 1;
            var witness = witnesses[index];
            SpotDimension spot = null;
            try
            {
                // Adopt a physical reference point only if its Z agrees with the required basis.
                if (Math.Abs(witness.Point.Z - point.Z) > ElevationTolerance || !TagElementExtensions.IsPointWithinSection(view, witness.Point)) continue;
                var move = witness.Point - point;
                spot = doc.Create.NewSpotElevation(view, witness.Reference, witness.Point, bend + move, textPos + move, witness.Point, true);
                if (spot == null) continue;
                // Origin is not populated until Revit regenerates the document. The geometry
                // witness above is already verified in model coordinates.
                try
                {
                    if (typeId != null && Ids.GetValue(typeId) != 0)
                        spot.ChangeTypeId(typeId);
                }
                catch (Exception ex)
                {
                    Log.Error("TagSolver: не удалось применить тип высотной отметки: " + ex.Message);
                }
                return spot;
            }
            catch (Exception ex)
            {
                lastError = ex.Message;
                if (spot != null && spot.IsValidObject) doc.Delete(spot.Id);
            }
        }
        Log.Error($"TagSolver: не удалось создать высотную отметку элемента {element.Id} в точке {point}: {lastError}");
        return null;
    }

    private static IEnumerable<(Reference Reference, XYZ Point)> GetGeometryWitnesses(Element element, View view, XYZ point)
    {
        var geometry = element.get_Geometry(new Options { ComputeReferences = true, View = view });
        if (geometry == null) yield break;
        var samples = new List<XYZ> { point };
        if (element is MEPCurve curve && curve.Location is LocationCurve lc && lc.Curve is Line line)
        {
            var connector = curve.GetConnectors().FirstOrDefault();
            var perpendicular = XYZ.BasisZ.CrossProduct(line.Direction);
            if (connector != null && connector.Shape == ConnectorProfileType.Round && perpendicular.GetLength() > 1e-8)
            {
                var side = perpendicular.Normalize() * connector.Radius;
                samples.Add(point + side);
                samples.Add(point - side);
            }
        }
        var candidates = new List<(Reference Reference, XYZ Point)>();
        void Examine(GeometryElement objects, Transform transform)
        {
            foreach (var obj in objects)
            {
                if (obj is GeometryInstance instance)
                {
                    Examine(instance.GetSymbolGeometry(), transform.Multiply(instance.Transform));
                }
                else if (obj is Solid solid && solid.Volume > 0)
                {
                    foreach (Face face in solid.Faces)
                    {
                        if (face.Reference == null) continue;
                        foreach (var sample in samples)
                        {
                            try
                            {
                                var projection = face.Project(transform.Inverse.OfPoint(sample));
                                if (projection == null) continue;
                                var world = transform.OfPoint(projection.XYZPoint);
                                if (Math.Abs(world.Z - point.Z) <= ElevationTolerance)
                                    candidates.Add((face.Reference, world));
                            }
                            catch { }
                        }
                    }
                    foreach (Edge edge in solid.Edges)
                    {
                        if (edge.Reference == null) continue;
                        try
                        {
                            var projection = edge.AsCurve().Project(transform.Inverse.OfPoint(point));
                            if (projection == null) continue;
                            var world = transform.OfPoint(projection.XYZPoint);
                            if (Math.Abs(world.Z - point.Z) <= ElevationTolerance)
                                candidates.Add((edge.Reference, world));
                        }
                        catch { }
                    }
                }
            }
        }
        Examine(geometry, Transform.Identity);
        foreach (var candidate in candidates.OrderBy(candidate => candidate.Point.DistanceTo(point)).Take(20))
            yield return candidate;
    }
}