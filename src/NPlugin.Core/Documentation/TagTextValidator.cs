using System;
using System.Text.RegularExpressions;

namespace NPlugin.Core.Documentation;

public static class TagTextValidator
{
    public static bool IsReadable(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var value = text.Trim();
        return !value.Contains("?") && !value.EndsWith("=", StringComparison.Ordinal) &&
               !value.EndsWith(":", StringComparison.Ordinal) && value != "-" && value != "—" &&
               !Regex.IsMatch(value, @"\d\s*[xх×]$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}
