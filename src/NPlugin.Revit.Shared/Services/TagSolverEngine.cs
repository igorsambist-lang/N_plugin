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
    public TagLayoutMode LayoutMode;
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
    private static void CheckCancellation(Func<bool> shouldCancel)
    {
        if (shouldCancel?.Invoke() == true) throw new OperationCanceledException();
    }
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
        bool withLeaders, bool allowDuplicates, Action<string> progress, Func<bool> shouldCancel = null)
    {
        var result = new TagPlacementResult();
        var doc = view.Document;
        var taggedElementIds = allowDuplicates
            ? new HashSet<ElementId>()
            : CollectTaggedElementIds(doc, view);

        foreach (var plan in TagNetworkTracer.BuildDuctPlans(selected, view))
        {
            var chains = pipeOptions.LayoutMode == TagLayoutMode.Detailed
                ? plan.Chains.SelectMany(chain => chain.Segments).GroupBy(segment => segment.Element.Id)
                    .Select(group => new TagNetworkTracer.DuctChain { Segments = new List<TagNetworkTracer.DuctSegment> { group.OrderByDescending(segment => segment.Length).First() } }).ToList()
                : plan.Chains;
            foreach (var chain in chains)
            {
                CheckCancellation(shouldCancel);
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
                    var point = segment.Element.GetVisibleLocationPoint(view);
                    if (point == null) continue;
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
            CheckCancellation(shouldCancel);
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
                    elements = (pipeOptions.PipeIsSegment || pipeOptions.LayoutMode == TagLayoutMode.Detailed ? pipes.Where(pipe => pipe.GetLengthOfElement() >= pipeOptions.MinPipeLength).ToList()
                        : TagNetworkTracer.PickPipeRuns(pipes, pipeOptions.MinPipeLength))
                        .Cast<Element>()
                        .ToList();
                }
                else if (group.Kind == TagGroupKind.DuctInsulation)
                {
                    elements = LongestInsulationsPerType(elements).ToList();
                }

                foreach (var element in elements)
                {
                    CheckCancellation(shouldCancel);
                    try
                    {
                        if (!allowDuplicates && taggedElementIds.Contains(element.Id))
                        {
                            result.AlreadyTagged++;
                            continue;
                        }
                        progress?.Invoke(Loc.Get("Tag_TagPrefix") + element.Name);
                        var point = element.GetVisibleLocationPoint(view);
                        if (point == null) continue;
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
            catch (OperationCanceledException) { throw; }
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
    public static int SolveTagOverlaps(Document doc, View view, Action<string> progress, TagLayoutMode mode = TagLayoutMode.Automatic,
        ISet<ElementId> fixedIds = null, Action<int> reportOverlapPairs = null, Func<OutlineUV, bool> acceptsPosition = null, ISet<ElementId> rejected = null, bool allowCrowded = true, bool moveMarks = true, ISet<ElementId> ignoredIds = null, Func<bool> shouldCancel = null)
    {
        var marks = CollectMarks(doc, view).Where(mark => ignoredIds == null || !ignoredIds.Contains(mark.Id)).ToList();
        var fixedAnnotations = CollectFixedAnnotationOutlines(doc, view, acceptsPosition != null);
        var annotationIndex = new OutlineSpatialIndex(5.0);
        foreach (var item in fixedAnnotations.Select((outline, i) => new { outline, key = long.MinValue + i }))
            annotationIndex.Add(item.key, item.outline);

        // Контуры строим по реальным габаритам текста марки: выноска расширяет
        // габарит, поэтому на время замера отключаем её у всех марок (один реген).
        var tags = marks.Select(m => doc.GetElement(m.Id)).OfType<IndependentTag>().Where(tag => fixedIds == null || !fixedIds.Contains(tag.Id)).ToList();
        var originalLeaderStates = tags.ToDictionary(tag => tag.Id, tag => tag.HasLeader);
        foreach (var tag in tags.Where(tag => tag.HasLeader))
            tag.HasLeader = false;
        doc.Regenerate();

        var fixedText = acceptsPosition == null || fixedIds == null ? new Dictionary<ElementId, OutlineUV>() : MeasureFixedPlanTags(doc, view, marks, fixedIds);
        var outlines = new Dictionary<ElementId, OutlineUV>();
        foreach (var mark in marks)
        {
            try
            {
                progress?.Invoke(Loc.Get("Tag_TagContours"));
                outlines[mark.Id] = fixedText.TryGetValue(mark.Id, out var textOutline) ? textOutline : mark.GetOutline();
                if (acceptsPosition != null && doc.GetElement(mark.Id) is IndependentTag planTag)
                    outlines[mark.Id] = ConservativePlanOutline(planTag, view, outlines[mark.Id]);
                if (fixedIds != null && fixedIds.Contains(mark.Id))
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
        var leaderLines = new List<(UV Start, UV End)>();
        var plane = view.GetAnnotationPlane();
        var maxDistance = MaxLeaderMm(mode).MillimetersToFeet() * Math.Max(1, view.Scale);
        var paperGap = 1.0.MillimetersToFeet() * Math.Max(1, view.Scale);
        var paperUnit = 1.0.MillimetersToFeet() * Math.Max(1, view.Scale);
        var occupiedPaperArea = outlines.Values.Sum(box => (box.Max.U - box.Min.U) * (box.Max.V - box.Min.V)) / (paperUnit * paperUnit);
        var overflowRadius = Math.Min(180, Math.Max(60, 20 + 2.5 * Math.Sqrt(occupiedPaperArea / Math.PI)));
        if (acceptsPosition != null) overflowRadius = Math.Min(40, overflowRadius);
        foreach (var mark in marks.Where(item => fixedIds != null && fixedIds.Contains(item.Id)))
            try { leaderLines.Add((mark.GetAnchor().ProjectToPlane(plane), mark.GetHead().ProjectToPlane(plane))); } catch { }
        foreach (var mark in marks.OrderBy(item => item.Priority).ThenBy(item => Ids.GetValue(item.Id)))
        {
            CheckCancellation(shouldCancel);
            try
            {
                progress?.Invoke(Loc.Get("Tag_CheckTagPrefix") + Ids.GetValue(mark.Id));
                if (!outlines.TryGetValue(mark.Id, out var outline))
                {
                    if (fixedIds == null || !fixedIds.Contains(mark.Id)) rejected?.Add(mark.Id);
                    continue;
                }
                var anchor = mark.GetAnchor().ProjectToPlane(plane);
                if (fixedIds != null && fixedIds.Contains(mark.Id))
                    continue;
                var key = Ids.GetValue(mark.Id);
                annotationIndex.Remove(key);
                var head = mark.GetHead().ProjectToPlane(plane);
                var padded = new OutlineUV(new UV(outline.Min.U - paperGap, outline.Min.V - paperGap), new UV(outline.Max.U + paperGap, outline.Max.V + paperGap));
                if ((acceptsPosition == null || acceptsPosition(padded)) && head.DistanceTo(anchor) <= maxDistance && !annotationIndex.Intersects(padded) && !systemIndex.Intersects(padded, mark.ObstacleExclusions)
                    && !leaderLines.Any(line => SegmentsCross(anchor, head, line.Start, line.End) || SegmentHitsBox(line.Start, line.End, padded))
                    && !annotationIndex.IntersectsSegment(anchor, head))
                {
                    clean++;
                    annotationIndex.Add(key, outline);
                    leaderLines.Add((anchor, head));
                    continue;
                }

                // First use short leaders, then expand the search based on annotation density.
                if (moveMarks && (SearchPosition(mark, outline, annotationIndex, systemIndex, outlines, view, mode, leaderLines, acceptsPosition: acceptsPosition, allowCrowded: allowCrowded) ||
                    SearchPosition(mark, outline, annotationIndex, systemIndex, outlines, view, mode, leaderLines, true, overflowRadius, acceptsPosition, allowCrowded)))
                {
                    moved++;
                    if (systemIndex.Intersects(outlines[mark.Id], mark.ObstacleExclusions))
                        crossed++;
                }
                else
                {
                    crossed++;
                    annotationIndex.Add(key, outline);
                    Log.Warn($"TagSolver: не найдено свободное место для {mark.Id}; режим {mode}, масштаб 1:{view.Scale}.");
                    if (rejected != null && (!allowCrowded || (acceptsPosition != null && !acceptsPosition(padded))))
                    {
                        rejected.Add(mark.Id);
                        annotationIndex.Remove(key);
                        continue;
                    }
                }
                leaderLines.Add((anchor, mark.GetHead().ProjectToPlane(plane)));
            }
            catch (Exception ex)
            {
                // одна проблемная марка не должна останавливать разрешение наложений
                Log.Error("TagSolver: ошибка обработки марки " + mark.Id + ": " + ex);
                if (rejected != null && (fixedIds == null || !fixedIds.Contains(mark.Id))) rejected.Add(mark.Id);
                if (outlines.TryGetValue(mark.Id, out var restoreOutline))
                    annotationIndex.Add(Ids.GetValue(mark.Id), restoreOutline);
            }
        }

        if (view.Scale >= 100 && acceptsPosition == null && moveMarks)
            moved += CompactLayout(marks, outlines, fixedIds, annotationIndex, systemIndex, view, mode, progress,
                mode == TagLayoutMode.Detailed && view.Scale == 100 ? 55 : 22);

        // контроль: пересечения среди итоговых контуров (марка-марка)
        var finalOutlines = outlines.Where(pair => rejected == null || !rejected.Contains(pair.Key)).ToList();
        var overlapPairs = 0;
        for (var i = 0; i < finalOutlines.Count; i++)
        {
            for (var j = i + 1; j < finalOutlines.Count; j++)
            {
                if ((acceptsPosition == null || fixedIds == null || !fixedIds.Contains(finalOutlines[i].Key) || !fixedIds.Contains(finalOutlines[j].Key)) && finalOutlines[i].Value.Intersects(finalOutlines[j].Value))
                    overlapPairs++;
            }
        }

        reportOverlapPairs?.Invoke(overlapPairs);
        Log.Info($"TagSolver: марок {marks.Count}, чистых {clean}, перемещено {moved}, с пересечением системы {crossed}; пересечений марок в итоге: {overlapPairs}");
        return moved;
    }

    /// <summary>
    /// Фаза 3: у всех марок выноска вправо или влево от головки на расстояние
    /// половины ширины марки. Работает на 3D-видах и планах.
    /// Возвращает число обработанных марок.
    /// </summary>
    private static OutlineUV ConservativePlanOutline(IndependentTag tag, View view, OutlineUV measured)
    {
        var unit = Math.Max(1, view.Scale) / 304.8;
        var head = tag.TagHeadPosition.ProjectToPlane(view.GetAnnotationPlane());
        var lines = (tag.TagText ?? string.Empty).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var width = Math.Max(5, lines.DefaultIfEmpty(string.Empty).Max(line => line.Length) * 1.5) * unit;
        var height = Math.Max(6, lines.Length * 3.5 + 2) * unit;
        return new OutlineUV(new UV(Math.Min(measured.Min.U, head.U - width / 2), Math.Min(measured.Min.V, head.V - height / 2)),
            new UV(Math.Max(measured.Max.U, head.U + width / 2), Math.Max(measured.Max.V, head.V + height / 2)));
    }
    private static Dictionary<ElementId, OutlineUV> MeasureFixedPlanTags(Document doc, View view, List<PlacedMark> marks, ISet<ElementId> fixedIds)
    {
        var result = new Dictionary<ElementId, OutlineUV>();
        var tags = marks.Where(mark => fixedIds.Contains(mark.Id)).Select(mark => doc.GetElement(mark.Id)).OfType<IndependentTag>().ToList();
        // Temporarily remove the leaders under a rolled-back subtransaction; bounding boxes of complete leaders are not text boxes.
        using (var sub = new SubTransaction(doc))
        {
            sub.Start();
            try
            {
                foreach (var tag in tags.Where(tag => tag.HasLeader && !tag.Pinned && tag.GroupId == ElementId.InvalidElementId))
                    try { tag.HasLeader = false; } catch { }
                doc.Regenerate();
                foreach (var tag in tags)
                {
                    try
                    {
                        result[tag.Id] = tag.HasLeader ? BuildOutline(doc, view.Id, tag.TagHeadPosition, tag.TagText, GetLeaderLength(tag)) : GetOutlineUV(tag);
                    }
                    catch (Exception ex) { Log.Warn("TagSolver: " + ex.Message); }
                }
            }
            finally { sub.RollBack(); }
        }
        return result;
    }
    public static int EnableLeaderLines(Document doc, View view, Action<string> progress, ISet<ElementId> fixedIds = null, bool preserveHeadPosition = false, Func<bool> shouldCancel = null)
    {
        var tags = new FilteredElementCollector(doc, view.Id)
            .OfClass(typeof(IndependentTag))
            .Cast<IndependentTag>()
            .ToList();

        var plane = view.GetAnnotationPlane();
        var paperUnit = 1.0.MillimetersToFeet() * Math.Max(1, view.Scale);
        var textBoxes = new Dictionary<ElementId, OutlineUV>();
        var routes = new List<(UV Start, UV End)>();
        foreach (var mark in CollectMarks(doc, view))
        {
            try
            {
                var element = doc.GetElement(mark.Id);
                if (element is IndependentTag tag)
                {
                    textBoxes[mark.Id] = BuildOutline(doc, view.Id, tag.TagHeadPosition, tag.TagText, GetLeaderLength(tag));
                    if (fixedIds != null && fixedIds.Contains(tag.Id))
                    {
                        var reference = tag.GetTaggedReferences().FirstOrDefault();
                        if (reference != null && tag.HasLeader)
                        {
                            var anchor = tag.GetLeaderEnd(reference).ProjectToPlane(plane);
                            var head = tag.TagHeadPosition.ProjectToPlane(plane);
                            if (tag.HasLeaderElbow(reference))
                            {
                                var elbow = tag.GetLeaderElbow(reference).ProjectToPlane(plane);
                                routes.Add((anchor, elbow));
                                routes.Add((elbow, head));
                            }
                            else routes.Add((anchor, head));
                        }
                    }
                }
                else if (element is SpotDimension spot)
                {
                    textBoxes[mark.Id] = GetSpotOutlineUV(doc, spot);
                    var anchor = spot.Origin.ProjectToPlane(plane);
                    var head = spot.TextPosition.ProjectToPlane(plane);
                    if (spot.HasLeader && spot.LeaderHasShoulder)
                    {
                        var elbow = spot.LeaderShoulderPosition.ProjectToPlane(plane);
                        routes.Add((anchor, elbow));
                        routes.Add((elbow, head));
                    }
                    else routes.Add((anchor, head));
                }
            }
            catch (Exception ex) { Log.Warn($"TagSolver: не удалось прочитать контур выноски {mark.Id}: {ex.Message}"); }
        }

        var mutable = new List<LeaderPlan>();
        foreach (var tag in tags.OrderBy(TagPriority).ThenBy(t => Ids.GetValue(t.Id)))
        {
            CheckCancellation(shouldCancel);
            if (fixedIds != null && fixedIds.Contains(tag.Id)) continue;
            try
            {
                var reference = tag.GetTaggedReferences().FirstOrDefault();
                var taggedElement = reference == null ? null : doc.GetElement(reference);
                if (taggedElement == null || !textBoxes.TryGetValue(tag.Id, out var outline)) continue;
                var head = tag.TagHeadPosition;
                var width = Math.Min(outline.Max.U - outline.Min.U, 12 * paperUnit);
                var originalAnchor = TagAnchor(tag, view);
                if (originalAnchor == null) continue;
                AxisOnView axis = null;
                if (taggedElement.Location is LocationCurve location && TagElementExtensions.TryGetVisibleAxis(view, location.Curve, out var start, out var end))
                    axis = new AxisOnView { Start = start, End = end, Plane = plane };
                var plan = new LeaderPlan { Tag = tag, Reference = reference };
                foreach (var sign in new[] { -1.0, 1.0 })
                {
                    var elbow = head + view.RightDirection * sign * Math.Max(2 * paperUnit, width / 2.2);
                    var anchors = new List<XYZ> { originalAnchor };
                    if (axis != null)
                    {
                        anchors.Add(axis.Project(elbow).Point);
                        if (view.Scale >= 100)
                            foreach (var fraction in new[] { 0.15, 0.35, 0.65, 0.85 })
                                anchors.Add(axis.Start + (axis.End - axis.Start) * fraction);
                    }
                    foreach (var anchor in anchors)
                    {
                        var a = anchor.ProjectToPlane(plane);
                        var b = elbow.ProjectToPlane(plane);
                        var c = head.ProjectToPlane(plane);
                        var textCount = textBoxes.Count(pair => pair.Key != tag.Id &&
                            (SegmentHitsBox(a, b, pair.Value) || SegmentHitsBox(b, c, pair.Value)));
                        plan.Options.Add(new LeaderOption { Anchor = anchor, Elbow = elbow, Path = new[] { (a, b), (b, c) },
                            BaseScore = (a.DistanceTo(b) + b.DistanceTo(c)) / paperUnit + 120 * textCount });
                    }
                }
                if (plan.Options.Count > 0) mutable.Add(plan);
            }
            catch (Exception ex) { Log.Error($"TagSolver: ошибка расчёта выноски {tag.Id}: {ex.Message}"); }
        }

        double Cost(LeaderOption option, IEnumerable<(UV Start, UV End)> existing) => option.BaseScore +
            75 * existing.Sum(line => option.Path.Count(segment => SegmentsConflict(segment.Start, segment.End, line.Start, line.End, 0.4 * paperUnit)));
        // Start with a greedy solution and then improve the complete network. Later tags can otherwise block earlier tags.
        var chosenRoutes = new List<(UV Start, UV End)>(routes);
        foreach (var plan in mutable)
        {
            CheckCancellation(shouldCancel);
            plan.Chosen = plan.Options.OrderBy(option => Cost(option, chosenRoutes)).First();
            chosenRoutes.AddRange(plan.Chosen.Path);
        }
        if (view.Scale >= 100)
        {
            for (var pass = 0; pass < 3; pass++)
            {
                var changed = false;
                var sequence = pass % 2 == 0 ? mutable : mutable.AsEnumerable().Reverse();
                foreach (var plan in sequence)
                {
                    var otherRoutes = routes.Concat(mutable.Where(other => other != plan).SelectMany(other => other.Chosen.Path)).ToList();
                    var best = plan.Options.OrderBy(option => Cost(option, otherRoutes)).First();
                    if (Cost(best, otherRoutes) + 0.001 >= Cost(plan.Chosen, otherRoutes)) continue;
                    plan.Chosen = best;
                    changed = true;
                }
                if (!changed) break;
            }
        }
        var processed = 0;
        foreach (var plan in mutable)
        {
            CheckCancellation(shouldCancel);
            try
            {
                var previousHead = plan.Tag.TagHeadPosition;
                plan.Tag.HasLeader = true;
                plan.Tag.LeaderEndCondition = LeaderEndCondition.Free;
                plan.Tag.SetLeaderEnd(plan.Reference, plan.Chosen.Anchor);
                plan.Tag.SetLeaderElbow(plan.Reference, plan.Chosen.Elbow);
                if (preserveHeadPosition && !plan.Tag.TagHeadPosition.IsAlmostEqualTo(previousHead)) plan.Tag.TagHeadPosition = previousHead;
                processed++;
                progress?.Invoke(Loc.Get("Tag_LeadersProcessed") + processed + Loc.Get("Common_Of") + tags.Count);
            }
            catch (Exception ex) { Log.Error($"TagSolver: ошибка простановки выноски {plan.Tag.Id}: {ex.Message}"); }
        }
        return processed;
    }

    private sealed class LeaderPlan
    {
        public IndependentTag Tag;
        public Reference Reference;
        public List<LeaderOption> Options = new List<LeaderOption>();
        public LeaderOption Chosen;
    }

    private sealed class LeaderOption
    {
        public XYZ Anchor;
        public XYZ Elbow;
        public (UV Start, UV End)[] Path;
        public double BaseScore;
    }

    private static bool SegmentsConflict(UV a, UV b, UV c, UV d, double clearance)
    {
        if (SegmentsCross(a, b, c, d)) return true;
        var direction = b - a;
        var other = d - c;
        var length = direction.GetLength();
        var otherLength = other.GetLength();
        if (length < clearance || otherLength < clearance) return false;
        var along = direction / length;
        double Cross(UV x, UV y) => x.U * y.V - x.V * y.U;
        if (Math.Abs(Cross(along, other / otherLength)) > 0.08) return false;
        if (Math.Abs(Cross(along, c - a)) > clearance || Math.Abs(Cross(along, d - a)) > clearance) return false;
        var first = (c - a).DotProduct(along);
        var second = (d - a).DotProduct(along);
        return Math.Min(length, Math.Max(first, second)) - Math.Max(0, Math.Min(first, second)) > 2 * clearance;
    }
    private class AxisOnView
    {
        public XYZ Start;
        public XYZ End;
        public Plane Plane;

        public (XYZ Point, double Distance) Project(XYZ point)
        {
            var start = Start.ProjectToPlane(Plane);
            var end = End.ProjectToPlane(Plane);
            var projected = point.ProjectToPlane(Plane);
            var direction = end - start;
            var squared = direction.DotProduct(direction);
            var fraction = squared < 1e-12 ? 0.5 : Math.Max(0, Math.Min(1, (projected - start).DotProduct(direction) / squared));
            var anchor = Start + (End - Start) * fraction;
            return (anchor, anchor.ProjectToPlane(Plane).DistanceTo(projected));
        }
    }

    /// <summary>Ось трубы, спроецированная на плоскость вида (null, если не прямая).</summary>
    private static AxisOnView PipeAxisOnView(Pipe pipe, View view)
    {
        if (!(pipe.Location is LocationCurve locationCurve))
            return null;
        if (!(locationCurve.Curve is Line line))
            return null;

        var plane = view.GetAnnotationPlane();
        return TagElementExtensions.TryGetVisibleAxis(view, line, out var start, out var end)
            ? new AxisOnView { Start = start, End = end, Plane = plane } : null;
    }

    // -------- марки и высотные отметки в сцене --------

    /// <summary>Элемент с головкой (марка или высотная отметка), участвующий в решении наложений.</summary>
    private class PlacedMark
    {
        public ElementId Id;
        public Func<OutlineUV> GetOutline;
        public Func<XYZ> GetHead;
        public Func<XYZ> GetAnchor;
        public Func<XYZ, XYZ> GetAnchorForHead;
        public Action<XYZ> MoveBy;
        public bool IsSpot; // высотная отметка: сохраняется измерительная точка
        public int Priority;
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
                GetAnchor = () => TagAnchor(t, view),
                GetAnchorForHead = TagAnchorResolver(t, view),
                Priority = TagPriority(t),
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
                GetAnchor = () => s.Origin,
                MoveBy = offset => MoveSpotHead(s, offset),
                Priority = 0,
                IsSpot = true,
            });
        }

        return marks;
    }

    private static void MoveSpotHead(SpotDimension spot, XYZ offset)
    {
        // Move the native shoulder together with the text; changing only the text drag
        // point leaves the elevation symbol at its previous location in some families.
        var target = spot.TextPosition + offset;
        if (spot.HasLeader && spot.LeaderHasShoulder)
            spot.LeaderShoulderPosition = spot.LeaderShoulderPosition + offset;
        else if (spot.HasLeader)
            spot.LeaderEndPosition = spot.LeaderEndPosition + offset;
        if (!spot.TextPosition.IsAlmostEqualTo(target)) spot.TextPosition = target;
    }
    private static Func<XYZ, XYZ> TagAnchorResolver(IndependentTag tag, View view)
    {
        try
        {
            var reference = tag.GetTaggedReferences().FirstOrDefault();
            var element = reference == null ? null : tag.Document.GetElement(reference);
            if (element?.Location is LocationCurve location && TagElementExtensions.TryGetVisibleAxis(view, location.Curve, out var start, out var end))
            {
                var axis = new AxisOnView { Start = start, End = end, Plane = view.GetAnnotationPlane() };
                return head => axis.Project(head).Point;
            }
            var anchor = element?.GetVisibleLocationPoint(view) ?? tag.TagHeadPosition;
            return head => anchor;
        }
        catch { return head => head; }
    }
    private static XYZ TagAnchor(IndependentTag tag, View view)
    {
        try
        {
            var reference = tag.GetTaggedReferences().FirstOrDefault();
            var element = reference == null ? null : tag.Document.GetElement(reference);
            if (element?.Location is LocationCurve location)
            {
                if (!TagElementExtensions.TryGetVisibleAxis(view, location.Curve, out var start, out var end)) return tag.TagHeadPosition;
                var axis = new AxisOnView { Start = start, End = end, Plane = view.GetAnnotationPlane() };
                return axis.Project(tag.TagHeadPosition).Point;
            }
            return element?.GetVisibleLocationPoint(view) ?? tag.TagHeadPosition;
        }
        catch { return tag.TagHeadPosition; }
    }

    private static int TagPriority(IndependentTag tag)
    {
        var category = tag.Category == null ? 0L : Ids.GetValue(tag.Category.Id);
        if (category == (long)(int)BuiltInCategory.OST_MechanicalEquipmentTags || category == (long)(int)BuiltInCategory.OST_DuctTerminalTags) return 1;
        if (category == (long)(int)BuiltInCategory.OST_PipeAccessoryTags || category == (long)(int)BuiltInCategory.OST_DuctAccessoryTags) return 2;
        return 3;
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
        long obstacleKey = long.MinValue;
        foreach (var element in new FilteredElementCollector(doc, view.Id)
                     .WhereElementIsNotElementType().WherePasses(categories))
        {
            try
            {
                if (element is MEPCurve curve && curve.Location is LocationCurve location && location.Curve is Line line)
                {
                    var connector = curve.GetConnectors().FirstOrDefault();
                    var radius = connector == null ? 0.05 : connector.Shape == ConnectorProfileType.Round ? connector.Radius :
                        Math.Sqrt(connector.Width * connector.Width + connector.Height * connector.Height) / 2;
                    var step = Math.Max(radius, 3.0.MillimetersToFeet() * Math.Max(1, view.Scale));
                    var pieces = Math.Max(1, Math.Min(80, (int)Math.Ceiling(line.Length / step)));
                    for (var i = 0; i < pieces; i++)
                    {
                        var a = line.Evaluate((double)i / pieces, true).ProjectToPlane(plane);
                        var b = line.Evaluate((double)(i + 1) / pieces, true).ProjectToPlane(plane);
                        var outlinePart = new OutlineUV(new UV(Math.Min(a.U, b.U) - radius, Math.Min(a.V, b.V) - radius),
                            new UV(Math.Max(a.U, b.U) + radius, Math.Max(a.V, b.V) + radius));
                        index.Add(obstacleKey++, outlinePart, Ids.GetValue(element.Id));
                    }
                    continue;
                }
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
    private static List<OutlineUV> CollectFixedAnnotationOutlines(Document doc, View view, bool includePlanAnnotations = false)
    {
        var plane = view.GetAnnotationPlane();
        var result = new List<OutlineUV>();
        var annotations = new FilteredElementCollector(doc, view.Id)
            .WhereElementIsNotElementType()
            .Where(e => e is TextNote || (e is Dimension && !(e is SpotDimension)) || (includePlanAnnotations && !(e is IndependentTag) && !(e is SpotDimension) && (e is Grid || (e.ViewSpecific && e.Category?.CategoryType == CategoryType.Annotation))));
        foreach (var element in annotations)
        {
            try
            {
                if (includePlanAnnotations && element is Grid grid)
                {
                    var gap = 0.4.MillimetersToFeet() * view.Scale;
                    foreach (var curve in grid.GetCurvesInView(DatumExtentType.ViewSpecific, view))
                    {
                        var pointsOnGrid = curve.Tessellate().Select(p => p.ProjectToPlane(plane)).ToList();
                        for (var i = 1; i < pointsOnGrid.Count; i++)
                        {
                            var a = pointsOnGrid[i - 1];
                            var b = pointsOnGrid[i];
                            var length = a.DistanceTo(b);
                            var count = Math.Max(1, Math.Min(150, (int)Math.Ceiling(length / (gap * 8))));
                            for (var part = 0; part < count; part++)
                            {
                                var left = a + (b - a) * ((double)part / count);
                                var right = a + (b - a) * ((double)(part + 1) / count);
                                result.Add(new OutlineUV(new UV(Math.Min(left.U, right.U) - gap, Math.Min(left.V, right.V) - gap),
                                    new UV(Math.Max(left.U, right.U) + gap, Math.Max(left.V, right.V) + gap)));
                            }
                        }
                    }
                    continue;
                }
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
    /// Поиск позиции с минимальным пересечением выносок и независимым зазором текста.
    /// </summary>
    private static int CompactLayout(List<PlacedMark> marks, Dictionary<ElementId, OutlineUV> outlines,
        ISet<ElementId> fixedIds, OutlineSpatialIndex annotations, OutlineSpatialIndex systems, View view,
        TagLayoutMode mode, Action<string> progress, double crossingPenalty)
    {
        var plane = view.GetAnnotationPlane();
        var unit = 1.0.MillimetersToFeet() * view.Scale;
        var routes = new Dictionary<ElementId, (UV Anchor, UV Head)>();
        foreach (var mark in marks.Where(item => outlines.ContainsKey(item.Id)))
        {
            try { routes[mark.Id] = (mark.GetAnchor().ProjectToPlane(plane), mark.GetHead().ProjectToPlane(plane)); }
            catch { }
        }
        var moved = 0;
        for (var pass = 0; pass < 3; pass++)
        {
            var changed = 0;
            var sequence = marks.Where(item => routes.ContainsKey(item.Id) && (fixedIds == null || !fixedIds.Contains(item.Id)))
                .OrderByDescending(item => routes[item.Id].Anchor.DistanceTo(routes[item.Id].Head)).ToList();
            foreach (var mark in sequence)
            {
                var key = Ids.GetValue(mark.Id);
                var outline = outlines[mark.Id];
                var current = routes[mark.Id];
                try
                {
                    progress?.Invoke(Loc.Get("Tag_CheckTagPrefix") + key);
                    annotations.Remove(key);
                    var head3 = mark.GetHead();
                    var others = routes.Where(pair => pair.Key != mark.Id).Select(pair => pair.Value).ToList();
                    double Score(UV anchor, UV head, OutlineUV box)
                    {
                        var crossings = others.Count(other => SegmentsConflict(anchor, head, other.Anchor, other.Head, 0.4 * unit));
                        var throughText = others.Count(other => SegmentHitsBox(other.Anchor, other.Head, box));
                        return anchor.DistanceTo(head) / unit + crossingPenalty * crossings + 45 * throughText +
                            (annotations.IntersectsSegment(anchor, head) ? 45 : 0) + (systems.Intersects(box, mark.ObstacleExclusions) ? 12 : 0);
                    }
                    var bestScore = Score(current.Anchor, current.Head, outline);
                    var bestTarget = current.Head;
                    var bestBox = outline;
                    var bestAnchor = current.Anchor;
                    var step = (mode == TagLayoutMode.Zoned ? 3.0 : 2.0) * unit;
                    var limit = Math.Min(100 * unit, Math.Max(18 * unit, current.Anchor.DistanceTo(current.Head)));
                    for (var ring = 1; ring * step <= limit; ring++)
                    {
                        var directions = Math.Min(48, Math.Max(16, ring * 3));
                        for (var index = 0; index < directions; index++)
                        {
                            var angle = index * Math.PI * 2 / directions;
                            var target = new UV(current.Anchor.U + ring * step * Math.Cos(angle), current.Anchor.V + ring * step * Math.Sin(angle));
                            if (mode == TagLayoutMode.Zoned) target = new UV(Math.Round(target.U / step) * step, Math.Round(target.V / step) * step);
                            var delta = target - current.Head;
                            var box = new OutlineUV(outline.Min + delta, outline.Max + delta);
                            var padded = new OutlineUV(box.Min - new UV(unit * 0.6, unit * 0.6), box.Max + new UV(unit * 0.6, unit * 0.6));
                            if (annotations.Intersects(padded)) continue;
                            var anchor = mark.GetAnchorForHead == null ? current.Anchor :
                                mark.GetAnchorForHead(head3 + plane.XVec * delta.U + plane.YVec * delta.V).ProjectToPlane(plane);
                            var score = Score(anchor, target, box);
                            if (score + 0.01 >= bestScore) continue;
                            bestScore = score;
                            bestTarget = target;
                            bestBox = box;
                            bestAnchor = anchor;
                        }
                    }
                    var move = bestTarget - current.Head;
                    if (move.GetLength() > 0.1 * unit && PlaceAt(mark, bestBox, move.U, move.V, outlines, view))
                    {
                        routes[mark.Id] = (bestAnchor, mark.GetHead().ProjectToPlane(plane));
                        changed++;
                    }
                }
                catch (Exception ex) { Log.Warn($"TagSolver: уточнение позиции {mark.Id}: {ex.Message}"); }
                finally { annotations.Add(key, outlines[mark.Id]); }
            }
            moved += changed;
            if (changed == 0) break;
        }
        return moved;
    }
    private static bool SearchPosition(PlacedMark mark, OutlineUV outline, OutlineSpatialIndex annotations,
        OutlineSpatialIndex systems, Dictionary<ElementId, OutlineUV> outlines, View view, TagLayoutMode mode,
        List<(UV Start, UV End)> leaders, bool allowSystemCrossing = false, double overflowRadius = 60, Func<OutlineUV, bool> acceptsPosition = null, bool allowCrowded = true)
    {
        var paperUnit = 1.0.MillimetersToFeet() * Math.Max(1, view.Scale);
        var step = (mode == TagLayoutMode.Zoned ? 2.5 : 1.5) * paperUnit;
        var maximum = (allowSystemCrossing ? overflowRadius : MaxLeaderMm(mode)) * paperUnit;
        var plane = view.GetAnnotationPlane();
        var head = mark.GetHead().ProjectToPlane(plane);
        var anchor = mark.GetAnchor().ProjectToPlane(plane);
        var gap = paperUnit;
        (OutlineUV Box, double U, double V, double Score)? best = null;
        for (var ring = 1; ring * step <= maximum; ring++)
        {
            var directions = Math.Min(64, Math.Max(16, (int)Math.Ceiling(Math.PI * ring)));
            for (var i = 0; i < directions; i++)
            {
                var angle = i * (Math.PI * 2.0) / directions;
                var target = new UV(anchor.U + ring * step * Math.Cos(angle), anchor.V + ring * step * Math.Sin(angle));
                if (mode == TagLayoutMode.Zoned)
                    target = new UV(Math.Round(target.U / step) * step, Math.Round(target.V / step) * step);
                var du = target.U - head.U;
                var dv = target.V - head.V;
                var shifted = new OutlineUV(new UV(outline.Min.U + du, outline.Min.V + dv),
                    new UV(outline.Max.U + du, outline.Max.V + dv));
                var padded = new OutlineUV(new UV(shifted.Min.U - gap, shifted.Min.V - gap),
                    new UV(shifted.Max.U + gap, shifted.Max.V + gap));
                if (annotations.Intersects(padded) || (acceptsPosition != null && !acceptsPosition(padded))) continue;
                var systemCrossing = systems.Intersects(padded, mark.ObstacleExclusions);
                var leaderCrossings = leaders.Count(line => SegmentsCross(anchor, target, line.Start, line.End));
                var leaderThroughText = leaders.Count(line => SegmentHitsBox(line.Start, line.End, padded));
                var textThroughLeader = annotations.IntersectsSegment(anchor, target);
                if ((!allowSystemCrossing && (systemCrossing || leaderCrossings > 0 || leaderThroughText > 0 || textThroughLeader)) || (!allowCrowded && (systemCrossing || leaderThroughText > 0 || textThroughLeader))) continue;
                var score = target.DistanceTo(anchor) / paperUnit + (systemCrossing ? 30 : 0) +
                    40 * leaderCrossings + 100 * leaderThroughText + (textThroughLeader ? 100 : 0);
                if (!best.HasValue || score < best.Value.Score)
                    best = (shifted, du, dv, score);
            }
            if (best.HasValue && best.Value.Score <= ring * step / paperUnit + 0.01) break;
        }
        if (!best.HasValue) return false;
        var position = best.Value;
        if (!PlaceAt(mark, position.Box, position.U, position.V, outlines, view)) return false;
        annotations.Add(Ids.GetValue(mark.Id), outlines[mark.Id]);
        return true;
    }

    private static bool SegmentHitsBox(UV start, UV end, OutlineUV box)
    {
        var left = Math.Min(start.U, end.U);
        var right = Math.Max(start.U, end.U);
        var bottom = Math.Min(start.V, end.V);
        var top = Math.Max(start.V, end.V);
        if (right < box.Min.U || left > box.Max.U || top < box.Min.V || bottom > box.Max.V) return false;
        bool Inside(UV p) => p.U >= box.Min.U && p.U <= box.Max.U && p.V >= box.Min.V && p.V <= box.Max.V;
        if (Inside(start) || Inside(end)) return true;
        var a = box.Min;
        var b = new UV(box.Max.U, box.Min.V);
        var c = box.Max;
        var d = new UV(box.Min.U, box.Max.V);
        return SegmentsCross(start, end, a, b) || SegmentsCross(start, end, b, c) ||
            SegmentsCross(start, end, c, d) || SegmentsCross(start, end, d, a);
    }
    private static double MaxLeaderMm(TagLayoutMode mode) => mode == TagLayoutMode.Zoned ? 35 : mode == TagLayoutMode.Detailed ? 30 : 25;

    private static bool SegmentsCross(UV a, UV b, UV c, UV d)
    {
        double Cross(UV p, UV q, UV r) => (q.U - p.U) * (r.V - p.V) - (q.V - p.V) * (r.U - p.U);
        return Cross(a, b, c) * Cross(a, b, d) < -1e-12 && Cross(c, d, a) * Cross(c, d, b) < -1e-12;
    }

    /// <summary>Uniform spatial hash for fast rectangle collision checks on the view plane.</summary>
    private sealed class OutlineSpatialIndex
    {
        private sealed class Entry { public long Key; public long Owner; public OutlineUV Box; public List<long> Cells; }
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
        public void Add(long key, OutlineUV box, long? owner = null)
        {
            Remove(key);
            var e = new Entry { Key = key, Owner = owner ?? key, Box = box, Cells = GetCells(box) };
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
        public bool IntersectsSegment(UV start, UV end) => _entries.Values.Any(entry => SegmentHitsBox(start, end, entry.Box));
        public bool Intersects(OutlineUV box, HashSet<long> excludedKeys = null)
        {
            var cells = GetCells(box);
            if (cells.Count == 0) return _entries.Values.Any(e => (excludedKeys == null || !excludedKeys.Contains(e.Owner)) && e.Box.Intersects(box));
            foreach (var key in _overflow) if (_entries.TryGetValue(key, out var large) && (excludedKeys == null || !excludedKeys.Contains(large.Owner)) && large.Box.Intersects(box)) return true;
            var seen = new HashSet<long>();
            foreach (var c in cells) if (_buckets.TryGetValue(c, out var list))
                foreach (var e in list) if ((excludedKeys == null || !excludedKeys.Contains(e.Owner)) && seen.Add(e.Key) && e.Box.Intersects(box)) return true;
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
        var actual = after.ProjectToPlane(plane) - before.ProjectToPlane(plane);
        outlines[mark.Id] = new OutlineUV(new UV(outline.Min.U + actual.U - du, outline.Min.V + actual.V - dv),
            new UV(outline.Max.U + actual.U - du, outline.Max.V + actual.V - dv));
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
        BuildOutline(doc, spot.OwnerViewId, spot.TextPosition,
            string.IsNullOrWhiteSpace(spot.ValueString) ? "+00.000" : spot.ValueString, 0.0, heightOverride: 0.011);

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
            var textLength = (tagText ?? "000000").Split('\n').Max(line => line.Length);
            width = Math.Max(4.0, textLength * 1.2).MillimetersToFeet() * scale;
        }

        var lineCount = Math.Max(1, (tagText ?? string.Empty).Split('\n').Length);
        var height = heightOverride > 0.0 ? scale * heightOverride : scale * ((5.0 / 381.0) + (lineCount - 1) * 1.5.MillimetersToFeet());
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
