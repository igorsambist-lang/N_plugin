using System;
using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.Coordination;
using Xunit;

namespace NPlugin.Core.Tests;

public class ClashMatrixGeneratorTests
{
    [Fact]
    public void ExcludedMatrixRow_IsOmittedAndRestoredWithOriginalTests()
    {
        var task = TaskWithRows("A", "B", "C");
        ClashMatrixGenerator.Generate(task);
        var row = task.Rows[0];
        var original = task.Tests.Where(test => test.LeftRowId == row.RowId || test.RightRowId == row.RowId).ToList();
        original[0].ManualName = "Ручное имя";
        task.ExcludedMatrixRowIds.Add(row.RowId);
        ClashMatrixGenerator.Generate(task);
        Assert.Equal(3, task.Rows.Count);
        Assert.DoesNotContain(task.Tests, test => test.LeftRowId == row.RowId || test.RightRowId == row.RowId);
        Assert.Equal(original.Count, task.SuppressedMatrixTests.Count);
        task = NPlugin.Core.Json.Deserialize<CoordinationTask>(NPlugin.Core.Json.Serialize(task));
        task.ExcludedMatrixRowIds.Remove(row.RowId);
        ClashMatrixGenerator.Generate(task);
        Assert.Equal(original.Select(test => test.TestId).OrderBy(id => id), task.Tests.Where(test => test.LeftRowId == row.RowId || test.RightRowId == row.RowId).Select(test => test.TestId).OrderBy(id => id));
        Assert.Contains(task.Tests, test => test.ManualName == "Ручное имя");
        Assert.Empty(task.SuppressedMatrixTests);
    }

    [Fact]
    public void ValidateBeforeRun_RequiresSectionsAndAnUpdatedPlan()
    {
        var task = TaskWithRows("A", "B");
        task.Models = new List<CoordinationModel>
        {
            new CoordinationModel { ModelId = "A", DisplayName = "Корпус" },
            new CoordinationModel { ModelId = "B", DisplayName = "Сети", SectionCode = "ОВ" },
            new CoordinationModel { ModelId = "C", DisplayName = "Не выбрана", Selected = false },
        };

        Assert.Equal("Укажите раздел на шаге «Версия и модели» для: Корпус.", ClashMatrixGenerator.MissingModelSections(task.Models));
        task.Models[0].SectionCode = "АР";
        task.Rows = ClashMatrixGenerator.CreateDefaultRows(task.Models);
        ClashMatrixGenerator.Generate(task);
        task.Models[0].SectionCode = "КР";
        Assert.Contains("Состав моделей или разделов изменился. Обновите план на шаге «Матрица».", ClashMatrixGenerator.ValidateBeforeRun(task));

        task.Rows = ClashMatrixGenerator.CreateDefaultRows(task.Models);
        ClashMatrixGenerator.Generate(task);
        Assert.DoesNotContain("Состав моделей или разделов изменился. Обновите план на шаге «Матрица».", ClashMatrixGenerator.ValidateBeforeRun(task));
    }

    [Fact]
    public void CreateDefaultRows_TwoViewsHaveDistinctRowsAndBothRemainInMergedSection()
    {
        var models = new[]
        {
            new CoordinationModel { ModelId = "A", RepresentationId = "A-1", SectionCode = "ОВ" },
            new CoordinationModel { ModelId = "A", RepresentationId = "A-2", SectionCode = "ов" },
        };

        var separate = ClashMatrixGenerator.CreateDefaultRows(models);
        Assert.Equal(2, separate.Select(side => side.RowId).Distinct().Count());
        var merged = Assert.Single(ClashMatrixGenerator.CreateDefaultRows(models, true));
        Assert.Equal(new[] { "A-1", "A-2" }, merged.MergedModelIds);
    }

    [Fact]
    public void RefreshModelSideNames_UpdatesLegacyLabelsAndKeepsTestIdentityAndManualName()
    {
        var task = TaskWithRows("A", "B");
        task.Models = new List<CoordinationModel>
        {
            new CoordinationModel { ModelId = "A", DisplayName = "Navisworks", SectionCode = "АР" },
            new CoordinationModel { ModelId = "B", DisplayName = "Navisworks", SectionCode = "ОВ" },
        };
        task.Rows = ClashMatrixGenerator.CreateDefaultRows(task.Models);
        var tests = ClashMatrixGenerator.Generate(task);
        var cross = tests.Single(test => test.LeftRowId != test.RightRowId);
        var frozen = tests.Single(test => test.LeftRowId == "model:A" && test.Kind == ClashKind.Hard && test != cross);
        var identities = tests.Select(test => test.TestId).ToArray();
        cross.ManualName = "Согласованное имя";
        frozen.State = ClashPlanState.Frozen;

        task.Models[0].DisplayName = "Donskaya_PD_AR";
        task.Models[1].DisplayName = "Донская_ВО_ОВиК_R26";
        ClashMatrixGenerator.RefreshModelSideNames(task, ClashMatrixGenerator.CreateDefaultRows(task.Models));

        Assert.Equal(identities, task.Tests.Select(test => test.TestId));
        Assert.Equal("Donskaya_PD_AR", task.Rows.Single(row => row.ModelId == "A").DisplayName);
        Assert.Equal("Donskaya_PD_AR_Donskaya_PD_AR", frozen.DisplayName);
        Assert.Equal(ClashPlanState.Frozen, frozen.State);
        Assert.Equal("Согласованное имя", cross.DisplayName);
    }

    [Fact]
    public void RulesForCell_InheritedHardFollowsDefaultAndExplicitToleranceIsPreserved()
    {
        var task = TaskWithRows("A", "B");
        var a = task.Rows[0].RowId;
        var b = task.Rows[1].RowId;
        task.Cells.Add(new MatrixCell
        {
            LeftRowId = a,
            RightRowId = b,
            Rules = new List<MatrixRule>
            {
                new MatrixRule { RuleId = "hard", Kind = ClashKind.Hard, UseDefaultHardTolerance = true },
                new MatrixRule { RuleId = "clearance", Kind = ClashKind.Clearance, Tolerance = LinearTolerance.FromMillimeters(50) },
            },
        });
        task.DefaultHardTolerance = LinearTolerance.FromMillimeters(20);

        var rules = ClashMatrixGenerator.RulesForCell(task, b, a);
        Assert.Equal(20, rules.Single(rule => rule.Kind == ClashKind.Hard).Tolerance.ToMillimeters());
        Assert.Equal(50, rules.Single(rule => rule.Kind == ClashKind.Clearance).Tolerance.ToMillimeters());
    }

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
    public void ApplyNames_UsesSectionsWhenEnabledAndKeepsManualNames()
    {
        var task = TaskWithRows("Architecture", "Ventilation");
        task.Rows[0].SectionCode = "АР";
        task.Rows[1].SectionCode = "ОВ";
        var tests = ClashMatrixGenerator.Generate(task);
        var crossing = tests.Single(test => test.LeftRowId != test.RightRowId);
        var id = crossing.TestId;
        task.NameSettings.UseSectionNames = true;
        var manual = tests.First(test => test.LeftRowId == test.RightRowId);
        manual.ManualName = "Ручная проверка";

        ClashMatrixGenerator.ApplyNames(tests, task.NameSettings);

        Assert.Equal("АР_ОВ", crossing.DisplayName);
        Assert.Equal(id, crossing.TestId);
        Assert.Equal("Ручная проверка", manual.DisplayName);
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
