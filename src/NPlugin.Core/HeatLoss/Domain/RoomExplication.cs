namespace NPlugin.Core.HeatLoss.Domain;

/// <summary>Строка экспликации помещения (на основе пространства, ТЗ п. 3.4).</summary>
public class RoomExplication
{
    /// <summary>Стабильный идентификатор пространства (UniqueId) — ключ связи с моделью.</summary>
    public string SpaceId { get; set; }

    public string LevelName { get; set; }

    /// <summary>Номер помещения (привязан однократно от помещения, далее проверяется).</summary>
    public string Number { get; set; }

    /// <summary>Наименование помещения.</summary>
    public string Name { get; set; }

    /// <summary>Температура внутри помещения, °C (пользовательский ввод).</summary>
    public double? Temperature { get; set; }

    /// <summary>Вентиляция, м³. По умолчанию 0 — валидное значение (ТЗ п. 3.3.4).</summary>
    public double Ventilation { get; set; }

    /// <summary>Угловое помещение (автоопределение, пользователь может подправить).</summary>
    public bool IsCorner { get; set; }

    /// <summary>Заполнена температура — условие разблокировки «Далее» с вкладки 1.</summary>
    public bool IsComplete => Temperature.HasValue;
}
