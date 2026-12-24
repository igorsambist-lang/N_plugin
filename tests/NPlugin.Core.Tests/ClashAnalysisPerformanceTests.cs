using System;
using System.Collections.Generic;
using System.Diagnostics;
using NPlugin.Core.ClashAnalysis;
using NPlugin.Core.Coordination;
using Xunit;
using Xunit.Abstractions;

namespace NPlugin.Core.Tests;

public class ClashAnalysisPerformanceTests
{
    private readonly ITestOutputHelper _output;
    public ClashAnalysisPerformanceTests(ITestOutputHelper output) { _output = output; }

    [Theory]
    [InlineData(1000)]
    [InlineData(10000)]
    [InlineData(50000)]
    public void SpatialGrouping_BenchmarkRecordsObservedTimeAndMemory(int count)
    {
        var results = new List<AnalyticalResult>(count);
        for (var i = 0; i < count; i++)
        {
            var a = ClashAnalysisRuleTests.Element("a" + i, "Воздуховоды", "ОВ");
            var b = ClashAnalysisRuleTests.Element("b" + i, "Балки", "КР");
            results.Add(new AnalyticalResult
            {
                ResultId = "R" + i.ToString("D6"),
                Record = new ClashRecord
                {
                    Source = new ClashResultRecord { ResultId = "R" + i, TestId = "T", Kind = ClashKind.Hard },
                    ElementA = a,
                    ElementB = b,
                    PointMillimeters = new ClashPointMillimeters { X = i * 10000.0 },
                },
            });
        }
        var before = GC.GetTotalMemory(true);
        var watch = Stopwatch.StartNew();

        var groups = new AnalyticalGroupBuilder().Build(results, new SpatialGroupingOptions { UseDbscan = true, EpsMillimeters = 1000, MinPoints = 2 });

        watch.Stop();
        var allocated = GC.GetTotalMemory(false) - before;
        Assert.Equal(count, groups.Count);
        _output.WriteLine($"clashes={count}; elapsedMs={watch.ElapsedMilliseconds}; managedBytes={allocated}; groups={groups.Count}; hardware=current-test-agent; no SLA asserted");
    }
}
