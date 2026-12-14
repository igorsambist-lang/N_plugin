using System.Collections.Generic;

namespace NPlugin.Core.Localization;

public sealed class PluginLanguage
{
    public string Code { get; }
    public string NativeName { get; }
    public string EnglishName { get; }

    public PluginLanguage(string code, string nativeName, string englishName)
    {
        Code = code;
        NativeName = nativeName;
        EnglishName = englishName;
    }

    public static readonly IReadOnlyList<PluginLanguage> All = new List<PluginLanguage>
    {
        new PluginLanguage("ru", "Русский", "Russian"),
        new PluginLanguage("en", "English", "English"),
        new PluginLanguage("es", "Español", "Spanish"),
        new PluginLanguage("fr", "Français", "French"),
        new PluginLanguage("ar", "العربية", "Arabic"),
    };

    public static PluginLanguage Find(string code)
    {
        foreach (var lang in All)
        {
            if (lang.Code == code)
                return lang;
        }

        return null;
    }
}
