using System.Collections.Generic;

namespace NPlugin.Core.HeatLoss.Domain;

/// <summary>Результат синхронизации экспликации с моделью (сервис → UI, ТЗ п. 3.4).</summary>
public class ExplicationSyncResult
{
    public IReadOnlyList<RoomExplication> Rooms { get; set; } = new List<RoomExplication>();

    /// <summary>В модели есть пространства (иначе — предложение авторазмещения, ТЗ п. 3.2.2).</summary>
    public bool HasSpaces { get; set; }

    /// <summary>Название выбранной модели АР.</summary>
    public string ModelLabel { get; set; }

    /// <summary>Сводный статус: счётчики и помещения без пространства (пометка, не блокировка).</summary>
    public string Status { get; set; }

    /// <summary>Число проблемных помещений (без пространства).</summary>
    public int ProblemsCount { get; set; }

    /// <summary>Помещений без пространства (кнопка авторазмещения видна, пока значение > 0, ТЗ п. 3.2.2).</summary>
    public int RoomsWithoutSpaces { get; set; }

    /// <summary>Модель АР найдена (иначе — предложение выбрать модель).</summary>
    public bool ModelFound { get; set; } = true;
}
