using System;
using System.IO;
using NPlugin.Core.HeatLoss.Journal;
using NPlugin.Core.HeatLoss.Settings;
using Xunit;

namespace NPlugin.Core.Tests.HeatLoss;

public class JournalTests : IDisposable
{
    private readonly string _tempRoot;

    public JournalTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "nplugin_journal_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // временные файлы не критичны
        }
    }

    [Fact]
    public void BuildFileName_ПоУмолчанию_СДатойВременем()
    {
        var name = JournalWriter.BuildFileName(new JournalSettings(), new DateTime(2026, 11, 8, 10, 30, 0));

        Assert.Equal("journal_2026-11-08_10-30-00.txt", name);
    }

    [Fact]
    public void BuildFileName_РежимЗамены_ФиксированноеИмя()
    {
        var name = JournalWriter.BuildFileName(
            new JournalSettings { Naming = JournalNaming.Replace }, new DateTime(2026, 11, 8, 10, 30, 0));

        Assert.Equal("journal.txt", name);
    }

    [Fact]
    public void PickDirectory_СоздаётПервыйДоступныйКандидат()
    {
        var first = Path.Combine(_tempRoot, "first");
        var second = Path.Combine(_tempRoot, "second");
        Directory.CreateDirectory(second);

        Assert.Equal(first, JournalWriter.PickDirectory(new[] { first, second }));
        Assert.True(Directory.Exists(first));
    }

    [Fact]
    public void PickDirectory_ПропускаетНедоступные()
    {
        var good = Path.Combine(_tempRoot, "good");

        var picked = JournalWriter.PickDirectory(new[] { "bad|name", "", null, good });

        Assert.Equal(good, picked);
    }

    [Fact]
    public void Write_СоздаётФайлССодержимым()
    {
        var settings = new JournalSettings { Directory = _tempRoot, Naming = JournalNaming.Replace };
        var entry = new JournalEntry
        {
            StartedUtc = new DateTime(2026, 11, 8, 10, 0, 0, DateTimeKind.Utc),
            FinishedUtc = new DateTime(2026, 11, 8, 10, 5, 0, DateTimeKind.Utc),
            Scope = "Вся модель",
            SpacesTotal = 10,
            SpacesDone = 5,
            ConstructionsDone = 42,
            WarningsCount = 1,
            Cancelled = true,
        };
        entry.Mismatches.Add("Помещение 3: номер «03» → «3»");
        entry.Problems.Add("[NoSpace] Помещение 7 без пространства");

        var path = new JournalWriter().Write(entry, settings, new DateTime(2026, 11, 8, 10, 5, 0));

        Assert.Equal(Path.Combine(_tempRoot, "journal.txt"), path);
        var text = File.ReadAllText(path);
        Assert.Contains("Область: Вся модель", text);
        Assert.Contains("Пространств обработано: 5 из 10", text);
        Assert.Contains("Конструкций проанализировано: 42", text);
        Assert.Contains("Помещение 3: номер «03» → «3»", text);
        Assert.Contains("[NoSpace] Помещение 7 без пространства", text);
        Assert.Contains("ОТМЕНЕНО ПОЛЬЗОВАТЕЛЕМ", text);
    }

    [Fact]
    public void ToText_БезОтмены_НетМаркераОтмены()
    {
        var entry = new JournalEntry { Scope = "Этаж: 2" };

        Assert.DoesNotContain("ОТМЕНЕНО", entry.ToText());
    }
}
