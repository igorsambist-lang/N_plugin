using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.Coordination;
using Xunit;

namespace NPlugin.Core.Tests;

public class ClashGroupingTests
{
    [Fact]
    public void Preview_AutodeskAcceptanceExample()
    {
        var results = new[]
        {
            Result("1", NativeClashStatus.New, "ОВ"),
            Result("2", NativeClashStatus.New, "ОВ"),
            Result("3", NativeClashStatus.New, "ОВ"),
            Result("4", NativeClashStatus.Active, "ВК"),
            Result("5", NativeClashStatus.New, ""),
            Result("6", NativeClashStatus.Approved, "ОВ"),
        };

        var preview = ClashGroupPlanner.Preview(results, new List<ClashGroupRecord>(), Options());

        Assert.Equal(3, preview.Groups.Single(group => group.ResultIds.Count == 3).ResultIds.Count);
        Assert.Single(preview.Groups.Single(group => group.ResultIds.Contains("4")).ResultIds);
        Assert.Equal(1, preview.OtherCount);
        Assert.Equal(new[] { "6" }, preview.UntouchedResultIds);
        Assert.Equal(3, preview.Created);
    }

    [Fact]
    public void Preview_RepeatDoesNotCreateDuplicates()
    {
        var results = new[] { Result("1", NativeClashStatus.New, "ОВ"), Result("2", NativeClashStatus.New, "ОВ") };
        var first = ClashGroupPlanner.Preview(results, new List<ClashGroupRecord>(), Options());
        var existing = first.Groups.Select((group, index) => new ClashGroupRecord
        {
            GroupId = "G" + index,
            GroupKey = group.CompositeKey,
            DisplayName = group.DisplayName,
            TestId = "T",
            ResultIds = group.ResultIds,
        }).ToList();

        var second = ClashGroupPlanner.Preview(results, existing, Options());

        Assert.All(second.Groups, group => Assert.Equal(GroupAction.Unchanged, group.Action));
        Assert.Equal(0, second.Created);
    }

    [Fact]
    public void Preview_PreserveAppendAndSideChangeUseCompositeKey()
    {
        var result = Result("new", NativeClashStatus.New, "ОВ");
        var old = Result("old", NativeClashStatus.New, "ОВ");
        var first = ClashGroupPlanner.Preview(new[] { old }, new List<ClashGroupRecord>(), Options());
        var existing = new ClashGroupRecord
        {
            GroupId = "G1",
            GroupKey = first.Groups.Single().CompositeKey,
            ResultIds = new List<string> { "old" },
        };

        var preserve = ClashGroupPlanner.Preview(new[] { result }, new[] { existing }, Options());
        Assert.Equal(GroupAction.Create, preserve.Groups.Single().Action);

        var appendOptions = Options();
        appendOptions.AppendExistingGroups = true;
        var append = ClashGroupPlanner.Preview(new[] { result }, new[] { existing }, appendOptions);
        Assert.Equal(GroupAction.Append, append.Groups.Single().Action);
        Assert.Equal("G1", append.Groups.Single().TargetGroupId);

        var changedSide = Options();
        changedSide.PrioritySide = GroupingPrioritySide.SelectionB;
        result.GroupingValuesB["system"] = "ВК";
        var side = ClashGroupPlanner.Preview(new[] { result }, new[] { existing }, changedSide);
        Assert.NotEqual(existing.GroupKey, side.Groups.Single().CompositeKey);
        Assert.DoesNotContain("2026-12-15", side.Groups.Single().CompositeKey);
    }

    [Fact]
    public void Preview_DisablePreserveRequiresBackupAndDisablesAppend()
    {
        var result = Result("1", NativeClashStatus.New, "ОВ");
        var options = Options();
        var initial = ClashGroupPlanner.Preview(new[] { result }, new List<ClashGroupRecord>(), options);
        var existing = new ClashGroupRecord { GroupId = "G", GroupKey = initial.Groups.Single().CompositeKey, ResultIds = new List<string> { "old" } };
        options.PreserveExistingGroups = false;

        var preview = ClashGroupPlanner.Preview(new[] { result }, new[] { existing }, options);

        Assert.Equal(GroupAction.Replace, preview.Groups.Single().Action);
        Assert.True(preview.RequiresBackup);
        options.AppendExistingGroups = true;
        Assert.Throws<System.InvalidOperationException>(() => ClashGroupPlanner.Preview(new[] { result }, new[] { existing }, options));
    }

    [Fact]
    public void Preview_PreserveWithoutAppendCreatesBatchOnlyForNewMembers()
    {
        var old = Result("old", NativeClashStatus.New, "ОВ");
        var fresh = Result("new", NativeClashStatus.New, "ОВ");
        var initial = ClashGroupPlanner.Preview(new[] { old }, new List<ClashGroupRecord>(), Options());
        var existing = new ClashGroupRecord
        {
            GroupId = "G1", TestId = "T", GroupKey = initial.Groups.Single().CompositeKey,
            ResultIds = new List<string> { "old" },
        };

        var preview = ClashGroupPlanner.Preview(new[] { old, fresh }, new[] { existing }, Options());

        var unchanged = preview.Groups.Single(group => group.Action == GroupAction.Unchanged);
        var created = preview.Groups.Single(group => group.Action == GroupAction.Create);
        Assert.Equal(new[] { "old" }, unchanged.ResultIds);
        Assert.Equal(new[] { "new" }, created.ResultIds);
    }

    [Fact]
    public void Preview_PreserveDoesNotMoveExistingMembersWhenCriterionChanges()
    {
        var old = Result("old", NativeClashStatus.New, "ОВ");
        var fresh = Result("new", NativeClashStatus.New, "ОВ");
        var existing = new ClashGroupRecord { GroupId = "G1", TestId = "T", GroupKey = "old-criterion", ResultIds = new List<string> { "old" } };

        foreach (var append in new[] { false, true })
        {
            var options = Options();
            options.AppendExistingGroups = append;
            var preview = ClashGroupPlanner.Preview(new[] { old, fresh }, new[] { existing }, options);

            Assert.Contains("old", preview.UntouchedResultIds);
            Assert.DoesNotContain("old", preview.Groups.SelectMany(group => group.ResultIds));
            Assert.Equal("new", Assert.Single(preview.Groups).ResultIds.Single());
        }
    }

    [Fact]
    public void Preview_ReplaceTracksDeletedGroupsWhenCriterionChanges()
    {
        var old = Result("old", NativeClashStatus.New, "ОВ");
        var existing = new ClashGroupRecord { GroupId = "G1", TestId = "T", GroupKey = "old-criterion", ResultIds = new List<string> { "old" } };
        var options = Options();
        options.PreserveExistingGroups = false;

        var preview = ClashGroupPlanner.Preview(new[] { old }, new[] { existing }, options);

        Assert.Equal(GroupAction.Create, preview.Groups.Single().Action);
        Assert.Equal("G1", preview.DeletedGroupIds.Single());
        Assert.True(preview.RequiresBackup);
    }

    [Fact]
    public void Preview_ManualGroupMembersRemainUntouched()
    {
        var result = Result("1", NativeClashStatus.New, "ОВ");
        var existing = new ClashGroupRecord
        {
            GroupId = "manual",
            TestId = "T",
            IsManualLocked = true,
            ResultIds = new List<string> { "1" },
        };

        var preview = ClashGroupPlanner.Preview(new[] { result }, new[] { existing }, Options());

        Assert.Empty(preview.Groups);
        Assert.Equal(new[] { "1" }, preview.UntouchedResultIds);
        Assert.Equal(0, preview.Created);
    }

    [Fact]
    public void Proximity_ChainRespectsMaximumDiameter()
    {
        var results = new[] { Point("0", 0), Point("400", 0.4), Point("800", 0.8) };

        var groups = ProximityGroupPlanner.Build(results, 0.4, 0.5);

        Assert.Equal(2, groups.Count);
        Assert.Equal(new[] { "0", "400" }, groups[0].Select(result => result.ResultId));
        Assert.Equal(new[] { "800" }, groups[1].Select(result => result.ResultId));
    }

    private static ClashGroupingOptions Options()
    {
        return new ClashGroupingOptions
        {
            TestIds = new List<string> { "T" },
            Criteria = new List<GroupingCriterion> { new GroupingCriterion { CriterionId = "system", Kind = GroupingCriterionKind.System } },
            IncludeRunDateInName = true,
            RunDateText = "2026-12-15",
        };
    }

    private static ClashResultRecord Result(string id, NativeClashStatus status, string system)
    {
        var result = new ClashResultRecord { ResultId = id, TestId = "T", Status = status };
        if (system.Length > 0) result.GroupingValuesA["system"] = system;
        return result;
    }

    private static ClashResultRecord Point(string id, double x)
    {
        return new ClashResultRecord { ResultId = id, Point = new ClashPointMeters { X = x } };
    }
}
