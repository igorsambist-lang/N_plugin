using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;
using NPlugin.Core.Localization;
using Xunit;

namespace NPlugin.Core.Tests;

public class LocalizationTests : IDisposable
{
    private readonly string _configPath = Paths.LanguageConfigPath;
    private readonly bool _hadConfig;
    private readonly string _savedConfig;

    public LocalizationTests()
    {
        _hadConfig = File.Exists(_configPath);
        _savedConfig = _hadConfig ? File.ReadAllText(_configPath) : null;
    }

    public void Dispose()
    {
        try
        {
            if (_hadConfig)
                File.WriteAllText(_configPath, _savedConfig);
            else if (File.Exists(_configPath))
                File.Delete(_configPath);

            LocalizationManager.Instance.Initialize("Russian");
        }
        catch
        {
            // восстановление пользовательского конфига не должно маскировать результат теста
        }
    }

    [Fact]
    public void Словари_ВсеПятьЯзыков_ИмеютОдинаковыеКлючиИНепустыеЗначения()
    {
        var asm = typeof(LocalizationManager).Assembly;
        var reference = LoadKeys(asm, "ru");

        Assert.True(reference.Count > 1000);

        foreach (var code in new[] { "ru", "en", "es", "fr", "ar" })
        {
            var dict = LoadKeys(asm, code);
            Assert.Equal(reference.Count, dict.Count);
            foreach (var pair in reference)
            {
                Assert.True(dict.ContainsKey(pair.Key), $"В {code} нет ключа {pair.Key}");
                Assert.False(string.IsNullOrWhiteSpace(dict[pair.Key]), $"Пустой перевод {code}:{pair.Key}");
            }
        }
    }

    [Fact]
    public void Словари_ПлейсхолдерыФорматирования_СовпадаютСРусским()
    {
        var asm = typeof(LocalizationManager).Assembly;
        var reference = LoadKeys(asm, "ru");

        foreach (var code in new[] { "en", "es", "fr", "ar" })
        {
            var dict = LoadKeys(asm, code);
            foreach (var pair in reference)
            {
                var expected = Placeholders(pair.Value);
                var actual = Placeholders(dict[pair.Key]);
                Assert.Equal(expected, actual);
            }
        }
    }

    [Theory]
    [InlineData("Russian", "ru")]
    [InlineData("English_USA", "en")]
    [InlineData("English_GB", "en")]
    [InlineData("Spanish", "es")]
    [InlineData("Spanish_Mexico", "es")]
    [InlineData("French", "fr")]
    [InlineData("Arabic", "ar")]
    [InlineData("German", "en")]
    [InlineData("Japanese", "en")]
    public void DetectLanguage_ЯзыкRevit_СопоставляетсяКорректно(string revitLanguage, string expected)
    {
        Assert.Equal(expected, LocalizationManager.DetectLanguage(revitLanguage));
    }

    [Fact]
    public void SetLanguage_Арабский_ВключаетRtlИЛатинскиеЦифры_ИВозвращаетсяВAuto()
    {
        var loc = LocalizationManager.Instance;
        loc.Initialize("Russian");
        Assert.Equal("ru", loc.CurrentLanguage);
        Assert.False(loc.IsRightToLeft);

        loc.SetLanguage("ar");
        Assert.Equal("ar", loc.CurrentLanguage);
        Assert.True(loc.IsRightToLeft);
        Assert.Equal("إلغاء", loc.Get("Common_Cancel"));
        Assert.Equal(new[] { "0", "1", "2", "3", "4", "5", "6", "7", "8", "9" }, loc.Culture.NumberFormat.NativeDigits);
        var formatted = string.Format(loc.Culture, "{0:N2}", 1234.5).Replace("\u00A0", " ").Replace("\u202F", " ");
        Assert.EndsWith("234.50", formatted);
        Assert.Contains("1", formatted);

        loc.SetLanguage("auto");
        Assert.Equal("ru", loc.CurrentLanguage);
        Assert.False(loc.IsRightToLeft);
    }

    [Fact]
    public void Initialize_СохраненныйВыборПользователя_ПриоритетнееЯзыкаRevit()
    {
        var loc = LocalizationManager.Instance;
        loc.Initialize("Russian");
        loc.SetLanguage("fr");

        loc.Initialize("English_USA");
        Assert.Equal("en", loc.HostLanguage);
        Assert.Equal("fr", loc.CurrentLanguage);
    }

    private static Dictionary<string, string> LoadKeys(Assembly asm, string code)
    {
        using var stream = asm.GetManifestResourceStream($"NPlugin.Core.Localization.Strings.{code}.json");
        Assert.NotNull(stream);
        using var doc = JsonDocument.Parse(stream);
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var prop in doc.RootElement.EnumerateObject())
            dict[prop.Name] = prop.Value.GetString();
        return dict;
    }

    private static List<string> Placeholders(string text)
    {
        var list = new List<string>();
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text ?? "", @"\{\d+(?::[^}]+)?\}"))
            list.Add(m.Value);
        list.Sort(StringComparer.Ordinal);
        return list;
    }
}
