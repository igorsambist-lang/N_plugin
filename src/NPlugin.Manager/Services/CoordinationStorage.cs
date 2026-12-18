using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NPlugin.Core.Coordination;

namespace NPlugin.Manager.Services;

internal static class CoordinationStorage
{
    internal static string DefaultWorkingNwf(CoordinationTask task) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(task.ReportsRoot)), "Working-" + task.TaskId + ".nwf");

    internal static string ServiceRoot(CoordinationTask task)
    {
        var nwf = string.IsNullOrWhiteSpace(task.WorkingNwfPath) ? DefaultWorkingNwf(task) : task.WorkingNwfPath;
        return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(nwf)), "NPlugin");
    }

    internal static List<ClashRunSnapshot> ReadHistory(CoordinationTask task) =>
        new[] { ServiceRoot(task), Path.GetFullPath(task.ReportsRoot) }
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .SelectMany(root => new RunHistoryStore(root).RebuildIndex(task.ProjectId))
            .Where(run => run.TaskId == task.TaskId)
            .GroupBy(run => run.RunId, StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderByDescending(run => run.StartedAtUtc).ToList();
}
