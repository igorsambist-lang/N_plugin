namespace NPlugin.Core.HeatLoss.Domain;

public enum ProblemKind
{
    NoSpace,
    Unclassified,
    NoAdjacentSpace,
    NoTemperature,
    UnapprovedType,
    Mismatch,
    AmbiguousGround,
    NorthMissing,
    /// <summary>Пространство без границ (П5).</summary>
    NoBoundary,
    /// <summary>Пространство ОВиК без помещения АР (П5).</summary>
    NoArRoom,
    Other,
}

/// <summary>Проблемный элемент (ТЗ п. 3.10.8): пометка, не блокировка.</summary>
public class ProblemItem
{
    public ProblemKind Kind { get; set; }

    public string Message { get; set; }

    /// <summary>Стабильный идентификатор элемента в модели (UniqueId) — для перехода «Показать в Revit».</summary>
    public string ElementId { get; set; }
    public string ZoneId { get; set; }

    /// <summary>Номер помещения, к которому относится проблема (если применимо).</summary>
    public string RoomNumber { get; set; }

    /// <summary>Статус «решено» по кнопке «Обновить» на вкладке «Теплопотери».</summary>
    public bool Resolved { get; set; }
}
