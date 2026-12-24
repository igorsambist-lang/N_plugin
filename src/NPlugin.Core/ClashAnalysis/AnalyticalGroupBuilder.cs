using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace NPlugin.Core.ClashAnalysis;

public sealed class AnalyticalGroupBuilder : IGroupBuilder
{
    public List<AnalyticalGroup> Build(IList<AnalyticalResult> results, SpatialGroupingOptions options, CancellationToken cancellationToken = default)
    {
        if (results == null) throw new ArgumentNullException(nameof(results));
        options = options ?? new SpatialGroupingOptions();
        Validate(options);
        var ordered = results.OrderBy(item => item.ResultId, StringComparer.Ordinal).ToList();
        var indices = ordered.Select((item, index) => new { item, index }).ToDictionary(entry => entry.item, entry => entry.index);
        var union = new DisjointSet(ordered.Count);
        MarkDuplicates(ordered, options.DuplicatePointToleranceMillimeters, union, indices, cancellationToken);
        var elementOwners = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < ordered.Count; i++)
        {
            if (i % 100 == 0) cancellationToken.ThrowIfCancellationRequested();
            foreach (var key in ElementKeys(ordered[i]))
            {
                if (elementOwners.TryGetValue(key, out var owner))
                {
                    var samePair = ordered[owner].Record.CanonicalPairKey() == ordered[i].Record.CanonicalPairKey();
                    var duplicate = ordered[owner].Record.IsDuplicateReport || ordered[i].Record.IsDuplicateReport;
                    if (!samePair || duplicate) union.Union(owner, i);
                }
                else elementOwners.Add(key, i);
            }
        }

        if (options.UseDbscan)
        {
            foreach (var cluster in Dbscan(ordered, options, cancellationToken))
            {
                var clusterIndices = cluster.Select(item => indices[item]).ToList();
                var componentSize = clusterIndices.Select(index => union.Find(index)).Distinct().Sum(root => union.Size(root));
                if (componentSize > options.MaximumGroupSize) continue;
                for (var i = 1; i < clusterIndices.Count; i++) union.Union(clusterIndices[0], clusterIndices[i]);
            }
        }

        var components = ordered.Select((item, index) => new { item, index })
            .GroupBy(entry => union.Find(entry.index)).Select(group => group.Select(entry => entry.item).ToList())
            .OrderBy(group => group[0].ResultId, StringComparer.Ordinal).ToList();
        var groups = new List<AnalyticalGroup>();
        foreach (var component in components)
        {
            var ids = component.Select(item => item.ResultId).OrderBy(id => id, StringComparer.Ordinal).ToList();
            var duplicateCount = component.Count(item => item.Record.IsDuplicateReport);
            var group = new AnalyticalGroup
            {
                GroupId = StableGroupId(ids),
                DisplayName = DisplayName(component),
                Kind = component.Count == 1 ? "Single" : "DependencyGraph",
                ResultIds = ids,
                SourceGroupIds = component.Select(item => item.Record.Source.GroupId).Where(id => !string.IsNullOrWhiteSpace(id))
                    .Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToList(),
                RequiresManualSplit = component.Count > options.MaximumGroupSize,
            };
            if (component.Any(item => item.Record.IsDuplicateReport)) group.Reasons.Add("Повторные точечные записи связаны с первичной проблемой; исходные результаты сохранены.");
            if (component.Count > 1 && component.SelectMany(item => ElementKeys(item)).Distinct(StringComparer.Ordinal).Count() < component.Count + 1)
                group.Reasons.Add("Общий затронутый элемент/сегмент или совместимая пространственная DBSCAN-группа.");
            if (group.RequiresManualSplit) group.Reasons.Add("Размер превысил лимит профиля; совместные кандидаты запрещены до ручного разбиения.");
            if (duplicateCount > 0) group.Reasons.Add("DuplicateReport: " + duplicateCount + ".");
            foreach (var item in component)
            {
                item.AnalyticalGroupId = group.GroupId;
                item.Record.ConnectedClashCount = component.Count - 1;
            }
            groups.Add(group);
        }
        return groups.OrderBy(group => group.GroupId, StringComparer.Ordinal).ToList();
    }

    private static void MarkDuplicates(List<AnalyticalResult> results, double tolerance, DisjointSet union,
        IDictionary<AnalyticalResult, int> indices, CancellationToken cancellationToken)
    {
        foreach (var pairGroup in results.GroupBy(item => item.Record.CanonicalPairKey() + "|" + item.Record.Source.Kind))
        {
            var ordered = pairGroup.Where(item => item.Record.PointMillimeters != null)
                .OrderBy(item => item.Record.PointMillimeters.X).ThenBy(item => item.Record.PointMillimeters.Y)
                .ThenBy(item => item.Record.PointMillimeters.Z).ThenBy(item => item.ResultId, StringComparer.Ordinal).ToList();
            if (tolerance == 0)
            {
                var exact = new Dictionary<string, AnalyticalResult>(StringComparer.Ordinal);
                foreach (var candidate in ordered)
                {
                    var point = candidate.Record.PointMillimeters;
                    var key = point.X.ToString("R") + "|" + point.Y.ToString("R") + "|" + point.Z.ToString("R");
                    if (!exact.TryGetValue(key, out var match)) exact[key] = candidate;
                    else MarkDuplicate(candidate, match, union, indices);
                }
                continue;
            }
            var cells = new Dictionary<Cell, List<AnalyticalResult>>();
            foreach (var candidate in ordered)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var center = Cell.For(candidate.Record.PointMillimeters, tolerance);
                AnalyticalResult match = null;
                for (var x = -1; x <= 1 && match == null; x++)
                    for (var y = -1; y <= 1 && match == null; y++)
                        for (var z = -1; z <= 1 && match == null; z++)
                            if (cells.TryGetValue(new Cell(center.X + x, center.Y + y, center.Z + z), out var primary))
                                match = primary.FirstOrDefault(item => item.Record.PointMillimeters.DistanceTo(candidate.Record.PointMillimeters) <= tolerance);
                if (match != null) MarkDuplicate(candidate, match, union, indices);
                if (!cells.TryGetValue(center, out var list)) cells[center] = list = new List<AnalyticalResult>();
                list.Add(candidate);
            }
        }
    }

    private static void MarkDuplicate(AnalyticalResult candidate, AnalyticalResult match, DisjointSet union,
        IDictionary<AnalyticalResult, int> indices)
    {
        candidate.Record.IsDuplicateReport = true;
        candidate.DuplicateOfResultId = string.IsNullOrWhiteSpace(match.DuplicateOfResultId) ? match.ResultId : match.DuplicateOfResultId;
        union.Union(indices[match], indices[candidate]);
    }

    private static List<List<AnalyticalResult>> Dbscan(List<AnalyticalResult> results, SpatialGroupingOptions options, CancellationToken cancellationToken)
    {
        var indexed = results.Select((item, index) => new { item, index }).Where(entry => entry.item.Record.PointMillimeters != null).ToList();
        var cells = new Dictionary<Cell, List<int>>();
        foreach (var entry in indexed)
        {
            var cell = Cell.For(entry.item.Record.PointMillimeters, options.EpsMillimeters);
            if (!cells.TryGetValue(cell, out var list)) cells[cell] = list = new List<int>();
            list.Add(entry.index);
        }
        var visited = new HashSet<int>();
        var assigned = new HashSet<int>();
        var clusters = new List<List<AnalyticalResult>>();
        foreach (var entry in indexed)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!visited.Add(entry.index)) continue;
            var neighbors = Neighbors(entry.index, results, cells, options);
            if (neighbors.Count < options.MinPoints) continue;
            var cluster = new List<int> { entry.index };
            assigned.Add(entry.index);
            var queue = new Queue<int>(neighbors.Where(index => index != entry.index));
            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                if (visited.Add(current))
                {
                    var currentNeighbors = Neighbors(current, results, cells, options);
                    if (currentNeighbors.Count >= options.MinPoints)
                        foreach (var neighbor in currentNeighbors) queue.Enqueue(neighbor);
                }
                if (assigned.Add(current)) cluster.Add(current);
            }
            clusters.Add(cluster.Select(index => results[index]).ToList());
        }
        return clusters;
    }

    private static List<int> Neighbors(int index, List<AnalyticalResult> results, Dictionary<Cell, List<int>> cells,
        SpatialGroupingOptions options)
    {
        var point = results[index].Record.PointMillimeters;
        var center = Cell.For(point, options.EpsMillimeters);
        var result = new HashSet<int>();
        for (var x = -1; x <= 1; x++)
            for (var y = -1; y <= 1; y++)
                for (var z = -1; z <= 1; z++)
                {
                    if (!cells.TryGetValue(new Cell(center.X + x, center.Y + y, center.Z + z), out var candidates)) continue;
                    foreach (var candidate in candidates)
                        if (point.DistanceTo(results[candidate].Record.PointMillimeters) <= options.EpsMillimeters && Compatible(results[index], results[candidate]))
                            result.Add(candidate);
                }
        return result.OrderBy(value => value).ToList();
    }

    private static bool Compatible(AnalyticalResult left, AnalyticalResult right)
    {
        if (left.ResultId == right.ResultId) return true;
        if (left.Record.Source.Kind != right.Record.Source.Kind) return false;
        if (!SameKnown(left.Record.ElementA.Level, right.Record.ElementA.Level) || !SameKnown(left.Record.ElementB.Level, right.Record.ElementB.Level)) return false;
        if (!SameKnown(left.Record.ElementA.Zone, right.Record.ElementA.Zone) || !SameKnown(left.Record.ElementB.Zone, right.Record.ElementB.Zone)) return false;
        return CategoryPair(left) == CategoryPair(right);
    }

    private static bool SameKnown(string left, string right) => !string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right) && string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static string CategoryPair(AnalyticalResult result)
    {
        var left = result.Record.ElementA.Category ?? "";
        var right = result.Record.ElementB.Category ?? "";
        return string.CompareOrdinal(left, right) <= 0 ? left + "|" + right : right + "|" + left;
    }

    private static List<string> ElementKeys(AnalyticalResult result)
    {
        return new[] { result.Record.ElementA, result.Record.ElementB }.Where(element => element != null)
            .Select(element => element.StableKey()).Where(key => !string.IsNullOrWhiteSpace(key) && !key.StartsWith("unknown::", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal).ToList();
    }

    private static string StableGroupId(List<string> ids)
    {
        var bytes = Convert.FromBase64String(ClashAnalysisHash.Text(string.Join("\n", ids)));
        return "AG-" + BitConverter.ToString(bytes, 0, 12).Replace("-", "").ToLowerInvariant();
    }

    private static string DisplayName(List<AnalyticalResult> component)
    {
        var categories = component.SelectMany(item => new[] { item.Record.ElementA.Category, item.Record.ElementB.Category })
            .Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToList();
        return (categories.Count == 0 ? "Требует классификации" : string.Join(" / ", categories)) + " · результатов: " + component.Count;
    }

    private static void Validate(SpatialGroupingOptions options)
    {
        if (options.EpsMillimeters <= 0 || double.IsNaN(options.EpsMillimeters) || double.IsInfinity(options.EpsMillimeters))
            throw new ArgumentOutOfRangeException(nameof(options.EpsMillimeters));
        if (options.MinPoints < 1) throw new ArgumentOutOfRangeException(nameof(options.MinPoints));
        if (options.MaximumGroupSize < 1) throw new ArgumentOutOfRangeException(nameof(options.MaximumGroupSize));
        if (options.DuplicatePointToleranceMillimeters < 0) throw new ArgumentOutOfRangeException(nameof(options.DuplicatePointToleranceMillimeters));
    }

    private struct Cell : IEquatable<Cell>
    {
        public Cell(long x, long y, long z) { X = x; Y = y; Z = z; }
        public long X { get; }
        public long Y { get; }
        public long Z { get; }
        public static Cell For(ClashPointMillimeters point, double size) => new Cell((long)Math.Floor(point.X / size), (long)Math.Floor(point.Y / size), (long)Math.Floor(point.Z / size));
        public bool Equals(Cell other) => X == other.X && Y == other.Y && Z == other.Z;
        public override bool Equals(object obj) => obj is Cell other && Equals(other);
        public override int GetHashCode() => unchecked((X.GetHashCode() * 397 ^ Y.GetHashCode()) * 397 ^ Z.GetHashCode());
    }

    private sealed class DisjointSet
    {
        private readonly int[] _parent;
        private readonly int[] _size;
        public DisjointSet(int count)
        {
            _parent = Enumerable.Range(0, count).ToArray();
            _size = Enumerable.Repeat(1, count).ToArray();
        }
        public int Find(int value)
        {
            while (_parent[value] != value)
            {
                _parent[value] = _parent[_parent[value]];
                value = _parent[value];
            }
            return value;
        }
        public void Union(int left, int right)
        {
            left = Find(left); right = Find(right);
            if (left == right) return;
            if (_size[left] < _size[right]) { var temporary = left; left = right; right = temporary; }
            _parent[right] = left;
            _size[left] += _size[right];
        }
        public int Size(int value) => _size[Find(value)];
    }
}
