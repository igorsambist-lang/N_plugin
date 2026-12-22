using System;
using System.Collections.Generic;
using System.Linq;

namespace NPlugin.Services.Documentation.Dimensions;

/// <summary>Spatial lookup for fixed view obstacles; exact existing intersection predicate is retained.</summary>
internal sealed class OutlineSpatialIndex
{
    private readonly double _cellSize;
    private readonly List<OutlineUV> _all;
    private readonly List<OutlineUV> _wide = new List<OutlineUV>();
    private readonly Dictionary<(long U, long V), List<OutlineUV>> _cells = new Dictionary<(long U, long V), List<OutlineUV>>();

    public OutlineSpatialIndex(IEnumerable<OutlineUV> outlines, double cellSize)
    {
        _cellSize = cellSize;
        _all = outlines.ToList();
        foreach (var outline in _all)
        {
            var bounds = Bounds(outline);
            if (IsWide(bounds)) { _wide.Add(outline); continue; }
            for (var u = bounds.MinU; u <= bounds.MaxU; u++)
            for (var v = bounds.MinV; v <= bounds.MaxV; v++)
            {
                var key = (u, v);
                if (!_cells.TryGetValue(key, out var items)) _cells[key] = items = new List<OutlineUV>();
                items.Add(outline);
            }
        }
    }

    public bool Intersects(OutlineUV query)
    {
        var bounds = Bounds(query);
        if (IsWide(bounds)) return _all.Any(outline => outline.Intersects(query));
        if (_wide.Any(outline => outline.Intersects(query))) return true;
        for (var u = bounds.MinU; u <= bounds.MaxU; u++)
        for (var v = bounds.MinV; v <= bounds.MaxV; v++)
            if (_cells.TryGetValue((u, v), out var items) && items.Any(outline => outline.Intersects(query))) return true;
        return false;
    }

    private (long MinU, long MinV, long MaxU, long MaxV) Bounds(OutlineUV box) =>
        ((long)Math.Floor(box.Min.U / _cellSize), (long)Math.Floor(box.Min.V / _cellSize),
         (long)Math.Floor(box.Max.U / _cellSize), (long)Math.Floor(box.Max.V / _cellSize));

    private static bool IsWide((long MinU, long MinV, long MaxU, long MaxV) bounds) =>
        (bounds.MaxU - (double)bounds.MinU + 1) * (bounds.MaxV - (double)bounds.MinV + 1) > 1024;
}
