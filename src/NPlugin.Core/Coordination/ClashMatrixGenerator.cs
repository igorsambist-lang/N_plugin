using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NPlugin.Core.Coordination;

public static class ClashMatrixGenerator
{
    public static List<ClashSide> CreateDefaultRows(IEnumerable<CoordinationModel> models, bool mergeBySection = false)
    {
        var selected = (models ?? Enumerable.Empty<CoordinationModel>()).Where(model => model.Selected).ToList();
        if (mergeBySection)
        {
            return selected.GroupBy(model => model.SectionCode?.Trim() ?? "", StringComparer.OrdinalIgnoreCase)
                .Select(group => new ClashSide
                {
                    RowId = "section:" + group.Key,
                    ModelId = group.Key,
                    DisplayName = group.Key,
                    SectionCode = group.Key,
                    IsSectionMerge = true,
                    MergedModelIds = group.Select(ModelIdentity).Distinct(StringComparer.Ordinal).ToList(),
                })
                .OrderBy(row => row.DisplayName, RussianNameComparer)
                .Select((row, index) => { row.Order = index; return row; })
                .ToList();
        }

        var multipleViews = new HashSet<string>(selected.GroupBy(model => model.ModelId)
            .Where(group => group.Count() > 1).Select(group => group.Key), StringComparer.Ordinal);
        return selected.OrderBy(model => model.DisplayName, RussianNameComparer)
            .ThenBy(model => model.ViewName, RussianNameComparer)
            .Select((model, index) => new ClashSide
            {
                RowId = "model:" + (multipleViews.Contains(model.ModelId) ? ModelIdentity(model) : model.ModelId),
                ModelId = model.ModelId,
                RepresentationId = model.RepresentationId,
                DisplayName = multipleViews.Contains(model.ModelId) && !string.IsNullOrWhiteSpace(model.ViewName)
                    ? model.DisplayName + " · " + model.ViewName : model.DisplayName,
                SectionCode = model.SectionCode?.Trim() ?? "",
                Order = index,
                MergedModelIds = new List<string> { ModelIdentity(model) },
            }).ToList();
    }

    private static string ModelIdentity(CoordinationModel model)
    {
        return string.IsNullOrWhiteSpace(model.RepresentationId) ? model.ModelId : model.RepresentationId;
    }

    public static string MissingModelSections(IEnumerable<CoordinationModel> models)
    {
        var missing = models.Where(model => model.Selected && string.IsNullOrWhiteSpace(model.SectionCode))
            .Select(model => string.IsNullOrWhiteSpace(model.DisplayName) ? model.ModelId : model.DisplayName)
            .Distinct().ToList();
        return missing.Count == 0 ? "" :
            "Укажите раздел на шаге «Версия и модели» для: " + string.Join(", ", missing) + ".";
    }

    public static bool SameModelSide(ClashSide first, ClashSide second)
    {
        IEnumerable<string> Members(ClashSide side)
        {
            var ids = (side.MergedModelIds ?? new List<string>()).Where(id => !string.IsNullOrWhiteSpace(id)).ToList();
            return ids.Count > 0 ? ids : new[] { string.IsNullOrWhiteSpace(side.RepresentationId) ? side.ModelId : side.RepresentationId };
        }

        return first != null && second != null && first.RowId == second.RowId && first.IsSectionMerge == second.IsSectionMerge &&
            string.Equals(first.SectionCode?.Trim(), second.SectionCode?.Trim(), StringComparison.OrdinalIgnoreCase) &&
            new HashSet<string>(Members(first), StringComparer.Ordinal).SetEquals(Members(second));
    }

    public static List<PlannedClashTest> Generate(CoordinationTask task)
    {
        if (task == null) throw new ArgumentNullException(nameof(task));
        if (!task.ToleranceChoiceConfirmed)
            throw new InvalidOperationException("Перед первым утверждением выберите допуск Hard: 0,02 мм, 20 мм (0,02 м) или своё значение.");

        var excludedRows = task.ExcludedMatrixRowIds ?? new HashSet<string>(StringComparer.Ordinal);
        var rows = task.Rows.Where(row => !excludedRows.Contains(row.RowId)).OrderBy(row => row.Order).ToList();
        if (rows.Select(row => row.RowId).Distinct(StringComparer.Ordinal).Count() != rows.Count)
            throw new InvalidOperationException("В матрице повторяются идентификаторы строк. Проверьте, что у выбранных представлений разные идентификаторы.");
        var existing = (task.Tests ?? new List<PlannedClashTest>())
            .Concat(task.SuppressedMatrixTests ?? new List<PlannedClashTest>())
            .GroupBy(test => test.RuleKey, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var result = new List<PlannedClashTest>();
        for (var i = 0; i < rows.Count; i++)
        {
            for (var j = i; j < rows.Count; j++)
            {
                var rules = RulesForCell(task, rows[i].RowId, rows[j].RowId);
                foreach (var rule in rules.Where(rule => rule.IsEnabled))
                {
                    var key = RuleKey(rows[i].RowId, rows[j].RowId, rule.RuleId);
                    if (task.ExcludedRuleKeys.Contains(key))
                        continue;
                    var generated = CreateOrUpdate(existing, key, rows[i], rows[j], rule, task.NameSettings);
                    result.Add(generated);
                }
            }
        }

        if (task.IncludeWholeModelDuplicates && task.MatrixMode != MatrixMode.ModelOrSection)
            AddWholeModelDuplicates(task, rows, existing, result);

        ApplyNames(result, task.NameSettings);
        var generatedKeys = new HashSet<string>(result.Select(test => test.RuleKey), StringComparer.Ordinal);
        task.SuppressedMatrixTests = existing.Values.Where(test => !generatedKeys.Contains(test.RuleKey) &&
            (excludedRows.Contains(test.LeftRowId) || excludedRows.Contains(test.RightRowId))).ToList();
        task.Tests = result;
        return result;
    }

    public static void RefreshModelSideNames(CoordinationTask task, IEnumerable<ClashSide> modelRows)
    {
        var rows = modelRows.ToLookup(row => row.RowId, StringComparer.Ordinal);
        bool RefreshName(ClashSide side)
        {
            if (side == null) return false;
            var current = rows[side.RowId].FirstOrDefault(row => SameModelSide(side, row));
            if (current == null || side.DisplayName == current.DisplayName) return false;
            side.DisplayName = current.DisplayName;
            return true;
        }

        foreach (var row in task.Rows) RefreshName(row);
        var testsChanged = false;
        foreach (var test in task.Tests)
        {
            if (RefreshName(test.SideA)) testsChanged = true;
            if (RefreshName(test.SideB)) testsChanged = true;
        }
        if (testsChanged) ApplyNames(task.Tests, task.NameSettings);
    }

    public static void ApplyNames(IList<PlannedClashTest> tests, TestNameSettings settings)
    {
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < tests.Count; index++)
        {
            var test = tests[index];
            if (test.SideA == null || test.SideB == null) continue;
            var desiredName = !string.IsNullOrWhiteSpace(test.ManualName)
                ? test.ManualName.Trim()
                : BuildName(test.SideA, test.SideB, test.Kind, settings, index + 1);
            var uniqueName = desiredName;
            var suffix = 2;
            while (!usedNames.Add(uniqueName))
                uniqueName = desiredName + "_" + suffix++.ToString(CultureInfo.InvariantCulture);
            if (!string.Equals(uniqueName, desiredName, StringComparison.Ordinal))
                AddWarning(test, "Имя изменено для устранения дубликата: " + uniqueName);
            test.DisplayName = uniqueName;
        }

    }

    public static MatrixForecast Forecast(CoordinationTask task)
    {
        var forecast = new MatrixForecast();
        foreach (var test in task.Tests ?? new List<PlannedClashTest>())
        {
            if (test.State == ClashPlanState.Excluded) continue;
            forecast.Total++;
            if (test.State == ClashPlanState.Frozen) forecast.Frozen++;
            else forecast.Active++;
            forecast.ByKind.TryGetValue(test.Kind, out var count);
            forecast.ByKind[test.Kind] = count + 1;
        }
        if (task.TestLimit > 0 && forecast.Total > task.TestLimit)
            forecast.Warnings.Add($"Прогноз: {forecast.Total} проверок, настраиваемый лимит: {task.TestLimit}.");
        if (forecast.Total == 0)
            forecast.Warnings.Add("План не содержит проверок.");
        return forecast;
    }

    public static List<string> ValidateBeforeRun(CoordinationTask task)
    {
        var errors = new List<string>();
        if (!task.ToleranceChoiceConfirmed)
            errors.Add("Не подтверждён физический допуск Hard.");
        if (task.InvalidatedSteps.Contains("Проверки после изменения матрицы"))
            errors.Add("Матрица изменена. Сгенерируйте план проверок перед запуском.");
        if (task.Tests.Any(test => task.ExcludedMatrixRowIds.Contains(test.LeftRowId) || task.ExcludedMatrixRowIds.Contains(test.RightRowId)))
            errors.Add("В плане есть проверки с исключёнными строками. Обновите план матрицы.");
        if (!task.Models.Any(model => model.Selected))
            errors.Add("Не выбрана ни одна модель.");
        var sectionsError = MissingModelSections(task.Models);
        if (sectionsError.Length > 0) errors.Add(sectionsError);
        if (sectionsError.Length == 0 && task.MatrixMode == MatrixMode.ModelOrSection && task.Rows.Count > 0)
        {
            var expected = CreateDefaultRows(task.Models, task.Rows.Any(row => row.IsSectionMerge));
            if (expected.Count != task.Rows.Count ||
                expected.Any(row => !task.Rows.Any(current => SameModelSide(current, row))) ||
                task.Tests.Where(test => test.State != ClashPlanState.Excluded).Any(test =>
                    !expected.Any(row => SameModelSide(test.SideA, row)) ||
                    !expected.Any(row => SameModelSide(test.SideB, row))))
                errors.Add("Состав моделей или разделов изменился. Обновите план на шаге «Матрица».");
        }
        if (string.IsNullOrWhiteSpace(task.NavisworksVersion))
            errors.Add("Не выбрана версия Navisworks Manage.");
        if (task.Rows.Any(row => string.IsNullOrWhiteSpace(row.ModelId)))
            errors.Add("В матрице есть строка без постоянного ModelId.");
        if (task.MatrixMode == MatrixMode.ModelParameter && task.Rows.Any(row => string.IsNullOrWhiteSpace(row.ParameterGuid)))
            errors.Add("Для режима параметра каждая строка должна ссылаться на GUID параметра ФОП.");
        foreach (var test in task.Tests)
        {
            if (test.ElementCountA == 0 || test.ElementCountB == 0)
                test.Warnings.Add("Состав стороны ещё не подтверждён анализом NWC; пустая выборка не считается успешной проверкой.");
        }
        return errors;
    }

    public static List<string> InvalidateSteps(int changedStep, IReadOnlyList<string> steps)
    {
        if (steps == null) throw new ArgumentNullException(nameof(steps));
        return steps.Skip(Math.Max(0, changedStep + 1)).ToList();
    }

    public static string RuleKey(string leftRowId, string rightRowId, string ruleId)
    {
        var ordered = string.CompareOrdinal(leftRowId, rightRowId) <= 0
            ? leftRowId + "|" + rightRowId
            : rightRowId + "|" + leftRowId;
        return ordered + "|" + ruleId;
    }

    public static string BuildName(ClashSide left, ClashSide right, ClashKind kind, TestNameSettings settings, int sequence)
    {
        settings = settings ?? new TestNameSettings();
        var name = settings.Prefix + BuildSideName(left, settings) + settings.SideSeparator + BuildSideName(right, settings);
        if (settings.IncludeSequence)
            name += settings.InnerSeparator + sequence.ToString("00", CultureInfo.InvariantCulture);
        var suffix = string.IsNullOrWhiteSpace(settings.CustomSuffix) ? ClashKindInfo.DefaultSuffix(kind) : settings.CustomSuffix;
        if (settings.IncludeTypeSuffix && !string.IsNullOrWhiteSpace(suffix))
            name += settings.InnerSeparator + suffix;
        return name;
    }

    private static string BuildSideName(ClashSide side, TestNameSettings settings)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(settings.SidePrefix)) parts.Add(settings.SidePrefix);
        var useSection = settings.UseSectionNames && !string.IsNullOrWhiteSpace(side.SectionCode);
        if (!useSection && settings.IncludeSectionCode && !string.IsNullOrWhiteSpace(side.SectionCode)) parts.Add(side.SectionCode);
        parts.Add(useSection ? side.SectionCode : side.DisplayName);
        if (!string.IsNullOrWhiteSpace(side.LocalizedCategoryName)) parts.Add(side.LocalizedCategoryName);
        if (!string.IsNullOrWhiteSpace(side.ParameterGuid)) parts.Add(side.ParameterValueState == "Normal" ? side.ParameterValue : side.ParameterValueState);
        return string.Join(settings.InnerSeparator, parts.Where(part => !string.IsNullOrWhiteSpace(part)));
    }

    private static PlannedClashTest CreateOrUpdate(IDictionary<string, PlannedClashTest> existing, string key,
        ClashSide left, ClashSide right, MatrixRule rule, TestNameSettings settings)
    {
        if (existing.TryGetValue(key, out var test))
        {
            var composition = left.ValueKey() + "|" + right.ValueKey();
            var previousComposition = test.SideA.ValueKey() + "|" + test.SideB.ValueKey();
            var oldTolerance = test.Tolerance.ToMeters();
            if (!string.Equals(composition, previousComposition, StringComparison.Ordinal) || test.Kind != rule.Kind ||
                Math.Abs(oldTolerance - rule.Tolerance.ToMeters()) > 1e-12)
            {
                test.History.Add(new ClashTestRevision
                {
                    Change = "Изменены состав, тип или допуск",
                    OldComposition = previousComposition,
                    NewComposition = composition,
                    OldToleranceMeters = oldTolerance,
                    NewToleranceMeters = rule.Tolerance.ToMeters(),
                });
            }
            test.SideA = left.Clone();
            test.SideB = right.Clone();
            test.LeftRowId = left.RowId;
            test.RightRowId = right.RowId;
            test.RuleId = rule.RuleId;
            test.Kind = rule.Kind;
            test.Tolerance = rule.Tolerance.Clone();
            if (test.State == ClashPlanState.Excluded) test.State = ClashPlanState.Active;
            return test;
        }

        return new PlannedClashTest
        {
            RuleKey = key,
            RuleId = rule.RuleId,
            LeftRowId = left.RowId,
            RightRowId = right.RowId,
            SideA = left.Clone(),
            SideB = right.Clone(),
            Kind = rule.Kind,
            Tolerance = rule.Tolerance.Clone(),
        };
    }

    public static IReadOnlyList<MatrixRule> RulesForCell(CoordinationTask task, string leftRowId, string rightRowId)
    {
        var rules = FindCell(task.Cells, leftRowId, rightRowId)?.Rules ??
            DefaultRules(leftRowId == rightRowId, task.DefaultHardTolerance);
        return rules.Select(rule => rule.UseDefaultHardTolerance ? new MatrixRule
        {
            RuleId = rule.RuleId,
            Kind = rule.Kind,
            IsEnabled = rule.IsEnabled,
            UseDefaultHardTolerance = true,
            Tolerance = task.DefaultHardTolerance?.Clone() ?? LinearTolerance.FromMillimeters(0.02),
        } : rule).ToList();
    }

    private static List<MatrixRule> DefaultRules(bool diagonal, LinearTolerance defaultHardTolerance)
    {
        var hard = new MatrixRule { RuleId = "hard", Kind = ClashKind.Hard, UseDefaultHardTolerance = true,
            Tolerance = defaultHardTolerance?.Clone() ?? LinearTolerance.FromMillimeters(0.02) };
        if (!diagonal) return new List<MatrixRule> { hard };
        return new List<MatrixRule>
        {
            new MatrixRule { RuleId = "duplicates", Kind = ClashKind.Duplicates, Tolerance = LinearTolerance.FromMillimeters(0) },
            hard,
        };
    }

    private static MatrixCell FindCell(IEnumerable<MatrixCell> cells, string left, string right)
    {
        return (cells ?? Enumerable.Empty<MatrixCell>()).FirstOrDefault(cell =>
            cell.LeftRowId == left && cell.RightRowId == right || cell.LeftRowId == right && cell.RightRowId == left);
    }

    private static void AddWholeModelDuplicates(CoordinationTask task, IEnumerable<ClashSide> rows,
        IDictionary<string, PlannedClashTest> existing, ICollection<PlannedClashTest> result)
    {
        foreach (var group in rows.GroupBy(row => row.ModelId))
        {
            var key = "whole-model-duplicates|" + group.Key;
            if (task.ExcludedRuleKeys.Contains(key)) continue;
            var side = group.First().Clone();
            side.RowId = "whole:" + group.Key;
            side.StableCategoryId = "";
            side.LocalizedCategoryName = "";
            side.ParameterGuid = "";
            side.ParameterName = "";
            side.ParameterValue = "";
            side.DisplayName = group.First().DisplayName;
            var rule = new MatrixRule { RuleId = key, Kind = ClashKind.Duplicates, Tolerance = LinearTolerance.FromMillimeters(0) };
            var test = CreateOrUpdate(existing, key, side, side, rule, task.NameSettings);
            test.LeftRowId = side.RowId;
            test.RightRowId = side.RowId;
            AddWarning(test, "Дополнительный поиск дублей всей модели может повторно учесть результаты детализированных проверок.");
            result.Add(test);
        }
    }

    private static void AddWarning(PlannedClashTest test, string warning)
    {
        if (!test.Warnings.Contains(warning)) test.Warnings.Add(warning);
    }

    private static readonly StringComparer RussianNameComparer = StringComparer.Create(CultureInfo.GetCultureInfo("ru-RU"), true);
}
