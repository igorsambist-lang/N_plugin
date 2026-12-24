using System;
using System.Collections.Generic;
using System.Linq;

namespace NPlugin.Core.ClashAnalysis;

public sealed class GeometrySnapshotIndex
{
    private readonly Dictionary<string, List<AnalysisGeometryElement>> _byStableKey;
    private readonly Dictionary<string, List<AnalysisGeometryElement>> _byItemGuid;

    public GeometrySnapshotIndex(AnalysisGeometrySnapshot snapshot)
    {
        Snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        if (Snapshot.SchemaVersion != "1.0" || Snapshot.Units != "mm" || string.IsNullOrWhiteSpace(Snapshot.CoordinateFrameId))
            throw new InvalidOperationException("Неподдерживаемая версия или единицы снимка геометрии.");
        _byStableKey = Snapshot.Elements.GroupBy(item => item.StableKey ?? "", StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
        _byItemGuid = Snapshot.Elements.Where(item => !string.IsNullOrWhiteSpace(item.Identity?.StableItemGuid) && item.Identity.StableItemGuid != Guid.Empty.ToString())
            .GroupBy(item => item.Identity.ModelId + "|" + item.Identity.StableItemGuid, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
    }

    public AnalysisGeometrySnapshot Snapshot { get; }

    public AnalysisGeometryElement Find(ClashElementAnalysis element)
    {
        if (element == null) return null;
        if (_byStableKey.TryGetValue(element.StableKey(), out var exact) && exact.Count == 1) return exact[0];
        if (element.Identity != null && !string.IsNullOrWhiteSpace(element.Identity.StableItemGuid) &&
            _byItemGuid.TryGetValue(element.Identity.ModelId + "|" + element.Identity.StableItemGuid, out var fallback) && fallback.Count == 1) return fallback[0];
        return null;
    }

    public SpatialGeometryIndex BuildSpatialIndex(double cellSizeMillimeters = 2000) => new SpatialGeometryIndex(Snapshot.Elements, cellSizeMillimeters);
}

public sealed class SpatialGeometryIndex
{
    private readonly Dictionary<Cell, List<AnalysisGeometryElement>> _cells = new Dictionary<Cell, List<AnalysisGeometryElement>>();
    private readonly double _cellSize;

    public SpatialGeometryIndex(IEnumerable<AnalysisGeometryElement> elements, double cellSizeMillimeters)
    {
        if (cellSizeMillimeters <= 0 || double.IsNaN(cellSizeMillimeters) || double.IsInfinity(cellSizeMillimeters))
            throw new ArgumentOutOfRangeException(nameof(cellSizeMillimeters));
        _cellSize = cellSizeMillimeters;
        foreach (var element in elements ?? Enumerable.Empty<AnalysisGeometryElement>())
        {
            if (element?.Bounds?.IsValid() != true) continue;
            foreach (var cell in Cells(element.Bounds))
            {
                if (!_cells.TryGetValue(cell, out var list)) _cells[cell] = list = new List<AnalysisGeometryElement>();
                list.Add(element);
            }
        }
    }

    public List<AnalysisGeometryElement> Query(GeometryBoundingBox bounds)
    {
        if (bounds?.IsValid() != true) return new List<AnalysisGeometryElement>();
        var result = new HashSet<AnalysisGeometryElement>();
        foreach (var cell in Cells(bounds))
            if (_cells.TryGetValue(cell, out var candidates))
                foreach (var candidate in candidates)
                    if (candidate.Bounds.Intersects(bounds)) result.Add(candidate);
        return result.OrderBy(item => item.StableKey, StringComparer.Ordinal).ToList();
    }

    private IEnumerable<Cell> Cells(GeometryBoundingBox bounds)
    {
        var min = Cell.For(bounds.Min, _cellSize);
        var max = Cell.For(bounds.Max, _cellSize);
        for (var x = min.X; x <= max.X; x++)
            for (var y = min.Y; y <= max.Y; y++)
                for (var z = min.Z; z <= max.Z; z++) yield return new Cell(x, y, z);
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
}
