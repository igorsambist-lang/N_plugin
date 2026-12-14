using System;

namespace NPlugin.Core.HeatLoss.Domain;

/// <summary>Нормализация наименований помещений для отображения.</summary>
public static class NameNormalizer
{
    /// <summary>Убирает дубль номера в конце наименования («Кухня-столовая 1 1» → «Кухня-столовая 1»).</summary>
    public static string StripDuplicateNumber(string name, string number)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(number))
            return name ?? "";

        var trimmed = name.TrimEnd();
        var suffix = " " + number.Trim();
        if (trimmed.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            var stripped = trimmed.Substring(0, trimmed.Length - suffix.Length).TrimEnd();
            if (stripped.Length > 0)
                return stripped;
        }

        return trimmed;
    }
}
