using System;
using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.Coordination;
using Xunit;

namespace NPlugin.Core.Tests;

public class ClashMatrixGeneratorTests
{
    [Fact]
    public void Generate_ThreeRowsProducesNineTestsInRequiredOrder()
    {
        var task = TaskWithRows("A", "B", "C");

        var tests = ClashMatrixGenerator.Generate(task);

        Assert.Equal(9, tests.Count);
        Assert.Equal(new[]
        {
            "A_A_Double", "A_A", "A_B", "A_C", "B_B_Double", "B_B", "B_C", "C_C_Double", "C_C",
        }, tests.Select(test => test.DisplayName));
        Assert.Equal(3, tests.Count(test => test.Kind == ClashKind.Duplicates));
        Assert.Equal(6, tests.Count(test => test.Kind == ClashKind.Hard));
    }

    [Fact]
    public void Generate_FrozenAndExcludedTestsAreNotRunOrDuplicated()
    {
        var task = TaskWithRows("A", "B", "C");
        ClashMatrixGenerator.Generate(task);
        task.Tests.Single(test => test.DisplayName == "A_A").State = ClashPlanState.Frozen;
        var excluded = task.Tests.Single(test => test.DisplayName == "A_B");
        task.ExcludedRuleKeys.Add(excluded.RuleKey);
        var stableId = task.Tests.Single(test => test.DisplayName == "A_C").TestId;
        task.Tests.Single(test => test.DisplayName == "A_C").ManualName = "Пользовательское имя";

        var regenerated = ClashMatrixGenerator.Generate(task);

        Assert.Equal(8, regenerated.Count);
        Assert.Equal(7, regenerated.Count(test => test.State != ClashPlanState.Frozen));
        Assert.Single(regenerated, test => test.State == ClashPlanState.Frozen);
        Assert.Equal(stableId, regenerated.Single(test => test.ManualName == "Пользовательское имя").TestId);
        Assert.Equal("Пользовательское имя", regenerated.Single(test => test.TestId == stableId).DisplayName);
    }

    [Fact]
    public void Generate_FiveDetailedRowsProduceTwentyTestsWithoutMirrorPairs()
    {
        var task = TaskWithRows("A1", "A2", "B1", "B2", "B3");
        task.MatrixMode = MatrixMode.ModelCategory;

        var tests = ClashMatrixGenerator.Generate(task);

        Assert.Equal(20, tests.Count);
        Assert.Equal(5, tests.Count(test => test.Kind == ClashKind.Duplicates));
        Assert.Equal(15, tests.Count(test => test.Kind == ClashKind.Hard));
        Assert.All(tests, test => Assert.Equal(
            ClashMatrixGenerator.RuleKey(test.LeftRowId, test.RightRowId, test.RuleId),
            ClashMatrixGenerator.RuleKey(test.RightRowId, test.LeftRowId, test.RuleId)));
    }

    [Fact]
    public void Generate_RecordsCompositionAndToleranceHistory()
    {
        var task = TaskWithRows("A", "B");
        ClashMatrixGenerator.Generate(task);
        var test = task.Tests.Single(item => item.DisplayName == "A_B");
        var id = test.TestId;
        task.Cells.Add(new MatrixCell
        {
            LeftRowId = test.LeftRowId,
            RightRowId = test.RightRowId,
            Rules = new List<MatrixRule>
            {
                new MatrixRule { RuleId = "hard", Kind = ClashKind.Clearance, Tolerance = LinearTolerance.FromMillimeters(20) },
            },
        });

        var updated = ClashMatrixGenerator.Generate(task).Single(item => item.RuleKey == test.RuleKey);

        Assert.Equal(id, updated.TestId);
        Assert.Equal(ClashKind.Clearance, updated.Kind);
        Assert.Equal(20, updated.Tolerance.ToMillimeters());
        Assert.Single(updated.History);
        Assert.Equal(0.00002, updated.History[0].OldToleranceMeters.Value, 12);
        Assert.Equal(0.02, updated.History[0].NewToleranceMeters.Value, 12);
    }

    [Fact]
    public void Generate_RequiresExplicitToleranceChoice()
    {
        var task = TaskWithRows("A", "B");
        task.ToleranceChoiceConfirmed = false;
        Assert.Throws<InvalidOperationException>(() => ClashMatrixGenerator.Generate(task));
    }

    [Theory]
    [InlineData("0,02", LengthUnit.Millimeters, 0.00002)]
    [InlineData("0.02", LengthUnit.Meters, 0.02)]
    [InlineData("20", LengthUnit.Millimeters, 0.02)]
    public void Tolerance_ParsesDecimalSeparatorAndPreservesUnits(string text, LengthUnit unit, double meters)
    {
        var tolerance = LinearTolerance.Parse(text, unit);
        Assert.Equal(meters, tolerance.ToMeters(), 12);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("abc")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    public void Tolerance_RejectsInvalidValues(string text)
    {
        Assert.ThrowsAny<Exception>(() => LinearTolerance.Parse(text, LengthUnit.Millimeters));
    }

    [Fact]
    public void Forecast_CountsKindsAndWarnsAboveLimit()
    {
        var task = TaskWithRows("A", "B", "C");
        task.TestLimit = 8;
        ClashMatrixGenerator.Generate(task);

        var forecast = ClashMatrixGenerator.Forecast(task);

        Assert.Equal(9, forecast.Total);
        Assert.Equal(9, forecast.Active);
        Assert.Single(forecast.Warnings);
    }

    [Fact]
    public void StatusMapping_UsesAutodeskValuesAndOpenDefinition()
    {
        Assert.Equal(NativeClashStatus.Reviewed, NativeClashStatusInfo.Parse("reviewed"));
        Assert.Equal(NativeClashStatus.Approved, NativeClashStatusInfo.Parse("Approved"));
        Assert.True(NativeClashStatusInfo.IsOpen(NativeClashStatus.New));
        Assert.True(NativeClashStatusInfo.IsOpen(NativeClashStatus.Active));
        Assert.True(NativeClashStatusInfo.IsOpen(NativeClashStatus.Reviewed));
        Assert.False(NativeClashStatusInfo.IsOpen(NativeClashStatus.Approved));
        Assert.False(NativeClashStatusInfo.IsOpen(NativeClashStatus.Resolved));
    }

    private static CoordinationTask TaskWithRows(params string[] names)
    {
        var task = new CoordinationTask
        {
            ToleranceChoiceConfirmed = true,
            ApprovedExportTemplateVersion = 1,
            ExportTemplateVersion = 1,
            NavisworksVersion = "2025",
        };
        task.Rows = names.Select((name, index) => new ClashSide
        {
            RowId = "row:" + name,
            ModelId = "model:" + name,
            DisplayName = name,
            Order = index,
        }).ToList();
        task.Models = task.Rows.Select(row => new CoordinationModel
        {
            ModelId = row.ModelId,
            DisplayName = row.DisplayName,
            Selected = true,
        }).ToList();
        return task;
    }
}
