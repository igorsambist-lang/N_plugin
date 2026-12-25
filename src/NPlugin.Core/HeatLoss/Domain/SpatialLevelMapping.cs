using System;
using System.Collections.Generic;
using System.Linq;

namespace NPlugin.Core.HeatLoss.Domain;

public sealed class SpatialLevelOption
{
    public string Id { get; set; }
    public string Name { get; set; }
    public double ElevationM { get; set; }
    public string Label => string.IsNullOrEmpty(Id) ? Name : Name + " (" + ElevationM.ToString("0.000") + " м)";
    public override string ToString() => Label;
}

public sealed class SpatialLevelMapping
{
    public string HostLevelId { get; set; }
    public double SourceElevationM { get; set; }
    public double HostElevationM { get; set; }
}

public static class SpatialLevelMatcher
{
    public const double ToleranceM = 0.005;

    public static SpatialLevelOption Resolve(string sourceName, double sourceElevationM,
        IEnumerable<SpatialLevelOption> hostLevels, SpatialLevelMapping manual = null)
    {
        var levels = hostLevels.ToList();
        if (manual != null)
        {
            return levels.SingleOrDefault(level => level.Id == manual.HostLevelId
                && Math.Abs(level.ElevationM - manual.HostElevationM) <= ToleranceM
                && Math.Abs(sourceElevationM - manual.SourceElevationM) <= ToleranceM);
        }
        var candidates = levels.Where(level => Math.Abs(level.ElevationM - sourceElevationM) <= ToleranceM).ToList();
        if (candidates.Count == 1) return candidates[0];
        var named = candidates.Where(level => string.Equals(level.Name, sourceName, StringComparison.OrdinalIgnoreCase)).ToList();
        return named.Count == 1 ? named[0] : null;
    }
}
