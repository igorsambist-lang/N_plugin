using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;

namespace NPlugin.Core.Parametrization;

public enum ParametrizationScope
{
    SelectedElements,
    ActiveView,
    Document
}

public enum ParametrizationStrategyKind
{
    Elements,
    Types,
    InHost,
    InRoom,
    InMepSystem,
    InGroup,
    InSpace,
    NestedFamilies,
    InAssembly,
    OnLevel
}

public class ParametrizationConfig
{
    public string Name { get; set; } = "Новая конфигурация";
    public ParametrizationScope Scope { get; set; } = ParametrizationScope.ActiveView;
    public bool RollbackOnError { get; set; }
    public List<ParametrizationStrategy> Strategies { get; set; } = new List<ParametrizationStrategy>();

    public ParametrizationConfig Clone() => Json.Deserialize<ParametrizationConfig>(Json.Serialize(this));
}

public class ParametrizationStrategy
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Новая стратегия";
    public string Description { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public ParametrizationStrategyKind Kind { get; set; } = ParametrizationStrategyKind.Elements;
    public string Categories { get; set; } = "";
    public string ParameterFilter { get; set; } = "";
    public string SourcePath { get; set; } = "";
    public string SourceWorksheet { get; set; } = "";
    public ObservableCollection<ParametrizationRule> Rules { get; set; } = new ObservableCollection<ParametrizationRule>();

    public ParametrizationStrategy Clone()
    {
        var clone = Json.Deserialize<ParametrizationStrategy>(Json.Serialize(this));
        clone.Id = Guid.NewGuid().ToString("N");
        return clone;
    }
}

public class ParametrizationRule
{
    public bool Enabled { get; set; } = true;
    public string Name { get; set; } = "Правило";
    public string Categories { get; set; } = "";
    public string ParameterFilter { get; set; } = "";
    public string Formula { get; set; } = "";
    public double Tolerance { get; set; } = 0.000001;
    public bool CaseSensitive { get; set; }
    public bool WriteEmpty { get; set; } = true;
}

public class FormulaAssignment
{
    public string TargetParameter { get; set; }
    public string Operator { get; set; } = "=";
    public string Expression { get; set; }
}

public static class FormulaAssignments
{
    public static List<FormulaAssignment> Parse(string formula)
    {
        var result = new List<FormulaAssignment>();
        if (string.IsNullOrWhiteSpace(formula))
            return result;

        FormulaAssignment current = null;
        var lines = formula.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        foreach (var line in lines)
        {
            if (TryParseAssignment(line, out var target, out var expression, out var operation))
            {
                current = new FormulaAssignment { TargetParameter = target, Expression = expression, Operator = operation };
                result.Add(current);
            }
            else if (current != null)
            {
                current.Expression += "\n" + line;
            }
            else if (!string.IsNullOrWhiteSpace(line))
            {
                throw new FormatException("Ожидается выражение вида $[Параметр]=значение: " + line.Trim());
            }
        }

        return result;
    }

    private static bool TryParseAssignment(string line, out string target, out string expression, out string operation)
    {
        target = null;
        expression = null;
        operation = null;
        var trimmed = line.TrimStart();
        var equal = FindAssignmentOperator(trimmed, out operation);
        if (equal <= 0)
            return false;

        var candidate = trimmed.Substring(0, equal).Trim();
        if (candidate.StartsWith("$[", StringComparison.Ordinal) && candidate.EndsWith("]", StringComparison.Ordinal))
            candidate = candidate.Substring(2, candidate.Length - 3);
        else if (candidate.StartsWith("[", StringComparison.Ordinal) && candidate.EndsWith("]", StringComparison.Ordinal))
            candidate = candidate.Substring(1, candidate.Length - 2);
        else if (candidate.IndexOfAny(new[] { ' ', '\t', '+', '-', '*', '/', '(', ')' }) >= 0)
            return false;

        if (candidate.Length == 0)
            return false;

        target = candidate;
        expression = trimmed.Substring(equal + operation.Length).Trim();
        return true;
    }

    private static int FindAssignmentOperator(string text, out string operation)
    {
        operation = null;
        var bracketDepth = 0;
        var quote = '\0';
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quote != '\0')
            {
                if (c == quote && (i == 0 || text[i - 1] != '\\'))
                    quote = '\0';
                continue;
            }

            if (c == '\'' || c == '"')
            {
                quote = c;
                continue;
            }

            if (c == '[') bracketDepth++;
            if (c == ']') bracketDepth--;
            if (bracketDepth != 0) continue;
            var next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (c == '=' || c == '>' || c == '<' || c == '!' && next == '=')
            {
                operation = next == '=' || c == '<' && next == '>' ? text.Substring(i, 2) : c.ToString();
                return i;
            }
        }

        return -1;
    }
}

public class ParametrizationConfigStore
{
    private readonly string _path;

    public ParametrizationConfigStore(string path = null)
    {
        _path = path ?? Path.Combine(Paths.BaseDir, "parametrization.json");
    }

    public List<ParametrizationConfig> Load()
    {
        if (!File.Exists(_path))
            return new List<ParametrizationConfig>();
        return Json.Deserialize<List<ParametrizationConfig>>(File.ReadAllText(_path))
               ?? new List<ParametrizationConfig>();
    }

    public void Save(IEnumerable<ParametrizationConfig> configurations)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path));
        var temp = _path + ".tmp";
        File.WriteAllText(temp, Json.Serialize(configurations));
        if (File.Exists(_path))
            File.Delete(_path);
        File.Move(temp, _path);
    }
}
