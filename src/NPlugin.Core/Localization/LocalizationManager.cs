using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;

namespace NPlugin.Core.Localization;

/// <summary>
/// Локализация плагина: по умолчанию следует языку Revit, выбор пользователя сохраняется в language.json.
/// Для арабского включает RTL-раскладку, сохраняя латинские цифры в инженерных расчётах.
/// </summary>
public sealed class LocalizationManager : INotifyPropertyChanged
{
    private static readonly Assembly Asm = typeof(LocalizationManager).Assembly;
    private readonly object _sync = new object();
    private readonly Dictionary<string, Dictionary<string, string>> _cache =
        new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

    private string _selectedLanguage = "auto";
    private string _hostLanguage = "en";
    private string _currentLanguage = "en";
    private Dictionary<string, string> _active;
    private Dictionary<string, string> _fallback;
    private CultureInfo _culture = CultureInfo.GetCultureInfo("en");

    public static LocalizationManager Instance { get; } = new LocalizationManager();

    public event PropertyChangedEventHandler PropertyChanged;

    private LocalizationManager()
    {
        _fallback = LoadDictionary("ru");
        _active = _fallback;
    }

    public string SelectedLanguage
    {
        get { lock (_sync) return _selectedLanguage; }
    }

    public string CurrentLanguage
    {
        get { lock (_sync) return _currentLanguage; }
    }

    /// <summary>Язык, определённый по Revit / ОС (используется в режиме "auto").</summary>
    public string HostLanguage
    {
        get { lock (_sync) return _hostLanguage; }
    }

    public bool IsRightToLeft
    {
        get { lock (_sync) return _currentLanguage == "ar"; }
    }

    public CultureInfo Culture
    {
        get { lock (_sync) return _culture; }
    }

    public string this[string key] => Get(key);

    public string Get(string key)
    {
        if (string.IsNullOrEmpty(key))
            return "";

        lock (_sync)
        {
            if (_active.TryGetValue(key, out var value) && !string.IsNullOrEmpty(value))
                return value;
            if (_fallback.TryGetValue(key, out var fallback) && !string.IsNullOrEmpty(fallback))
                return fallback;
            return key;
        }
    }

    public string Format(string key, params object[] args)
    {
        var template = Get(key);
        try
        {
            return args == null || args.Length == 0 ? template : string.Format(Culture, template, args);
        }
        catch (FormatException)
        {
            return template;
        }
    }

    /// <summary>Вызывается при старте надстройки с языком Revit (например, application.Language.ToString()).</summary>
    public void Initialize(string revitLanguage)
    {
        var config = LanguageConfig.Load(Paths.LanguageConfigPath);
        lock (_sync)
        {
            _hostLanguage = DetectLanguage(revitLanguage);
            _selectedLanguage = PluginLanguage.Find(config.Language) != null ? config.Language : "auto";
            ApplyLocked();
        }
    }

    public void SetLanguage(string code)
    {
        if (code != "auto" && PluginLanguage.Find(code) == null)
            throw new ArgumentException("Unsupported language code: " + code, nameof(code));

        lock (_sync)
        {
            _selectedLanguage = code;
            ApplyLocked();
        }

        try
        {
            new LanguageConfig { Language = code }.Save(Paths.LanguageConfigPath);
        }
        catch (Exception ex)
        {
            Log.Warn("Не удалось сохранить язык интерфейса: " + ex.Message);
        }
    }

    public static string DetectLanguage(string revitLanguage)
    {
        var raw = (revitLanguage ?? "").Trim();
        if (raw.StartsWith("ru", StringComparison.OrdinalIgnoreCase) || raw.IndexOf("Russian", StringComparison.OrdinalIgnoreCase) >= 0)
            return "ru";
        if (raw.StartsWith("es", StringComparison.OrdinalIgnoreCase) || raw.IndexOf("Spanish", StringComparison.OrdinalIgnoreCase) >= 0)
            return "es";
        if (raw.StartsWith("fr", StringComparison.OrdinalIgnoreCase) || raw.IndexOf("French", StringComparison.OrdinalIgnoreCase) >= 0)
            return "fr";
        if (raw.StartsWith("ar", StringComparison.OrdinalIgnoreCase) || raw.IndexOf("Arabic", StringComparison.OrdinalIgnoreCase) >= 0)
            return "ar";
        if (raw.StartsWith("en", StringComparison.OrdinalIgnoreCase) || raw.IndexOf("English", StringComparison.OrdinalIgnoreCase) >= 0)
            return "en";

        if (string.IsNullOrEmpty(raw))
        {
            var osLang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            return PluginLanguage.Find(osLang) != null ? osLang : "en";
        }

        return "en";
    }

    private void ApplyLocked()
    {
        _currentLanguage = _selectedLanguage == "auto" ? _hostLanguage : _selectedLanguage;
        if (PluginLanguage.Find(_currentLanguage) == null)
            _currentLanguage = "en";

        _active = _currentLanguage == "ru" ? _fallback : LoadDictionary(_currentLanguage);
        _culture = CreateCulture(_currentLanguage);

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedLanguage)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentLanguage)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsRightToLeft)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }

    private static CultureInfo CreateCulture(string code)
    {
        var culture = (CultureInfo)CultureInfo.GetCultureInfo(code).Clone();
        if (code == "ar")
        {
            // В расчётах и полях ввода используем привычные цифры 0–9 и точку/запятую
            culture.NumberFormat.NativeDigits = new[] { "0", "1", "2", "3", "4", "5", "6", "7", "8", "9" };
            culture.NumberFormat.DigitSubstitution = DigitShapes.None;
            culture.NumberFormat.NumberDecimalSeparator = ".";
            culture.NumberFormat.NumberGroupSeparator = " ";
        }

        return culture;
    }

    private Dictionary<string, string> LoadDictionary(string code)
    {
        lock (_sync)
        {
            if (_cache.TryGetValue(code, out var cached))
                return cached;

            var resourceName = $"NPlugin.Core.Localization.Strings.{code}.json";
            using var stream = Asm.GetManifestResourceStream(resourceName);
            if (stream == null)
                throw new InvalidOperationException("Missing localization resource: " + resourceName);

            using var doc = JsonDocument.Parse(stream);
            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.String)
                    dict[prop.Name] = prop.Value.GetString();
            }

            _cache[code] = dict;
            return dict;
        }
    }
}
