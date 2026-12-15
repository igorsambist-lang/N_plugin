using System;
using System.Text;

namespace NPlugin.Core.Naming;

public static class TextReplacer
{
    public static string Replace(string input, string find, string replacement, bool caseSensitive = false, bool wholeWord = false)
    {
        if (string.IsNullOrEmpty(input) || string.IsNullOrEmpty(find))
            return input ?? "";

        replacement ??= "";
        var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var result = new StringBuilder();
        var position = 0;
        while (position < input.Length)
        {
            var index = input.IndexOf(find, position, comparison);
            if (index < 0)
            {
                result.Append(input, position, input.Length - position);
                break;
            }

            if (wholeWord && (!IsWordBoundary(input, index, index - 1) || !IsWordBoundary(input, index + find.Length - 1, index + find.Length)))
            {
                result.Append(input, position, index - position + 1);
                position = index + 1;
                continue;
            }

            result.Append(input, position, index - position);
            result.Append(replacement);
            position = index + find.Length;
        }

        return result.ToString();
    }

    public static string NumberedCopy(string original, int copyIndex)
    {
        if (copyIndex <= 1)
            return original + " - копия";
        return original + " - копия " + copyIndex;
    }

    private static bool IsWordBoundary(string text, int wordCharacterIndex, int adjacentIndex)
    {
        if (adjacentIndex < 0 || adjacentIndex >= text.Length)
            return true;
        return !IsWordCharacter(text[wordCharacterIndex]) || !IsWordCharacter(text[adjacentIndex]);
    }

    private static bool IsWordCharacter(char value) => char.IsLetterOrDigit(value) || value == '_';
}
