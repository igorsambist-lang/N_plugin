using System;
using System.Collections.Generic;
using System.Globalization;
using NPlugin.Core.Naming;
using NPlugin.Core.Parametrization;
using Xunit;

namespace NPlugin.Core.Tests;

public class ParametrizationTests
{
    [Fact]
    public void Evaluate_ВычисляетПараметрыИОператоры()
    {
        var context = new Context { Values = { ["[Длина]"] = 12.0, ["[Количество]"] = 3.0 } };
        var result = FormulaEvaluator.Evaluate("([Длина] + 3) * [Количество] / 5", context, Settings());
        Assert.Equal(9.0, Convert.ToDouble(result), 8);
    }

    [Fact]
    public void Evaluate_IfНеВычисляетНенужнуюВетку()
    {
        var context = new Context { Values = { ["[A]"] = 1.0 } };
        var result = FormulaEvaluator.Evaluate("IF([A] = 1, \"готово\", [Отсутствует])", context, Settings());
        Assert.Equal("готово", result);
        Assert.Throws<FormatException>(() => FormulaEvaluator.Evaluate("IF([A] = 2, 1, [Отсутствует])", context, Settings()));
    }

    [Fact]
    public void Evaluate_ПоддерживаетФункцииСтрокИExcel()
    {
        var context = new Context();
        context.Cells["A1"] = 4.5;
        var result = FormulaEvaluator.Evaluate(
            "UPPER(REPLACE(\"АР-01\", \"АР\", \"КЖ\")) + \"-\" + FORMAT(CV(\"A1\"), \"0.0\")",
            context, Settings());
        Assert.Equal("КЖ-01-4.5", result);
    }

    [Fact]
    public void Evaluate_ИспользуетДопускИРегистр()
    {
        var context = new Context();
        Assert.Equal(true, FormulaEvaluator.Evaluate("10.05 = 10.06", context,
            new FormulaEvaluationSettings { Tolerance = 0.1, Culture = CultureInfo.InvariantCulture }));
        Assert.Equal(false, FormulaEvaluator.Evaluate("\"АР\" = \"ар\"", context,
            new FormulaEvaluationSettings { CaseSensitive = true, Culture = CultureInfo.InvariantCulture }));
    }

    [Fact]
    public void FormulaAssignments_ЧитаетМногострочныеВыражения()
    {
        var assignments = FormulaAssignments.Parse("$[A]=1\n$[B]=IF([A] = 1,\n  2,\n  3)\n$[C]=[A]+[B]");
        Assert.Equal(3, assignments.Count);
        Assert.Equal("A", assignments[0].TargetParameter);
        Assert.Contains("\n", assignments[1].Expression);
        Assert.Equal("[A]+[B]", assignments[2].Expression);
    }

    [Fact]
    public void FormulaAssignments_РазличаетЗаписьИПроверку()
    {
        var rules = FormulaAssignments.Parse("$[A]=1\n$[B]>=IF([A] = 1,\n 2, 3)\n$[C]<>\"текст\"");
        Assert.Equal(3, rules.Count);
        Assert.Equal("=", rules[0].Operator);
        Assert.Equal(">=", rules[1].Operator);
        Assert.Equal("<>", rules[2].Operator);
        Assert.Contains("[A] = 1", rules[1].Expression);
    }
    [Fact]
    public void TextReplacer_УчитываетРегистрИЦелоеСлово()
    {
        Assert.Equal("КЖ_01 КЖ_01", TextReplacer.Replace("АР_01 ар_01", "АР", "КЖ"));
        Assert.Equal("КЖ_01 ар_01", TextReplacer.Replace("АР_01 ар_01", "АР", "КЖ", caseSensitive: true));
        Assert.Equal("АР_01 КЖ", TextReplacer.Replace("АР_01 АР", "АР", "КЖ", wholeWord: true));
    }

    private static FormulaEvaluationSettings Settings() => new FormulaEvaluationSettings
    {
        Culture = CultureInfo.InvariantCulture,
        Tolerance = 0.000001
    };

    private sealed class Context : IFormulaContext
    {
        public Dictionary<string, object> Values { get; } = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, object> Cells { get; } = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        public bool TryGetValue(string reference, out object value) => Values.TryGetValue(reference, out value);
        public object GetCellValue(string address) => Cells.TryGetValue(address, out var value) ? value : "";
    }
}
