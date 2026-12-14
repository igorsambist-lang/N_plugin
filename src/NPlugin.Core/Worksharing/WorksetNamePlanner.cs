using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace NPlugin.Core.Worksharing;

/// <summary>
/// Формирование и проверка имён рабочих наборов:
/// ручной ввод, импорт из Excel и автоопределение по правилу
/// «00_Общие слои и сетки», «1_Рабочий набор», «99_&lt;связь&gt;» (или «99_Связь»).
/// </summary>
public static class WorksetNamePlanner
{
    private static readonly char[] InvalidNameChars =
    {
        '\\', ':', '{', '}', '[', ']', '|', ';', '<', '>', '?', '`', '~', '"',
        '\r', '\n', '\t',
    };

    public static List<string> ParseLines(string text)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(text))
            return result;

        foreach (var raw in text.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None))
        {
            var name = (raw ?? "").Trim();
            if (name.Length > 0 && seen.Add(name))
                result.Add(name);
        }

        return result;
    }

    public static List<string> Merge(IEnumerable<string> existing, IEnumerable<string> incoming)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var list in new[] { existing, incoming })
        {
            if (list == null)
                continue;
            foreach (var raw in list)
            {
                var name = (raw ?? "").Trim();
                if (name.Length > 0 && seen.Add(name))
                    result.Add(name);
            }
        }

        return result;
    }

    public static string SanitizeLinkName(string rawLinkName)
    {
        var name = (rawLinkName ?? "").Trim();
        if (name.Length == 0)
            return "";

        name = Path.GetFileName(name);
        if (name.EndsWith(".rvt", StringComparison.OrdinalIgnoreCase))
            name = name.Substring(0, name.Length - ".rvt".Length);
        foreach (var ch in InvalidNameChars)
            name = name.Replace(ch, '_');

        return name.Trim(' ', '_', '.');
    }

    public static List<string> BuildAutoNames(
        IEnumerable<string> linkNames,
        string commonWorksetName,
        string mainWorksetName,
        string fallbackLinkWorksetName)
    {
        var auto = new List<string> { commonWorksetName, mainWorksetName };
        var linkWorksets = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (linkNames != null)
        {
            foreach (var raw in linkNames)
            {
                var clean = SanitizeLinkName(raw);
                if (clean.Length > 0 && seen.Add(clean))
                    linkWorksets.Add("99_" + clean);
            }
        }

        if (linkWorksets.Count == 0)
            linkWorksets.Add(fallbackLinkWorksetName);

        auto.AddRange(linkWorksets);
        return Merge(null, auto);
    }

    public static bool ContainsInvalidChars(string name)
    {
        return string.IsNullOrEmpty(name) || name.IndexOfAny(InvalidNameChars) >= 0;
    }
}
