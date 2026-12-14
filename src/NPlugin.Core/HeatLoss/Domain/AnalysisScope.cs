using System.Collections.Generic;

namespace NPlugin.Core.HeatLoss.Domain;

public enum AnalysisScopeKind
{
    SingleSpace,
    Level,
    WholeModel,
}

/// <summary>Область анализа на вкладке «Теплопотери» (ТЗ п. 3.10.1).</summary>
public class AnalysisScope
{
    public AnalysisScopeKind Kind { get; set; }

    /// <summary>Уровень (для Kind = Level).</summary>
    public string LevelName { get; set; }

    /// <summary>Идентификатор пространства (для Kind = SingleSpace).</summary>
    public string SpaceId { get; set; }

    /// <summary>Отображаемое имя пространства (журнал, сводка).</summary>
    public string SpaceLabel { get; set; }

    /// <summary>Идентификаторы выбранных в модели пространств (для Kind = SingleSpace).</summary>
    public List<string> SpaceIds { get; set; }

    /// <summary>Количество пространств в области (для предпросмотра состава).</summary>
    public int SpaceCount { get; set; }

    public string DisplayName
    {
        get
        {
            switch (Kind)
            {
                case AnalysisScopeKind.SingleSpace: return "Пространство: " + (SpaceLabel ?? SpaceId ?? "—");
                case AnalysisScopeKind.Level: return "Этаж: " + (LevelName ?? "");
                case AnalysisScopeKind.WholeModel: return "Вся модель";
                default: return "";
            }
        }
    }
}
