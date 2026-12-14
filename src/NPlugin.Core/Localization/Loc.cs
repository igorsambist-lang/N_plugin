using System.Globalization;

namespace NPlugin.Core.Localization;

/// <summary>Статический фасад для вызова Loc.Get / Loc.Format из кода без обращения к Instance.</summary>
public static class Loc
{
    public static LocalizationManager Instance => LocalizationManager.Instance;

    public static CultureInfo Culture => LocalizationManager.Instance.Culture;

    public static string Get(string key) => LocalizationManager.Instance.Get(key);

    public static string Format(string key, params object[] args) => LocalizationManager.Instance.Format(key, args);
}
