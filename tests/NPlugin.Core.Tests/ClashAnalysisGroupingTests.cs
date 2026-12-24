using System;
using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.ClashAnalysis;
using NPlugin.Core.Coordination;
using Xunit;

namespace NPlugin.Core.Tests;

public class ClashAnalysisGroupingTests
{
    [Fact]
    public void FiveConflictsOfOneDuct_FormOneDependencyGroup()
    {
        var duct = ClashAnalysisRuleTests.Element("duct", "Воздуховоды", "ОВ");
        var obstacles = new[]
        {
            ClashAnalysisRuleTests.Element("beam1", "Балки", "КР"),
            ClashAnalysisRuleTests.Element("beam2", "Балки", "КР"),
            ClashAnalysisRuleTests.Element("beam3", "Балки", "КР"),
            ClashAnalysisRuleTests.Element("pipe1", "Трубы", "ВК"),
            ClashAnalysisRuleTests.Element("pipe2", "Трубы", "ВК"),
        };
        var results = obstacles.Select((obstacle, index) => Result("R" + index, duct, obstacle, index * 1000)).ToList();

        var groups = new AnalyticalGroupBuilder().Build(results, new SpatialGroupingOptions { UseDbscan = false });

        var group = Assert.Single(groups);
        Assert.Equal(5, group.ResultIds.Count);
        Assert.All(results, result => Assert.Equal(group.GroupId, result.AnalyticalGroupId));
        Assert.All(results, result => Assert.Equal(4, result.Record.ConnectedClashCount));
    }

    [Fact]
    public void SamePairSamePoint_IsDuplicateReportButDistinctPointsRemainSeparate()
    {
        var a = ClashAnalysisRuleTests.Element("a", "Воздуховоды", "ОВ");
        var b = ClashAnalysisRuleTests.Element("b", "Балки", "КР");
        var first = Result("R1", a, b, 0);
        var duplicate = Result("R2", b, a, 0);
        var distinct = Result("R3", a, b, 100);

        var groups = new AnalyticalGroupBuilder().Build(new[] { first, duplicate, distinct }, new SpatialGroupingOptions { UseDbscan = false });

        Assert.Equal(2, groups.Count);
        Assert.True(duplicate.Record.IsDuplicateReport);
        Assert.Equal("R1", duplicate.DuplicateOfResultId);
        Assert.False(first.Record.IsDuplicateReport);
        Assert.False(distinct.Record.IsDuplicateReport);
        Assert.Equal(2, groups.Single(group => group.ResultIds.Contains("R1")).ResultIds.Count);
    }

    [Fact]
    public void Dbscan_DoesNotMergeNearbyDifferentCategoryPairs()
    {
        var first = Result("R1", ClashAnalysisRuleTests.Element("a1", "Воздуховоды", "ОВ"), ClashAnalysisRuleTests.Element("b1", "Балки", "КР"), 0);
        var second = Result("R2", ClashAnalysisRuleTests.Element("a2", "Трубы", "ВК"), ClashAnalysisRuleTests.Element("b2", "Балки", "КР"), 10);

        var groups = new AnalyticalGroupBuilder().Build(new[] { first, second }, new SpatialGroupingOptions { UseDbscan = true, EpsMillimeters = 100, MinPoints = 2 });

        Assert.Equal(2, groups.Count);
    }

    [Fact]
    public void IdentityMatcher_SwappedSidesMatchButAmbiguousPointsDoNot()
    {
        var previous = Source("old", "T", "a", "b", 0);
        var swapped = Source("new", "T", "b", "a", 0.0005);
        var match = ClashIdentityMatcher.Match(previous, new[] { swapped });

        Assert.Equal("new", match.Current.ResultId);
        Assert.False(match.IsAmbiguous);

        var ambiguous = ClashIdentityMatcher.Match(previous, new[] { swapped, Source("new2", "T", "a", "b", 0.0008) });
        Assert.True(ambiguous.IsAmbiguous);
        Assert.Null(ambiguous.Current);
    }

    private static AnalyticalResult Result(string id, ClashElementAnalysis a, ClashElementAnalysis b, double x)
    {
        var source = Source(id, "T", a.Identity.UniqueId, b.Identity.UniqueId, x / 1000);
        return new AnalyticalResult
        {
            ResultId = id,
            Record = new ClashRecord
            {
                Source = source,
                ElementA = a,
                ElementB = b,
                PointMillimeters = new ClashPointMillimeters { X = x },
            },
        };
    }

    private static ClashResultRecord Source(string id, string test, string a, string b, double x)
    {
        return new ClashResultRecord
        {
            ResultId = id,
            TestId = test,
            Kind = ClashKind.Hard,
            ElementA = new ClashElementIdentity { ModelId = a == "a" ? "M1" : "M2", UniqueId = a },
            ElementB = new ClashElementIdentity { ModelId = b == "a" ? "M1" : "M2", UniqueId = b },
            Point = new ClashPointMeters { X = x },
        };
    }
}
