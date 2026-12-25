namespace NPlugin.Core.HeatLoss.Domain;

/// <summary>Строка таблицы результатов теплопотерь (фиксированная структура, ТЗ п. 3.10.4 и Приложение 1).</summary>
public class ConstructionRow
{
    /// <summary>Порядковый номер строки (№, ТЗ п. 3.10.4).</summary>
    public int RowIndex { get; set; }

    /// <summary>Этаж / уровень.</summary>
    public string LevelName { get; set; }

    /// <summary>Номер помещения.</summary>
    public string RoomNumber { get; set; }

    /// <summary>Наименование помещения.</summary>
    public string RoomName { get; set; }

    /// <summary>Тип конструкции (НС1, ОК1, ПР1, ПЛ…).</summary>
    public string TypeCode { get; set; }

    /// <summary>Ориентация (румб); null для ПР/ПТ/ВС/ФО/ПЛ/НСГ (ТЗ п. 3.8.1).</summary>
    public Rumb? Orientation { get; set; }

    /// <summary>Количество одинаковых конструкций (тип + ориентация + размеры) в помещении.</summary>
    public int Count { get; set; }

    /// <summary>Размер A, м.</summary>
    public double A { get; set; }

    /// <summary>Размер B, м.</summary>
    public double B { get; set; }

    /// <summary>Площадь F, м². По умолчанию = A × B; для пола/стены по грунту задаётся явно (ТЗ п. 3.9).</summary>
    public double F { get; set; }

    /// <summary>Наименование конструкции: «Наружная стена», «Окно», «Дверь наружная»… (П7).</summary>
    public string ConstructionName { get; set; }

    /// <summary>Класс: «наружная» / «внутренняя» (по согласованной методике).</summary>
    public string ClassName { get; set; }

    /// <summary>Исходный тип АР (имя типа Revit) — для проверки сопоставления справочнику (П7).</summary>
    public string FamilyType { get; set; }

    /// <summary>Id элемента Revit — трассировка «призрачных» строк (П3/П7).</summary>
    public string SourceElementId { get; set; }

    /// <summary>Устойчивый идентификатор Space; номер помещения используется только для отображения.</summary>
    public string RoomInstanceId { get; set; }

    /// <summary>Идентификаторы помещений отображаемой группы; физический расчёт использует отдельные строки.</summary>
    public System.Collections.Generic.List<string> RoomInstanceIds { get; set; } = new System.Collections.Generic.List<string>();

    public string BoundaryId { get; set; }
    public BoundaryEnvironment? BoundaryEnvironment { get; set; }
    public ThermalRegime AdjacentRegime { get; set; } = ThermalRegime.Unknown;
    public string AdjacentZoneId { get; set; }
    public double? AdjacentTemperature { get; set; }
    public double? RoomTemperature { get; set; }
}
