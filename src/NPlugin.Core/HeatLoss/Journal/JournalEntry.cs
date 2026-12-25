using System;
using System.Collections.Generic;
using System.Text;

namespace NPlugin.Core.HeatLoss.Journal;

/// <summary>Запись журнала: время, область, счётчики, проблемные, предупреждения, несоответствия (факт), факт отмены (ТЗ п. 3.11.1).</summary>
public class JournalEntry
{
    public DateTime StartedUtc { get; set; }
    public DateTime FinishedUtc { get; set; }

    /// <summary>Описание области анализа.</summary>
    public string Scope { get; set; }

    public int SpacesTotal { get; set; }
    public int SpacesDone { get; set; }
    public int ConstructionsDone { get; set; }
    public int WarningsCount { get; set; }

    /// <summary>Краткие строки проблемных элементов (тип + сообщение).</summary>
    public List<string> Problems { get; } = new List<string>();

    /// <summary>Факт несоответствий номера/имени пространства (без результата действий, ТЗ п. 3.2.8).</summary>
    public List<string> Mismatches { get; } = new List<string>();

    /// <summary>Тексты предупреждений (не только счётчик).</summary>
    public List<string> Warnings { get; } = new List<string>();

    /// <summary>Применённые операции подготовки модели: время, пользователь, тип и устойчивые Id.</summary>
    public List<string> AppliedOperations { get; } = new List<string>();

    /// <summary>Расчёт отменён пользователем — частичные результаты отброшены (ТЗ п. 3.10.6).</summary>
    public bool Cancelled { get; set; }

    public string ToText()
    {
        var sb = new StringBuilder();
        sb.AppendLine("Журнал расчёта теплопотерь (N Plugin)");
        sb.AppendLine("Начало: " + StartedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"));
        sb.AppendLine("Окончание: " + FinishedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"));
        sb.AppendLine("Область: " + (Scope ?? "—"));
        sb.AppendLine("Пространств обработано: " + SpacesDone + " из " + SpacesTotal);
        sb.AppendLine("Конструкций проанализировано: " + ConstructionsDone);
        sb.AppendLine("Предупреждений: " + WarningsCount);
        foreach (var warning in Warnings)
            sb.AppendLine("- " + warning);

        sb.AppendLine("Применённые операции подготовки: " + AppliedOperations.Count);
        foreach (var operation in AppliedOperations)
            sb.AppendLine("- " + operation);

        sb.AppendLine("Несоответствия (факт): " + Mismatches.Count);
        foreach (var mismatch in Mismatches)
            sb.AppendLine("- " + mismatch);

        sb.AppendLine("Проблемные элементы: " + Problems.Count);
        foreach (var problem in Problems)
            sb.AppendLine("- " + problem);

        if (Cancelled)
            sb.AppendLine("ОТМЕНЕНО ПОЛЬЗОВАТЕЛЕМ — частичные результаты отброшены.");

        return sb.ToString();
    }
}
