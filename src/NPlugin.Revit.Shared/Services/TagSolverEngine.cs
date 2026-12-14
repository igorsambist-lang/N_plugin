using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using NPlugin.Core;
using NPlugin.Infrastructure;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Services;

/// <summary>
/// Вид группы элементов для маркировки и выбранный тип марки.
/// </summary>
public class TagGroup
{
    public string Key;                       // стабильный ключ для сохранения настроек
    public string Name;                      // отображаемое имя
    public List<Element> Elements = new List<Element>();
    public List<FamilySymbol> TagSymbols = new List<FamilySymbol>();
    public TagGroupKind Kind;
    public ConnectorProfileType? DuctProfile; // подгруппа воздуховодов по форме профиля
    public bool HasChildren;
    public bool DefaultSelected = true;      // соединительные детали по умолчанию выключены
    public long SelectedTagTypeId;           // выбранный в интерфейсе тип марки
    public List<TagGroup> Children = new List<TagGroup>();

    public ElementId ResolveSymbol(long tagTypeId) =>
        TagSymbols.FirstOrDefault(s => Ids.GetValue(s.Id) == tagTypeId)?.Id ?? TagSymbols.FirstOrDefault()?.Id;
}

public enum TagGroupKind
{
    Generic,          // оборудование, арматура, фитинги, спринклеры
    Pipe,             // трубы
    Duct,             // воздуховоды
    DuctInsulation    // изоляция воздуховодов
}

/// <summary>Настройки маркировки труб.</summary>
public class PipeTaggingOptions
{
    public bool TagVerticalPipes;
    public bool PipeIsSegment;   // true — каждая труба самостоятельна; false — маркировать участки
    public double MinPipeLength; // минимальная длина, футы
}

/// <summary>Фактический итог создания марок: элементы, дубли и ошибки отдельно.</summary>
public sealed class TagPlacementResult
{
    public int Created { get; internal set; }
    public int AlreadyTagged { get; internal set; }
    public int Failed { get; internal set; }
}

/// <summary>
/// Движок "Маркировать на виде": создание марок, высотных отметок,
/// разрешение наложений и простановка выносок.
/// Порт функционала Inpad TagSolver (команда Solve3DCommand).
/// </summary>
public static class TagSolverEngine
{
    private static readonly List<BuiltInCategory> ObstacleCategories = new List<BuiltInCategory>
    {
        BuiltInCategory.OST_PipeCurves,
        BuiltInCategory.OST_DuctCurves,
        BuiltInCategory.OST_DuctTerminal,
        BuiltInCategory.OST_MechanicalEquipment,
        BuiltInCategory.OST_PipeFitting,
        BuiltInCategory.OST_FlexDuctCurves,
        BuiltInCategory.OST_FlexPipeCurves,
        BuiltInCategory.OST_PipeAccessory,
        BuiltInCategory.OST_DuctAccessory,
    };

    /// <summary>Активный вид подходит: закреплённый 3D-вид или план.</summary>
    public static bool IsSupportedView(View view) =>
        view is View3D view3d ? view3d.IsLocked && !view3d.IsPerspective : view is ViewPlan;

    /// <summary>
    /// Фаза 1: создание марок. Возвращает число созданных марок.
    /// </summary>
    public static TagPlacementResult TagAllElements(View view, List<TagGroup> selected, PipeTaggingOptions pipeOptions,
        bool withLeaders, bool allowDuplicates, Action<string> progress)
    {
        var result = new TagPlacementResult();
        var doc = view.Document;
        var taggedElementIds = allowDuplicates
            ? new HashSet<ElementId>()
            : CollectTaggedElementIds(doc, view);

        foreach (var plan in TagNetworkTracer.BuildDuctPlans(selected, view))
        {
            foreach (var chain in plan.Chains)
            {
                try
                {
                    var segmentIds = chain.Segments.Select(s => s.Element.Id).Distinct().ToList();
                    if (!allowDuplicates && segmentIds.Any(taggedElementIds.Contains))
                    {
                        result.AlreadyTagged++;
                        continue;
                    }
                    progress?.Invoke(Loc.Get("Tag_DuctTagEllipsis"));
                    var segment = chain.Segments.OrderByDescending(s => s.Length).First();
                    var point = segment.CenterLine.Evaluate(0.5, true);
                    var tag = segment.Element.PlaceTagType(view, plan.TagSymbolId, point, withLeaders);
                    if (tag != null && TagReferencesElement(tag, segment.Element.Id))
                    {
                        result.Created++;
                        foreach (var id in segmentIds)
                            taggedElementIds.Add(id);
                    }
                    else
                    {
                        if (tag != null)
                            doc.Delete(tag.Id);
                        result.Failed++;
                    }
                }
                catch (Exception ex)
                {
                    result.Failed++;
                    Log.Error("TagSolver: ошибка маркировки воздуховода: " + ex.Message);
                }
            }
        }

        foreach (var group in selected.Where(g => g.Kind != TagGroupKind.Duct))
        {
            progress?.Invoke(Loc.Get("Tag_CreatingMarksPrefix") + group.Name);
            var elements = group.Elements;
            try
            {
                if (group.Kind == TagGroupKind.Pipe)
                {
                    var pipes = FilterPipes(elements, pipeOptions).Cast<Pipe>().ToList();
                    if (pipes.Count == 0)
                        continue;
                    // одна марка на прогон постоянного диаметра
                    elements = TagNetworkTracer.PickPipeRuns(pipes, pipeOptions.MinPipeLength)
                        .Cast<Element>()
                        .ToList();
                }
                else if (group.Kind == TagGroupKind.DuctInsulation)
                {
                    elements = LongestInsulationsPerType(elements).ToList();
                }

                foreach (var element in elements)
                {
                    try
                    {
                        if (!allowDuplicates && taggedElementIds.Contains(element.Id))
                        {
                            result.AlreadyTagged++;
                            continue;
                        }
                        progress?.Invoke(Loc.Get("Tag_TagPrefix") + element.Name);
                        var point = element.GetLocationPoint();
                        var tag = element.PlaceTagType(view, group.ResolveSymbol(group.SelectedTagTypeId), point, withLeaders);
                        if (tag != null && TagReferencesElement(tag, element.Id))
                        {
                            result.Created++;
                            taggedElementIds.Add(element.Id);
                        }
                        else
                        {
                            if (tag != null)
                                doc.Delete(tag.Id);
                            result.Failed++;
                        }
                    }
                    catch (Exception ex)
                    {
                        result.Failed++;
                        Log.Error($"TagSolver: ошибка маркировки элемента {element.Id}: " + ex.Message);
                    }
                }
            }
            catch (Exception ex)
            {
                result.Failed++;
                Log.Error("TagSolver: ошибка группы " + group.Name + ": " + ex.Message);
            }
        }

        Log.Info($"TagSolver: марки создано {result.Created}, уже имелись/пропущены {result.AlreadyTagged}, ошибок {result.Failed}.");
        return result;
    }

    private static HashSet<ElementId> CollectTaggedElementIds(Document doc, View view)
    {
        var ids = new HashSet<ElementId>();
        foreach (var tag in new FilteredElementCollector(doc, view.Id)
                     .OfClass(typeof(IndependentTag)).Cast<IndependentTag>())
        {
            try
            {
                foreach (var reference in tag.GetTaggedReferences())
                    if (reference != null && reference.LinkedElementId == ElementId.InvalidElementId
                        && reference.ElementId != ElementId.InvalidElementId)
                        ids.Add(reference.ElementId);
            }
            catch (Exception ex)
            {
                Log.Error($"TagSolver: не удалось прочитать ссылки марки {tag.Id}: {ex.Message}");
            }
        }
        return ids;
    }

    private static bool TagReferencesElement(IndependentTag tag, ElementId elementId)
    {
        try
        {
            return tag.GetTaggedReferences().Any(r => r != null
                && r.LinkedElementId == ElementId.InvalidElementId
                && r.ElementId.Equals(elementId));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Фаза 2: поиск свободного места для наложенных марок и высотных отметок.
    /// Марки не должны пересекаться никогда; пересечение системы допускается,
    /// только если свободного места нет. Возвращает число перемещённых элементов.
    /// </summary>
    public static int SolveTagOverlaps(Document doc, View view, Action<string> progress)
    {
        var marks = CollectMarks(doc, view);
        var fixedAnnotations = CollectFixedAnnotationOutlines(doc, view);
        var annotationIndex = new OutlineSpatialIndex(5.0);
        foreach (var item in fixedAnnotations.Select((outline, i) => new { outline, key = long.MinValue + i }))
            annotationIndex.Add(item.key, item.outline);

        // Контуры строим по реальным габаритам текста марки: выноска расширяет
        // габарит, поэтому на время замера отключаем её у всех марок (один реген).
        var tags = marks.Select(m => doc.GetElement(m.Id)).OfType<IndependentTag>().ToList();
        var originalLeaderStates = tags.ToDictionary(tag => tag.Id, tag => tag.HasLeader);
        foreach (var tag in tags.Where(tag => tag.HasLeader))
            tag.HasLeader = false;
        doc.Regenerate();

        var outlines = new Dictionary<ElementId, OutlineUV>();
        foreach (var mark in marks)
        {
            try
            {
                progress?.Invoke(Loc.Get("Tag_TagContours"));
                outlines[mark.Id] = mark.GetOutline();
                annotationIndex.Add(Ids.GetValue(mark.Id), outlines[mark.Id]);
            }
            catch (Exception ex)
            {
                Log.Error("TagSolver: ошибка построения контура: " + ex.Message);
            }
        }

        foreach (var tag in tags)
            if (originalLeaderStates.TryGetValue(tag.Id, out var hadLeader) && tag.HasLeader != hadLeader)
                tag.HasLeader = hadLeader;
        doc.Regenerate();

        // Система проверяется по проекциям габаритных коробок, рассчитанным один раз.
        // Запрос Solid+FilteredElementCollector для каждой пробной позиции делал
        // сотни марок практически неразрешимой задачей.
        var systemIndex = CollectSystemObstacleIndex(doc, view);

        var moved = 0;
        var clean = 0;
        var crossed = 0;
        foreach (var mark in marks)
        {
            try
            {
                progress?.Invoke(Loc.Get("Tag_CheckTagPrefix") + Ids.GetValue(mark.Id));
                if (!outlines.TryGetValue(mark.Id, out var outline))
                    continue;
                var key = Ids.GetValue(mark.Id);
                annotationIndex.Remove(key);
                if (!annotationIndex.Intersects(outline) && !systemIndex.Intersects(outline, mark.ObstacleExclusions))
                {
                    clean++;
                    annotationIndex.Add(key, outline);
                    continue;
                }

                // Высотные отметки не перемещаем: их выноска привязана к точке
                // измерения, любой перенос давал бы длинную выноску обратно.
                // Марки их учитывают (обтекают), сами отметки остаются на месте.
                if (mark.IsSpot)
                {
                    crossed++;
                    annotationIndex.Add(key, outline);
                    continue;
                }

                // как в Inpad: спиральный поиск чистого места; если не нашлось —
                // марка остаётся на элементе (пересечение допущено только при
                // отсутствии свободного места).
                if (SpiralSearch(mark, outline, annotationIndex, systemIndex, outlines, view))
                {
                    moved++;
                    if (systemIndex.Intersects(outlines[mark.Id], mark.ObstacleExclusions))
                        crossed++;
                }
                else
                {
                    crossed++;
                    annotationIndex.Add(key, outline);
                }
            }
            catch (Exception ex)
            {
                // одна проблемная марка не должна останавливать разрешение наложений
                Log.Error("TagSolver: ошибка обработки марки " + mark.Id + ": " + ex);
                if (outlines.TryGetValue(mark.Id, out var restoreOutline))
                    annotationIndex.Add(Ids.GetValue(mark.Id), restoreOutline);
            }
        }

        // контроль: пересечения среди итоговых контуров (марка-марка)
        var finalOutlines = outlines.Values.ToList();
        var overlapPairs = 0;
        for (var i = 0; i < finalOutlines.Count; i++)
        {
            for (var j = i + 1; j < finalOutlines.Count; j++)
            {
                if (finalOutlines[i].Intersects(finalOutlines[j]))
                    overlapPairs++;
            }
        }

        Log.Info($"TagSolver: марок {marks.Count}, чистых {clean}, перемещено {moved}, с пересечением системы {crossed}; пересечений марок в итоге: {overlapPairs}");
        return moved;
    }

    /// <summary>
    /// Фаза 3: у всех марок выноска вправо или влево от головки на расстояние
    /// половины ширины марки. Работает на 3D-видах и планах.
    /// Возвращает число обработанных марок.
    /// </summary>
    public static int EnableLeaderLines(Document doc, View view, Action<string> progress)
    {
        var tags = new FilteredElementCollector(doc, view.Id)
            .OfClass(typeof(IndependentTag))
            .Cast<IndependentTag>()
            .ToList();

        var processed = 0;
        foreach (var tag in tags)
        {
            try
            {
                var references = tag.GetTaggedReferences();
                if (references.Count == 0)
                    continue;
                var reference = references[0];

                var taggedElement = doc.GetElement(reference);
                if (taggedElement == null)
                    continue;

                var outline = BuildOutline(doc, tag.OwnerViewId, tag.TagHeadPosition, tag.TagText, GetLeaderLength(tag));
                if (outline == null)
                    continue;
                var width = outline.Max.U - outline.Min.U;

                var isAccessoryTag = tag.Category != null &&
                    (Ids.GetValue(tag.Category.Id) == (long)(int)BuiltInCategory.OST_MechanicalEquipmentTags ||
                     Ids.GetValue(tag.Category.Id) == (long)(int)BuiltInCategory.OST_DuctAccessory);

                var head = tag.TagHeadPosition;
                var right = view.RightDirection;
                var candidateA = head + right * (width / 2.2);
                var candidateB = head + (-right) * (width / 2.2);

                // Точка прикрепления выноски на элементе.
                XYZ leaderEnd;
                try { leaderEnd = tag.GetLeaderEnd(reference); }
                catch { leaderEnd = null; }
                if (leaderEnd == null || leaderEnd.DistanceTo(head) < 0.001)
                {
                    leaderEnd = taggedElement.GetLocationPoint();
                    if (leaderEnd == null)
                        continue;
                    tag.LeaderEndCondition = LeaderEndCondition.Free;
                    tag.SetLeaderEnd(reference, leaderEnd);
                }

                // Для труб конец выноски привязывается к оси от точек локтя
                // (головка ± ширина/2.2) — как в Inpad: выноска остаётся короткой,
                // а не тянется по проекции головки вдоль трубы.
                var elbow = CloserOnViewPlane(candidateA, candidateB, leaderEnd, view);
                if (taggedElement is Pipe pipe)
                {
                    var axisInfo = PipeAxisOnView(pipe, view);
                    if (axisInfo != null)
                    {
                        var footA = axisInfo.Axis.Project(candidateA.ProjectToPlane(axisInfo.Plane).ToXYZ(axisInfo.Plane));
                        var footB = axisInfo.Axis.Project(candidateB.ProjectToPlane(axisInfo.Plane).ToXYZ(axisInfo.Plane));
                        if (footA != null && footB != null)
                        {
                            var pickA = footA.Distance <= footB.Distance;
                            leaderEnd = (pickA ? footA : footB).XYZPoint;
                            elbow = pickA ? candidateA : candidateB;
                            tag.SetLeaderEnd(reference, leaderEnd);
                        }
                    }
                }

                tag.HasLeader = true;
                tag.SetLeaderElbow(reference, elbow);
                if (isAccessoryTag)
                {
                    tag.LeaderEndCondition = LeaderEndCondition.Free;
                    tag.SetLeaderEnd(reference, leaderEnd);
                }

                processed++;
                progress?.Invoke(Loc.Get("Tag_LeadersProcessed") + processed + Loc.Get("Common_Of") + tags.Count);
            }
            catch (Exception ex)
            {
                Log.Error("TagSolver: ошибка простановки выноски: " + ex.Message);
            }
        }

        return processed;
    }

    private class AxisOnView
    {
        public Line Axis;
        public Plane Plane;
    }

    /// <summary>Ось трубы, спроецированная на плоскость вида (null, если не прямая).</summary>
    private static AxisOnView PipeAxisOnView(Pipe pipe, View view)
    {
        if (!(pipe.Location is LocationCurve locationCurve))
            return null;
        if (!(locationCurve.Curve is Line line))
            return null;

        var plane = view.GetAnnotationPlane();
        var p0 = line.GetEndPoint(0).ProjectToPlane(plane).ToXYZ(plane);
        var p1 = line.GetEndPoint(1).ProjectToPlane(plane).ToXYZ(plane);
        return new AxisOnView { Axis = Line.CreateBound(p0, p1), Plane = plane };
    }

    // -------- марки и высотные отметки в сцене --------

    /// <summary>Элемент с головкой (марка или высотная отметка), участвующий в решении наложений.</summary>
    private class PlacedMark
    {
        public ElementId Id;
        public Func<OutlineUV> GetOutline;
        public Func<XYZ> GetHead;
        public Action<XYZ> MoveBy;
        public bool IsSpot; // высотная отметка — не перемещается (выноска привязана к точке измерения)
        public HashSet<long> ObstacleExclusions = new HashSet<long>();
    }

    private static List<PlacedMark> CollectMarks(Document doc, View view)
    {
        var marks = new List<PlacedMark>();

        var tags = new FilteredElementCollector(doc, view.Id)
            .OfClass(typeof(IndependentTag))
            .Cast<IndependentTag>()
            .ToList();

        foreach (var tag in tags)
        {
            var t = tag;
            marks.Add(new PlacedMark
            {
                Id = t.Id,
                GetOutline = () => GetOutlineUV(t),
                GetHead = () => t.TagHeadPosition,
                MoveBy = offset => t.TagHeadPosition = t.TagHeadPosition + offset,
                ObstacleExclusions = GetTaggedElementKeys(t),
            });
        }

        var spots = new FilteredElementCollector(doc, view.Id)
            .OfClass(typeof(SpotDimension))
            .Cast<SpotDimension>()
            .ToList();
        foreach (var spot in spots)
        {
            var s = spot;
            marks.Add(new PlacedMark
            {
                Id = s.Id,
                GetOutline = () => GetSpotOutlineUV(doc, s),
                GetHead = () => s.TextPosition,
                MoveBy = offset => ElementTransformUtils.MoveElement(doc, s.Id, offset),
                IsSpot = true,
            });
        }

        return marks;
    }

    private static HashSet<long> GetTaggedElementKeys(IndependentTag tag)
    {
        var result = new HashSet<long>();
        try
        {
            foreach (var reference in tag.GetTaggedReferences())
                if (reference != null && reference.LinkedElementId == ElementId.InvalidElementId
                    && reference.ElementId != ElementId.InvalidElementId)
                    result.Add(Ids.GetValue(reference.ElementId));
        }
        catch (Exception ex) { Log.Error($"TagSolver: не удалось получить элементы марки {tag.Id}: {ex.Message}"); }
        return result;
    }

    // -------- фильтры элементов --------

    private static IEnumerable<Element> FilterPipes(IEnumerable<Element> elements, PipeTaggingOptions options)
    {
        var pipes = elements.OfType<Pipe>().ToList();
        if (!options.TagVerticalPipes)
            pipes = pipes.Where(p => !p.IsVertical()).ToList();
        return pipes;
    }

    private static IEnumerable<Element> LongestInsulationsPerType(IEnumerable<Element> elements)
    {
        return elements.OfType<DuctInsulation>()
            .GroupBy(i => i.GetTypeId())
            .Select(g => g.OrderByDescending(e => e.GetLengthOfElement()).First())
            .Cast<Element>();
    }

    // -------- контуры и перемещение --------

    private static OutlineSpatialIndex CollectSystemObstacleIndex(Document doc, View view)
    {
        var index = new OutlineSpatialIndex(5.0);
        if (!(view is View3D) && !(view is ViewPlan)) return index;
        var plane = view.GetAnnotationPlane();
        var categories = new ElementMulticategoryFilter(ObstacleCategories);
        foreach (var element in new FilteredElementCollector(doc, view.Id)
                     .WhereElementIsNotElementType().WherePasses(categories))
        {
            try
            {
                var box = element.get_BoundingBox(view);
                if (box == null) continue;
                var points = Enumerable.Range(0, 8).Select(i => new XYZ(
                    (i & 1) == 0 ? box.Min.X : box.Max.X,
                    (i & 2) == 0 ? box.Min.Y : box.Max.Y,
                    (i & 4) == 0 ? box.Min.Z : box.Max.Z).ProjectToPlane(plane)).ToList();
                var outline = new OutlineUV(new UV(points.Min(p => p.U), points.Min(p => p.V)),
                    new UV(points.Max(p => p.U), points.Max(p => p.V)));
                index.Add(Ids.GetValue(element.Id), outline);
            }
            catch (Exception ex) { Log.Error($"TagSolver: ошибка контура препятствия {element.Id}: {ex.Message}"); }
        }
        return index;
    }

    /// <summary>Существующие размерные линии и текст — неподвижные препятствия для марок.</summary>
    private static List<OutlineUV> CollectFixedAnnotationOutlines(Document doc, View view)
    {
        var plane = view.GetAnnotationPlane();
        var result = new List<OutlineUV>();
        var annotations = new FilteredElementCollector(doc, view.Id)
            .WhereElementIsNotElementType()
            .Where(e => e is TextNote || e is Dimension);
        foreach (var element in annotations)
        {
            try
            {
                var box = element.get_BoundingBox(view);
                if (box == null)
                    continue;
                var points = Enumerable.Range(0, 8).Select(i => new XYZ(
                    (i & 1) == 0 ? box.Min.X : box.Max.X,
                    (i & 2) == 0 ? box.Min.Y : box.Max.Y,
                    (i & 4) == 0 ? box.Min.Z : box.Max.Z).ProjectToPlane(plane)).ToList();
                var minU = points.Min(p => p.U);
                var maxU = points.Max(p => p.U);
                var minV = points.Min(p => p.V);
                var maxV = points.Max(p => p.V);
                if (maxU > minU && maxV > minV)
                    result.Add(new OutlineUV(new UV(minU, minV), new UV(maxU, maxV)));
            }
            catch (Exception ex)
            {
                Log.Error($"TagSolver: не удалось учесть аннотацию {element.Id} при поиске места: {ex.Message}");
            }
        }
        return result;
    }


    /// <summary>
    /// Спиральный поиск ближайшего свободного места. Если за 12 колец места нет —
    /// марка остаётся на элементе.
    /// </summary>
    private static bool SpiralSearch(PlacedMark mark, OutlineUV outline, OutlineSpatialIndex annotations,
        OutlineSpatialIndex systems, Dictionary<ElementId, OutlineUV> outlines, View view)
    {
        var width = outline.Max.U - outline.Min.U;
        var height = outline.Max.V - outline.Min.V;
        // Шаг в модели соответствует размеру марки на листе: фиксированный
        // шаг в 1 фут перескакивал через маленькие зазоры и чрезмерно уводил текст.
        var step = Math.Max(Math.Max(width, height) * 0.45,
            1.0.MillimetersToFeet() * Math.Max(1, view.Scale));
        for (var ring = 1; ring <= 12; ring++)
        {
            var directions = 8 + (ring - 1) * 4;
            for (var i = 0; i < directions; i++)
            {
                var angle = i * (Math.PI * 2.0) / directions;
                var du = ring * step * Math.Cos(angle);
                var dv = ring * step * Math.Sin(angle);
                var shifted = new OutlineUV(
                    new UV(outline.Min.U + du, outline.Min.V + dv),
                    new UV(outline.Max.U + du, outline.Max.V + dv));
                if (annotations.Intersects(shifted))
                    continue;
                if (systems.Intersects(shifted, mark.ObstacleExclusions))
                    continue;

                if (PlaceAt(mark, shifted, du, dv, outlines, view))
                {
                    annotations.Add(Ids.GetValue(mark.Id), shifted);
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Uniform spatial hash for fast rectangle collision checks on the view plane.</summary>
    private sealed class OutlineSpatialIndex
    {
        private sealed class Entry { public long Key; public OutlineUV Box; public List<long> Cells; }
        private readonly double _cell;
        private readonly Dictionary<long, List<Entry>> _buckets = new Dictionary<long, List<Entry>>();
        private readonly Dictionary<long, Entry> _entries = new Dictionary<long, Entry>();
        private readonly HashSet<long> _overflow = new HashSet<long>();
        public OutlineSpatialIndex(double cell) { _cell = cell; }
        private long CellKey(int x, int y) => ((long)x << 32) ^ (uint)y;
        private List<long> GetCells(OutlineUV b)
        {
            var x0 = (int)Math.Floor(b.Min.U / _cell); var x1 = (int)Math.Floor(b.Max.U / _cell);
            var y0 = (int)Math.Floor(b.Min.V / _cell); var y1 = (int)Math.Floor(b.Max.V / _cell);
            var cells = new List<long>();
            // Avoid pathological huge bounding boxes flooding the index.
            if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) > 4096) return cells;
            for (var x = x0; x <= x1; x++) for (var y = y0; y <= y1; y++) cells.Add(CellKey(x, y));
            return cells;
        }
        public void Add(long key, OutlineUV box)
        {
            Remove(key);
            var e = new Entry { Key = key, Box = box, Cells = GetCells(box) };
            _entries[key] = e;
            if (e.Cells.Count == 0) { _overflow.Add(key); return; }
            foreach (var c in e.Cells) { if (!_buckets.TryGetValue(c, out var list)) _buckets[c] = list = new List<Entry>(); list.Add(e); }
        }
        public void Remove(long key)
        {
            if (!_entries.TryGetValue(key, out var e)) return;
            _entries.Remove(key);
            _overflow.Remove(key);
            foreach (var c in e.Cells) if (_buckets.TryGetValue(c, out var list)) { list.Remove(e); if (list.Count == 0) _buckets.Remove(c); }
        }
        public bool Intersects(OutlineUV box, HashSet<long> excludedKeys = null)
        {
            var cells = GetCells(box);
            if (cells.Count == 0) return _entries.Values.Any(e => (excludedKeys == null || !excludedKeys.Contains(e.Key)) && e.Box.Intersects(box));
            foreach (var key in _overflow) if ((excludedKeys == null || !excludedKeys.Contains(key)) && _entries.TryGetValue(key, out var large) && large.Box.Intersects(box)) return true;
            var seen = new HashSet<long>();
            foreach (var c in cells) if (_buckets.TryGetValue(c, out var list))
                foreach (var e in list) if ((excludedKeys == null || !excludedKeys.Contains(e.Key)) && seen.Add(e.Key) && e.Box.Intersects(box)) return true;
            return false;
        }
    }

    private static bool PlaceAt(PlacedMark mark, OutlineUV outline, double du, double dv,
        Dictionary<ElementId, OutlineUV> outlines, View view)
    {
        var plane = view.GetAnnotationPlane();
        var offset = plane.XVec * du + plane.YVec * dv;
        var before = mark.GetHead();
        mark.MoveBy(offset);
        var after = mark.GetHead();
        if (before == null || after == null || before.IsAlmostEqualTo(after))
            return false;
        outlines[mark.Id] = outline;
        return true;
    }

    /// <summary>
    /// Прямоугольный контур марки: по реальному габариту текста на виде
    /// (выноски на время замера отключены — см. SolveTagOverlaps).
    /// При недоступности габарита — оценка по масштабу как в Inpad.
    /// </summary>
    public static OutlineUV GetOutlineUV(IndependentTag tag)
    {
        var doc = tag.Document;
        var view = doc.GetElement(tag.OwnerViewId) as View;
        if (view == null)
            throw new InvalidOperationException(Loc.Get("Tag_CannotGetTagView"));

        var plane = view.GetAnnotationPlane();

        // контур — по реальному габариту текста: оценка по масштабу на схемах
        // с параллельными трубами завышает размер и уводит марки далеко
        var box = tag.get_BoundingBox(view);
        if (box != null)
        {
            double minU = double.MaxValue, minV = double.MaxValue;
            double maxU = double.MinValue, maxV = double.MinValue;
            for (var i = 0; i < 8; i++)
            {
                var corner = new XYZ(
                    (i & 1) == 0 ? box.Min.X : box.Max.X,
                    (i & 2) == 0 ? box.Min.Y : box.Max.Y,
                    (i & 4) == 0 ? box.Min.Z : box.Max.Z);
                var uv = corner.ProjectToPlane(plane);
                minU = Math.Min(minU, uv.U);
                maxU = Math.Max(maxU, uv.U);
                minV = Math.Min(minV, uv.V);
                maxV = Math.Max(maxV, uv.V);
            }

            if (maxU > minU && maxV > minV)
            {
                // запас 10% по периметру, как в Inpad
                var centerU = (minU + maxU) / 2.0;
                var centerV = (minV + maxV) / 2.0;
                var halfU = (maxU - minU) / 2.0 * 1.1;
                var halfV = (maxV - minV) / 2.0 * 1.1;
                return new OutlineUV(
                    new UV(centerU - halfU, centerV - halfV),
                    new UV(centerU + halfU, centerV + halfV));
            }
        }

        return BuildOutline(doc, tag.OwnerViewId, tag.TagHeadPosition, tag.TagText, GetLeaderLength(tag));
    }

    /// <summary>Прямоугольный контур высотной отметки: выше марки,
    /// чтобы контур покрывал текст и полку — иначе решатель коллизий
    /// считает отметки компактнее, чем они есть на виде.</summary>
    private static OutlineUV GetSpotOutlineUV(Document doc, SpotDimension spot) =>
        BuildOutline(doc, spot.OwnerViewId, spot.TextPosition, null, 0.0, heightOverride: 0.011);

    /// <summary>Значение параметра «Длина выносок» семейства марки, умноженное на масштаб.</summary>
    private static double GetLeaderLength(IndependentTag tag)
    {
        var symbol = tag.Document.GetElement(tag.GetTypeId()) as FamilySymbol;
        if (symbol == null)
            return 0.0;
        var parameter = symbol.Parameters.Cast<Parameter>().FirstOrDefault(p =>
        {
            var name = p.Definition?.Name?.ToLowerInvariant();
            return name != null
                && (name.Contains(Loc.Get("Common_LengthLower")) || name.Contains("length"))
                && (name.Contains("выноски") || name.Contains("полки") || name.Contains("leader"));
        });
        return parameter?.AsDouble() ?? 0.0;
    }

    private static OutlineUV BuildOutline(Document doc, ElementId viewId, XYZ headPosition, string tagText,
        double leaderLength, double heightOverride = 0.0)
    {
        var view = doc.GetElement(viewId) as View;
        if (view == null)
            throw new InvalidOperationException(Loc.Get("Tag_CannotGetTagView"));

        var scale = view.Scale;
        var width = leaderLength > 0.0 ? leaderLength * scale : 0.0;

        if (width == 0.0)
        {
            // таблица оценки ширины по длине текста — как в Inpad:
            // резервирует место с запасом, чтобы марки не налезали друг на друга
            var textLength = tagText?.Length ?? 12;
            var factor = textLength switch
            {
                11 => 0.018,
                12 => 0.02,
                13 => 0.022,
                14 => 0.024,
                15 => 0.026,
                16 => 0.028,
                17 => 0.03,
                18 => 0.032,
                19 => 0.034,
                20 => 0.036,
                _ => 0.042,
            };
            width = scale * factor;
        }

        var height = heightOverride > 0.0 ? scale * heightOverride : scale * (5.0 / 381.0);
        width *= 1.1;

        var plane = view.GetAnnotationPlane();
        var viewPoint = headPosition.ProjectToPlane(plane);
        return new OutlineUV(
            new UV(viewPoint.U - width / 2.0, viewPoint.V - height),
            new UV(viewPoint.U + width / 2.0, viewPoint.V + height));
    }

    // -------- выноски --------

    private static XYZ CloserOnViewPlane(XYZ a, XYZ b, XYZ target, View view)
    {
        var plane = view.GetAnnotationPlane();
        var pa = a.ProjectToPlane(plane);
        var pb = b.ProjectToPlane(plane);
        var pt = target.ProjectToPlane(plane);
        return pt.DistanceTo(pa) > pt.DistanceTo(pb) ? b : a;
    }
}
