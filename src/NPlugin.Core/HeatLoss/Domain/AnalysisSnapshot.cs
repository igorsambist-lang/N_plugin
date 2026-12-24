using System;
using System.Collections.Generic;

namespace NPlugin.Core.HeatLoss.Domain;

/// <summary>Счётчики итоговой сводки (ТЗ п. 3.10.7).</summary>
public class AnalysisSummary
{
    public int SpacesTotal { get; set; }
    public int SpacesDone { get; set; }
    public int ConstructionsDone { get; set; }
    public int ProblemsCount { get; set; }

    /// <summary>Есть критичные пропуски (красная сводка).</summary>
    public bool HasErrors { get; set; }

    /// <summary>Расчёт отменён пользователем — частичные результаты отброшены (ТЗ п. 3.10.6).</summary>
    public bool Cancelled { get; set; }

    /// <summary>Суммарные теплопотери по области расчёта, кВт (расчётный модуль СП 50; null — расчёт не выполнялся).</summary>
    public double? LossesTotalKw { get; set; }

    /// <summary>Признак старых снимков с демонстрационными R; новый подтверждённый расчёт такие значения не подставляет.</summary>
    public bool LossesUsedDefaults { get; set; }

    /// <summary>Цветовая индикация сводки: 0 — 🟢 всё успешно, 1 — 🟡 предупреждения, 2 — 🔴 ошибки.</summary>
    public int Severity
    {
        get
        {
            if (HasErrors) return 2;
            if (ProblemsCount > 0) return 1;
            return 0;
        }
    }
}

/// <summary>Неизменяемый результат расчёта: таблица строк + сводка + проблемные элементы.</summary>
public class AnalysisSnapshot
{
    public DateTime CreatedUtc { get; set; }

    public AnalysisScope Scope { get; set; }

    public IReadOnlyList<ConstructionRow> Rows { get; set; } = new List<ConstructionRow>();

    /// <summary>Несгруппированные физические границы для теплового расчёта и повторной проверки.</summary>
    public IReadOnlyList<ConstructionRow> PhysicalRows { get; set; } = new List<ConstructionRow>();

    /// <summary>Уникальные 3D-участки с gross/net/opening union, источниками и ревизиями геометрии.</summary>
    public IReadOnlyList<PhysicalBoundarySnapshot> PhysicalBoundaries { get; set; } = new List<PhysicalBoundarySnapshot>();

    public IReadOnlyList<ProblemItem> Problems { get; set; } = new List<ProblemItem>();

    /// <summary>Неутверждённые типы: отображаемое имя → число конструкций (логика B, ТЗ п. 3.5.6).</summary>
    public IReadOnlyDictionary<string, int> UnapprovedTypes { get; set; } = new Dictionary<string, int>();

    public AnalysisSummary Summary { get; set; } = new AnalysisSummary();
}
