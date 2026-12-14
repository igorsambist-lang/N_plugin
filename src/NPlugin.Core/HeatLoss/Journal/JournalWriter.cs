using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using NPlugin.Core.HeatLoss.Settings;

namespace NPlugin.Core.HeatLoss.Journal;

/// <summary>
/// Запись журнала в .txt. Fallback путей: настроенный → «Документы» → «Рабочий стол» → %TEMP%;
/// пользователь информируется о фактическом месте (ТЗ п. 3.11.4).
/// </summary>
public class JournalWriter
{
    /// <summary>Выбирает первый каталог, который существует или его можно создать.</summary>
    public static string PickDirectory(IEnumerable<string> candidates)
    {
        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate))
                continue;

            try
            {
                Directory.CreateDirectory(candidate);
                return candidate;
            }
            catch
            {
                // каталог недоступен — пробуем следующий
            }
        }

        return Path.GetTempPath();
    }

    /// <summary>Fallback-цепочка каталогов журнала (ТЗ п. 3.11.4).</summary>
    public static IEnumerable<string> DirectoryCandidates(JournalSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings?.Directory))
            yield return settings.Directory;
        yield return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
        yield return Path.GetTempPath();
    }

    /// <summary>Имя файла: journal_YYYY-MM-DD_HH-mm-ss.txt или journal.txt в режиме замены (ТЗ п. 3.11.2).</summary>
    public static string BuildFileName(JournalSettings settings, DateTime timestamp)
    {
        if (settings?.Naming == JournalNaming.Replace)
            return "journal.txt";
        return "journal_" + timestamp.ToString("yyyy-MM-dd_HH-mm-ss") + ".txt";
    }

    /// <summary>Пишет журнал; возвращает полный путь к файлу.</summary>
    public string Write(JournalEntry entry, JournalSettings settings, DateTime timestamp)
    {
        var directory = PickDirectory(DirectoryCandidates(settings));
        var path = Path.Combine(directory, BuildFileName(settings, timestamp));
        File.WriteAllText(path, entry.ToText(), new UTF8Encoding(true));
        return path;
    }

    /// <summary>Автооткрытие журнала (настройка, ТЗ п. 3.11.2); ошибки открытия не прерывают работу.</summary>
    public static bool TryOpen(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return true;
        }
        catch
        {
            return false;
        }
    }
}
