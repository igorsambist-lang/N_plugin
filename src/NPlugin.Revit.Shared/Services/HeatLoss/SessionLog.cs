using System;
using System.Collections.Generic;

namespace NPlugin.Services;

/// <summary>
/// Журнал сессии окна: факты несоответствий, предупреждения, проблемные элементы.
/// По завершении/отмене расчёта превращается в файл журнала (ТЗ п. 3.11.1, 3.2.8).
/// </summary>
public class SessionLog
{
    public DateTime StartedUtc { get; } = DateTime.UtcNow;

    /// <summary>Факт несоответствий номера/имени (без результата действий, ТЗ п. 3.2.8).</summary>
    public List<string> Mismatches { get; } = new List<string>();

    /// <summary>Предупреждения (недоступные параметры, ошибки записи и т.п.).</summary>
    public List<string> Warnings { get; } = new List<string>();

    /// <summary>Проблемные элементы (без пространства, неоднозначные и т.д.).</summary>
    public List<string> Problems { get; } = new List<string>();

    /// <summary>Подтверждённые пользователем операции, зафиксированные после коммита транзакции.</summary>
    public List<string> AppliedOperations { get; } = new List<string>();

    public void Warn(string message)
    {
        Warnings.Add(message);
        NPlugin.Core.Log.Warn("HeatLoss: " + message);
    }
}
