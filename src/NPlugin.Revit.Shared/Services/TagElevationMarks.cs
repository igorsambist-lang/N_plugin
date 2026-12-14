using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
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

    public static int Place(View view, List<TagGroup> groups, ElevationMarkOptions options, Action<string> progress)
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
                var isEquipment = bic == BuiltInCategory.OST_MechanicalEquipment;
                if (isTerminal && !options.OnTerminals)
                    continue;
                if (isEquipment && !options.OnEquipment)
                    continue;
                if (!isTerminal && !isEquipment)
                    continue;

                try
                {
                    progress?.Invoke(Loc.Get("Tag_ElevationMarksPrefix") + element.Name);
                    if (TryGetBottomPoint(element, out var point))
                        candidates.Add((point, element));
                }
                catch (Exception ex)
                {
                    Log.Error($"TagSolver: ошибка высотной отметки элемента {element.Id}: " + ex.Message);
                }
            }
        }

        // Трубы: одна отметка на горизонтальный прогон одного уровня.
        if (options.OnPipes)
        {
            var pipes = groups.Where(g => g.Kind == TagGroupKind.Pipe)
                .SelectMany(g => g.Elements)
                .OfType<Pipe>()
                .Distinct()
                .ToList();
            foreach (var pipe in TagNetworkTracer.PickHorizontalPipesByElevation(pipes, ElevationTolerance))
            {
                var half = GetHalfHeight(pipe);
                var point = pipe.GetLocationPoint();
                if (point != null)
                    candidates.Add((new XYZ(point.X, point.Y, point.Z - half), pipe));
            }
        }

        // Воздуховоды: одна отметка на горизонтальный прогон одного уровня.
        if (options.OnDucts)
        {
            var chains = TagNetworkTracer.TraceAllChains(groups.Where(g => g.Kind == TagGroupKind.Duct).ToList());
            foreach (var chain in TagNetworkTracer.PickHorizontalChainsByElevation(chains, ElevationTolerance))
            {
                var segment = chain.Segments.OrderByDescending(s => s.Length).First();
                var half = GetHalfHeight(segment.Element);
                var point = segment.CenterLine.Evaluate(0.5, true);
                candidates.Add((new XYZ(point.X, point.Y, point.Z - half), segment.Element));
            }
        }

        // Дедупликация: 2+ отметки, близкие на виде (в плоскости разметки) —
        // остаётся одна. Верх и низ стояка на изометрии разнесены по экрану
        // и сохраняются обе; близость считается по UV вида, порог с масштабом.
        var plane = view.GetAnnotationPlane();
        var mergeDistance = Math.Max(0.75, view.Scale * 0.01);
        var kept = new List<(XYZ Point, Element Element)>();
        foreach (var candidate in candidates)
        {
            var uv = candidate.Point.ProjectToPlane(plane);
            if (kept.Any(k => k.Point.ProjectToPlane(plane).DistanceTo(uv) < mergeDistance))
                continue;
            kept.Add(candidate);
        }

        var created = 0;
        foreach (var (point, element) in kept)
        {
            try
            {
                progress?.Invoke(Loc.Get("Tag_ElevationMarkPrefix") + element.Name);
                if (PlaceSpot(doc, view, element, point, options.TypeId) != null)
                    created++;
            }
            catch (Exception ex)
            {
                Log.Error($"TagSolver: ошибка высотной отметки элемента {element.Id}: " + ex.Message);
            }
        }

        return created;
    }

    /// <summary>Полу высоты сечения: радиус для круглого, половина высоты для прямоугольного.</summary>
    private static double GetHalfHeight(Element element)
    {
        var connector = element.GetConnectors().FirstOrDefault();
        if (connector == null)
            return 0.0;
        if (connector.Shape == ConnectorProfileType.Round)
            return connector.Radius;
        return connector.Height > 0 ? connector.Height / 2.0 : 0.0;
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
    private static SpotDimension PlaceSpot(Document doc, View view, Element element, XYZ point, ElementId typeId)
    {
        var up = view.UpDirection;
        var scale = view.Scale;
        var bend = point + up * (0.005 * scale);     // полка
        var textPos = point + up * (0.013 * scale);  // текст над полкой

        var references = new List<Reference>();
        var edgeReference = GetClosestEdgeReference(element, point);
        if (edgeReference != null)
            references.Add(edgeReference);
        references.Add(new Reference(element));

        foreach (var reference in references)
        {
            try
            {
                var spot = doc.Create.NewSpotElevation(view, reference, point, bend, textPos, point, true);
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
            catch
            {
                // пробуем следующий вариант ссылки
            }
        }

        Log.Error($"TagSolver: не удалось создать высотную отметку элемента {element.Id} в точке {point}");
        return null;
    }

    /// <summary>Ближайшая к точке линейная кромка твердого тела — для корректной ссылки отметки.</summary>
    private static Reference GetClosestEdgeReference(Element element, XYZ point)
    {
        var geometry = element.get_Geometry(new Options
        {
            ComputeReferences = true,
            DetailLevel = ViewDetailLevel.Fine,
        });
        if (geometry == null)
            return null;

        Reference best = null;
        var bestDistance = double.MaxValue;
        foreach (var geo in geometry)
        {
            if (!(geo is Solid solid) || solid.Volume <= 0.0)
                continue;
            foreach (Edge edge in solid.Edges)
            {
                if (!(edge.AsCurve() is Line line))
                    continue;
                var distance = Math.Min(point.DistanceTo(line.GetEndPoint(0)), point.DistanceTo(line.GetEndPoint(1)));
                if (distance < bestDistance)
                {
                    var reference = edge.Reference;
                    if (reference == null)
                        continue;
                    bestDistance = distance;
                    best = reference;
                }
            }
        }
        return best;
    }
}
