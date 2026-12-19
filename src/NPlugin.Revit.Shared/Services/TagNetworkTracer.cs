using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using NPlugin.Core;
using NPlugin.Infrastructure;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Services;

/// <summary>
/// Трассировка инженерных сетей для групповой маркировки:
/// пролёты воздуховодов (цепочки прямолинейных участков между фитингами)
/// и участки трубопроводов (участки между фитингами/оборудованием).
/// </summary>
public static class TagNetworkTracer
{
    #region Воздуховоды

    public class DuctSegment
    {
        public Element Element;          // воздуховод-владелец участка
        public List<Connector> Connectors;
        public Curve CenterLine;         // осевая линия участка
        public double Length => CenterLine.Length;
    }

    public class DuctChain
    {
        public List<DuctSegment> Segments = new List<DuctSegment>();
        public bool Ended;               // цепочка завершена фитингом
    }

    public class DuctPlan
    {
        public List<DuctChain> Chains;
        public ElementId TagSymbolId;
    }

    /// <summary>Планы маркировки воздуховодов: по одной марке на прямой пролёт.</summary>
    public static List<DuctPlan> BuildDuctPlans(List<TagGroup> selected, View view)
    {
        var plans = new List<DuctPlan>();
        foreach (var group in selected.Where(g => g.Kind == TagGroupKind.Duct))
        {
            try
            {
                var startDucts = group.Elements.Where(e => e.IsDuctAppropriate()).Cast<Duct>().GroupBy(duct => duct.MEPSystem?.Id).Select(items => items.First()).ToList();
                if (startDucts.Count == 0)
                {
                    Log.Error($"TagSolver: воздуховоды «{group.Name}»: нет подходящих воздуховодов ({group.Elements.Count} элементов)");
                    continue;
                }
                var symbolId = group.ResolveSymbol(group.SelectedTagTypeId);
                if (symbolId == null)
                {
                    Log.Error("TagSolver: воздуховоды «" + group.Name + Loc.Get("Tag_NoTagTypeSuffix"));
                    continue;
                }
                // Не объединяем сегменты через фитинги: маркировка ведётся
                // отдельно для каждого прямого пролёта на выбранном виде.
                var chains = startDucts.SelectMany(duct => TraceDuctNetwork(duct, group.DuctProfile, view)).ToList();
                Log.Info($"TagSolver: воздуховоды «{group.Name}»: {group.Elements.Count} элементов, {chains.Count} прогонов");
                plans.Add(new DuctPlan
                {
                    Chains = chains,
                    TagSymbolId = symbolId,
                });
            }
            catch (Exception ex)
            {
                Log.Error("TagSolver: ошибка трассировки воздуховодов: " + ex.Message);
            }
        }
        return plans;
    }

    /// <summary>
    /// Обходит сеть воздуховодов, начиная с заданного, и выделяет прямые пролёты
    /// (цепочки участков между фитингами/оборудованием).
    /// </summary>
    private static List<DuctChain> TraceDuctNetwork(Duct startDuct, ConnectorProfileType? profile, View view)
    {
        var doc = startDuct.Document;
        var startSystemId = startDuct.MEPSystem?.Id;
        var remaining = new HashSet<Element>(new FilteredElementCollector(doc, view.Id).ToElements()
            .Where(e => !(e is Duct duct)
                || ((!profile.HasValue || duct.DuctType.Shape == profile.Value)
                    && SameSystem(startSystemId, duct.MEPSystem?.Id))));

        var chains = new List<DuctChain>();
        var totalAppropriate = remaining.Count(e => e.IsDuctAppropriate());
        var iterations = 0;
        var current = startDuct;

        while (remaining.Any(e => e.IsDuctAppropriate()) && iterations < totalAppropriate)
        {
            iterations++;
            if (iterations > 1)
            {
                current = remaining.FirstOrDefault(e => e.IsDuctAppropriate()) as Duct;
                if (current == null)
                    break;
            }
            remaining.Remove(current);

            var segments = SplitIntoSegments(current).OrderByDescending(s => s.Connectors[0].Origin.Z);
            foreach (var segment in segments)
            {
                var level = new List<DuctChain> { new DuctChain() };
                level[0].Segments.Add(segment);
                var visited = new HashSet<ElementId> { current.Id };
                var first = true;

                foreach (var connector in segment.Connectors)
                {
                    TraverseConnector(connector, remaining, level, visited);

                    var nonEmpty = level.Where(c => c.Segments.Any()).ToList();
                    if (first)
                        chains.AddRange(nonEmpty);
                    else
                        chains.AddRange(nonEmpty.Skip(1));
                    level.Clear();
                    level.Add(chains.Last());
                    first = false;
                }
            }
        }

        return chains;
    }

    /// <summary>Разбивает воздуховод с несколькими соединителями на прямые участки.</summary>
    private static List<DuctSegment> SplitIntoSegments(Duct duct)
    {
        var connectors = duct.ConnectorManager.Connectors.Cast<Connector>().ToList();
        if (connectors.Count == 2)
            return new List<DuctSegment> { CreateSegment(duct, connectors) };

        // Начальный соединитель: торцевой предпочтителен. Направление потока
        // не читаем — AssignedFlowDirection не поддерживается у соединителей
        // кривых (воздуховодов/труб) и бросает исключение.
        var start = connectors.FirstOrDefault(c => c.ConnectorType == ConnectorType.End)
            ?? connectors[0];

        var ordered = connectors.OrderBy(c => c.Origin.DistanceTo(start.Origin)).ToList();
        var segments = new List<DuctSegment>();
        for (var i = 1; i < ordered.Count; i++)
        {
            if (ordered[i - 1].Origin.DistanceTo(ordered[i].Origin) >= TagElementExtensions.MinGapBetweenSegments())
                segments.Add(CreateSegment(duct, new List<Connector> { ordered[i - 1], ordered[i] }));
        }
        return segments;
    }

    private static DuctSegment CreateSegment(Element element, List<Connector> connectors)
    {
        var p0 = connectors[0].Origin;
        var p1 = connectors[1].Origin;
        return new DuctSegment
        {
            Element = element,
            Connectors = connectors,
            CenterLine = Line.CreateBound(p0, p1),
        };
    }

    /// <summary>Рекурсивный обход от соединителя: достраивает цепочки сегментов сети.</summary>
    private static void TraverseConnector(Connector connector, HashSet<Element> remaining,
        List<DuctChain> level, HashSet<ElementId> visited)
    {
        foreach (var element in connector.GetConnectedHvacElements())
        {
            if (!visited.Add(element.Id) || !remaining.Remove(element))
                continue;

            List<Connector> connectors;
            if (element is MEPCurve mepCurve)
                connectors = mepCurve.ConnectorManager.GetHvacConnectors();
            else if (element is FamilyInstance family)
                connectors = family.MEPModel?.ConnectorManager.GetHvacConnectors() ?? new List<Connector>();
            else
                connectors = new List<Connector>();

            if (connectors.Count <= 1)
                break;

            if (connectors.Count == 2)
            {
                if (element is Duct duct
                    && connectors[0].Origin.DistanceTo(connectors[1].Origin) >= 0.001
                    && duct.GetLengthOfElement() > TagElementExtensions.MinDuctSectionLength)
                {
                    var segment = CreateSegment(element, connectors);
                    if (!level.Last().Ended)
                        level.Last().Segments.Add(segment);
                    else
                        level.Add(new DuctChain { Segments = { segment } });
                }
                foreach (var c in connectors)
                    TraverseConnector(c, remaining, level, visited);
                continue;
            }

            if (element is FamilyInstance)
            {
                foreach (var c in connectors)
                {
                    level.Last().Ended = true;
                    TraverseConnector(c, remaining, level, visited);
                }
                continue;
            }

            if (!(element is Duct other))
                continue;

            foreach (var segment in SplitIntoSegments(other))
            {
                if (segment.Length > TagElementExtensions.MinDuctSectionLength)
                    level.Add(new DuctChain { Segments = { segment } });
            }
            level.Last().Ended = true;
            foreach (var c in connectors)
            {
                level.Last().Ended = true;
                TraverseConnector(c, remaining, level, visited);
            }
        }
    }

    /// <summary>Находит пролёты сети воздуховодов, начиная с заданных воздуховодов.</summary>
    public static List<DuctChain> TraceAllChains(List<TagGroup> ductGroups)
    {
        var chains = new List<DuctChain>();
        foreach (var group in ductGroups)
        {
            try
            {
                var startDuct = group.Elements.Where(e => e.IsDuctAppropriate()).Cast<Duct>().FirstOrDefault();
                if (startDuct == null)
                    continue;
                chains.AddRange(TraceDuctNetwork(startDuct, group.DuctProfile, startDuct.Document.ActiveView));
            }
            catch (Exception ex)
            {
                Log.Error("TagSolver: ошибка трассировки воздуховодов: " + ex.Message);
            }
        }
        return chains;
    }

    private static bool SameSystem(ElementId left, ElementId right) =>
        left == null ? right == null : right != null && left.Equals(right);

    /// <summary>Граница пролёта: точка на конце цепочки и оцевая отметка в ней.</summary>
    public class DuctBoundaryInfo
    {
        public XYZ Point;
        public double AxisElevation;
        public Element Element;
        public string Node;  // ключ узла (фитинг), см. NodeKeyOf
    }

    /// <summary>Граничные точки цепочки: концы первого и последнего сегментов, не ведущие внутрь цепочки.</summary>
    public static List<DuctBoundaryInfo> GetChainBoundaries(DuctChain chain)
    {
        var elements = new HashSet<Element>(chain.Segments.Select(s => s.Element));
        var result = new List<DuctBoundaryInfo>();
        foreach (var segment in new[] { chain.Segments.First(), chain.Segments.Last() }.Distinct())
        {
            foreach (var connector in segment.Connectors)
            {
                var leadsInside = connector.AllRefs.Cast<Connector>().Any(r => elements.Contains(r.Owner));
                if (leadsInside)
                    continue;
                result.Add(new DuctBoundaryInfo
                {
                    Point = connector.Origin,
                    AxisElevation = connector.Origin.Z,
                    Element = segment.Element,
                    Node = NodeKeyOf(connector, elements),
                });
            }
        }
        return result;
    }

    /// <summary>Ключ узла сети: внешний элемент границы (фитинг) или сам соединитель.</summary>
    private static string NodeKeyOf(Connector boundaryConnector, HashSet<Element> chainElements)
    {
        var external = boundaryConnector.AllRefs.Cast<Connector>()
            .FirstOrDefault(r => !chainElements.Contains(r.Owner));
        return external?.Owner != null
            ? "el:" + Ids.GetValue(external.Owner.Id)
            : "conn:" + boundaryConnector.Id;
    }

    #endregion

    #region Трубы

    /// <summary>Участок трубопровода с граничными точками для высотных отметок.</summary>
    public class PipeSectionInfo
    {
        public Pipe Representative;
        public List<Pipe> Pipes = new List<Pipe>();
        public XYZ StartPoint;
        public XYZ EndPoint;
        public double StartElevation;
        public double EndElevation;
        public string StartNode;  // ключ узла (фитинг), см. NodeKeyOf
        public string EndNode;
    }

    /// <summary>Возвращает участки трубопровода (прямые прогоны) с граничными точками.</summary>
    public static List<PipeSectionInfo> CollectPipeSections(List<Pipe> pipes)
    {
        var remaining = new HashSet<Pipe>(pipes);
        var result = new List<PipeSectionInfo>();
        while (remaining.Any())
        {
            var section = new PipeSection(remaining.First(), remaining);
            var info = ExtractSectionInfo(section);
            if (info != null)
                result.Add(info);
        }
        return result;
    }

    private static PipeSectionInfo ExtractSectionInfo(PipeSection section)
    {
        var set = new HashSet<Pipe>(section.Pipes);
        var boundaryConnectors = section.Pipes
            .SelectMany(p => ((Element)p).GetConnectors(c => c.Domain == Domain.DomainPiping))
            .Where(c => c.AllRefs.Cast<Connector>().All(r => !(r.Owner is Pipe pipe) || !set.Contains(pipe)))
            .ToList();
        if (boundaryConnectors.Count == 0)
            return null;

        var first = boundaryConnectors[0];
        var last = boundaryConnectors.Count > 1 ? boundaryConnectors[boundaryConnectors.Count - 1] : first;
        return new PipeSectionInfo
        {
            Representative = section.LongestPipe,
            Pipes = section.Pipes,
            StartPoint = first.Origin,
            StartElevation = first.Origin.Z,
            EndPoint = last.Origin,
            EndElevation = last.Origin.Z,
            StartNode = NodeKeyOf(first, set),
            EndNode = NodeKeyOf(last, set),
        };
    }

    /// <summary>Ключ узла сети: внешний элемент границы (фитинг) или сам соединитель.</summary>
    private static string NodeKeyOf(Connector boundaryConnector, HashSet<Pipe> sectionPipes)
    {
        var external = boundaryConnector.AllRefs.Cast<Connector>()
            .FirstOrDefault(r => !(r.Owner is Pipe pipe) || !sectionPipes.Contains(pipe));
        return external?.Owner != null
            ? "el:" + Ids.GetValue(external.Owner.Id)
            : "conn:" + boundaryConnector.Id;
    }

    /// <summary>
    /// Группирует трубы в участки (прямые прогоны между фитингами/оборудованием)
    /// и возвращает самую длинную трубу каждого участка.
    /// </summary>
    public static List<Pipe> BuildPipeSections(List<Pipe> pipes, double minSectionLength)
    {
        var remaining = new HashSet<Pipe>(pipes);
        var result = new List<Pipe>();
        while (remaining.Any())
        {
            var section = new PipeSection(remaining.First(), remaining);
            if (section.SectionLength > minSectionLength && section.LongestPipe != null)
                result.Add(section.LongestPipe);
        }
        return result;
    }

    private class PipeSection
    {
        public Pipe LongestPipe { get; private set; }
        public double SectionLength { get; private set; }
        public List<Pipe> Pipes { get; } = new List<Pipe>();
        private readonly HashSet<Pipe> _pool;

        public PipeSection(Pipe start, HashSet<Pipe> pool)
        {
            _pool = pool;
            Add(start);
            var connectors = ((Element)start).GetConnectors(c => c.Domain == Domain.DomainPiping);
            if (connectors.Count == 2)
            {
                Walk(start, connectors[0]);
                Walk(start, connectors[1]);
            }
        }

        private void Add(Element element)
        {
            if (!(element is Pipe pipe))
                return;
            var length = pipe.GetLengthOfElement();
            SectionLength += length;
            if (LongestPipe == null || LongestPipe.GetLengthOfElement() < length)
                LongestPipe = pipe;
            Pipes.Add(pipe);
            _pool.Remove(pipe);
        }

        private void Walk(Element fromElement, Connector throughConnector)
        {
            var refs = throughConnector.AllRefs.Cast<Connector>()
                .Where(c => c.Domain == Domain.DomainPiping && c.IsConnected
                    && c.Owner.Id != fromElement.Id)
                .ToList();
            if (refs.Count != 1)
                return;

            var incoming = refs[0];
            var element = incoming.Owner;
            if (element is Pipe pipe && !_pool.Contains(pipe))
                return;

            Add(element);

            var onward = element.GetConnectors(c =>
                c.Domain == Domain.DomainPiping && c.IsConnected && c.Id != incoming.Id).ToList();
            if (onward.Count != 1)
                return;

            var outConnector = onward[0];
            var outElement = outConnector.Owner;
            if (outElement is Pipe outPipe && outPipe.Id != element.Id && !_pool.Contains(outPipe))
                return; // трупа уже обработана — тупик

            Walk(outElement, outConnector);
        }
    }

    #endregion

    #region Прогоны (объединение смежных однородных участков)

    /// <summary>Ключ сечения воздуховода (диаметр круглого, ширина×высота прочих).</summary>
    private static string DuctKey(Duct duct)
    {
        var connector = duct.GetConnectors().FirstOrDefault();
        if (connector == null)
            return "?" + Ids.GetValue(duct.Id).ToString(CultureInfo.InvariantCulture);
        switch (connector.Shape)
        {
            case ConnectorProfileType.Round:
                return "R" + Math.Round(connector.Radius * 2.0, 4).ToString(CultureInfo.InvariantCulture);
            case ConnectorProfileType.Rectangular:
                return "X" + Math.Round(connector.Width, 4).ToString(CultureInfo.InvariantCulture)
                    + "x" + Math.Round(connector.Height, 4).ToString(CultureInfo.InvariantCulture);
            default:
                return "O" + Math.Round(connector.Width, 4).ToString(CultureInfo.InvariantCulture)
                    + "x" + Math.Round(connector.Height, 4).ToString(CultureInfo.InvariantCulture);
        }
    }

    private static string DuctKey(DuctChain chain) =>
        chain.Segments[0].Element is Duct duct ? DuctKey(duct) : "?";

    /// <summary>
    /// Один прогон = одна марка: объединяет цепочки, подключённые к общим
    /// фитингам с тем же сечением. Смена сечения (переход) не объединяется —
    /// с обеих сторон перехода остаётся по марке.
    /// </summary>
    public static List<DuctChain> PickDuctRuns(List<DuctChain> chains)
    {
        if (chains.Count <= 1)
            return chains;

        var uf = new UnionFind(chains.Count);
        var nodeOwner = new Dictionary<string, int>();
        for (var i = 0; i < chains.Count; i++)
        {
            var key = DuctKey(chains[i]);
            foreach (var node in GetChainBoundaries(chains[i]).Select(b => b.Node))
            {
                if (nodeOwner.TryGetValue(node, out var j))
                {
                    if (DuctKey(chains[j]) == key)
                        uf.Union(i, j);
                }
                else
                {
                    nodeOwner[node] = i;
                }
            }
        }

        var runs = new Dictionary<int, DuctChain>();
        for (var i = 0; i < chains.Count; i++)
        {
            var root = uf.Find(i);
            if (!runs.ContainsKey(root))
                runs[root] = chains[i];
        }
        return runs.Values.ToList();
    }

    /// <summary>
    /// Одна марка на прогон постоянного диаметра: объединяет трубы,
    /// подключённые к общим фитингам с тем же диаметром.
    /// </summary>
    public static List<Pipe> PickPipeRuns(List<Pipe> pipes, double minLength)
    {
        if (pipes.Count <= 1)
            return pipes;

        var uf = new UnionFind(pipes.Count);
        foreach (var group in FittingGroups(pipes.Cast<Element>(), false))
        {
            foreach (var sameDiameter in group.GroupBy(k => new { Diameter = Math.Round(pipes[k].Diameter, 4),
                Type = pipes[k].GetTypeId(), System = pipes[k].MEPSystem?.Id, Elevation = Math.Round(PipeAxisZ(pipes[k]) / 0.032) }))
            {
                var first = sameDiameter.First();
                foreach (var other in sameDiameter.Skip(1))
                    uf.Union(first, other);
            }
        }

        var components = new Dictionary<int, List<int>>();
        for (var i = 0; i < pipes.Count; i++)
        {
            var root = uf.Find(i);
            if (!components.TryGetValue(root, out var list))
                components[root] = list = new List<int>();
            list.Add(i);
        }

        var result = new List<Pipe>();
        foreach (var list in components.Values)
        {
            var representative = list.Select(i => pipes[i]).OrderByDescending(p => p.GetLengthOfElement()).First();
            result.Add(representative);
        }
        return result;
    }

    /// <summary>
    /// Одна высотная отметка на горизонтальный прогон одного уровня:
    /// объединяет горизонтальные цепочки, подключённые к общим фитингам
    /// с той же оцевой отметкой (допуск ~10 мм).
    /// </summary>
    public static List<DuctChain> PickHorizontalChainsByElevation(List<DuctChain> chains, double tolerance)
    {
        var horizontal = chains.Where(c => c.Segments.All(IsHorizontal)).ToList();
        if (horizontal.Count <= 1)
            return horizontal;

        var uf = new UnionFind(horizontal.Count);
        var nodeOwner = new Dictionary<string, int>();
        for (var i = 0; i < horizontal.Count; i++)
        {
            var boundaries = GetChainBoundaries(horizontal[i]);
            if (boundaries.Count == 0)
                continue;
            var elevation = boundaries.Average(b => b.AxisElevation);
            foreach (var node in boundaries.Select(b => b.Node))
            {
                if (nodeOwner.TryGetValue(node, out var j))
                {
                    var other = GetChainBoundaries(horizontal[j]);
                    if (other.Count > 0 && Math.Abs(other.Average(b => b.AxisElevation) - elevation) <= tolerance)
                        uf.Union(i, j);
                }
                else
                {
                    nodeOwner[node] = i;
                }
            }
        }

        var runs = new Dictionary<int, DuctChain>();
        for (var i = 0; i < horizontal.Count; i++)
        {
            var root = uf.Find(i);
            if (!runs.ContainsKey(root))
                runs[root] = horizontal[i];
        }
        return runs.Values.ToList();
    }

    /// <summary>
    /// Одна высотная отметка на горизонтальный прогон труб одного уровня.
    /// </summary>
    public static List<Pipe> PickHorizontalPipesByElevation(List<Pipe> pipes, double tolerance)
    {
        var horizontal = pipes.Where(IsHorizontalPipe).ToList();
        if (horizontal.Count <= 1)
            return horizontal;

        var uf = new UnionFind(horizontal.Count);
        foreach (var group in FittingGroups(horizontal.Cast<Element>()))
        {
            foreach (var sameLevel in group
                .GroupBy(k => Math.Round(PipeAxisZ(horizontal[k]) / tolerance).ToString(CultureInfo.InvariantCulture)))
            {
                var first = sameLevel.First();
                foreach (var other in sameLevel.Skip(1))
                    uf.Union(first, other);
            }
        }

        var runs = new Dictionary<int, Pipe>();
        for (var i = 0; i < horizontal.Count; i++)
        {
            var root = uf.Find(i);
            if (!runs.ContainsKey(root))
                runs[root] = horizontal[i];
        }
        return runs.Values.ToList();
    }

    private static bool IsHorizontalPipe(Pipe pipe) =>
        pipe.Location is LocationCurve lc && lc.Curve is Line line && Math.Abs(line.Direction.Z) <= 0.01;

    private static bool IsHorizontal(DuctSegment segment) =>
        segment.CenterLine is Line line && Math.Abs(line.Direction.Z) <= 0.01;

    private static double PipeAxisZ(Pipe pipe) =>
        ((LocationCurve)pipe.Location).Curve.GetEndPoint(0).Z;

    public static List<MEPCurve> PickLevelRuns(List<MEPCurve> curves, Func<MEPCurve, double> level, double tolerance)
    {
        var uf = new UnionFind(curves.Count);
        foreach (var group in FittingGroups(curves.Cast<Element>()))
            for (var i = 0; i < group.Count; i++)
                for (var j = i + 1; j < group.Count; j++)
                {
                    var a = group[i]; var b = group[j];
                    if (SameSystem(curves[a].MEPSystem?.Id, curves[b].MEPSystem?.Id) && Math.Abs(level(curves[a]) - level(curves[b])) <= tolerance)
                        uf.Union(a, b);
                }
        return Enumerable.Range(0, curves.Count).GroupBy(uf.Find)
            .Select(group => group.Select(i => curves[i]).OrderByDescending(curve => curve.GetLengthOfElement()).First()).ToList();
    }

    /// <summary>Группы индексов элементов, подключённых к общим фитингам.</summary>
    private static List<List<int>> FittingGroups(IEnumerable<Element> elements, bool includeBranches = true)
    {
        var list = elements.ToList();
        var fittingElements = new Dictionary<ElementId, List<int>>();
        var indices = list.Select((element, index) => new { element.Id, index }).ToDictionary(item => item.Id, item => item.index);
        var direct = new List<List<int>>();
        for (var i = 0; i < list.Count; i++)
        {
            foreach (var connector in list[i].GetConnectors())
            {
                foreach (Connector referenced in connector.AllRefs)
                {
                    if (referenced.Owner.Id != list[i].Id && indices.TryGetValue(referenced.Owner.Id, out var index))
                        direct.Add(new List<int> { i, index });
                    if (referenced.Owner is FamilyInstance fitting && fitting.Category != null &&
                        (Ids.GetValue(fitting.Category.Id) == (long)(int)BuiltInCategory.OST_PipeFitting ||
                         Ids.GetValue(fitting.Category.Id) == (long)(int)BuiltInCategory.OST_DuctFitting) &&
                        (includeBranches || fitting.GetConnectors().Count() == 2))
                    {
                        if (!fittingElements.TryGetValue(fitting.Id, out var group))
                            fittingElements[fitting.Id] = group = new List<int>();
                        if (!group.Contains(i)) group.Add(i);
                    }
                }
            }
        }
        return fittingElements.Values.Concat(direct).ToList();
    }

    /// <summary>Система непересекающихся множеств для объединения прогонов.</summary>
    internal sealed class UnionFind
    {
        private readonly int[] _parent;

        public UnionFind(int count)
        {
            _parent = new int[count];
            for (var i = 0; i < count; i++)
                _parent[i] = i;
        }

        public int Find(int x)
        {
            while (_parent[x] != x)
            {
                _parent[x] = _parent[_parent[x]];
                x = _parent[x];
            }
            return x;
        }

        public void Union(int a, int b) => _parent[Find(a)] = Find(b);
    }

    #endregion
}
