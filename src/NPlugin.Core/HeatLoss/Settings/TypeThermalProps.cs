namespace NPlugin.Core.HeatLoss.Settings;

/// <summary>Тепловые параметры типа конструкции для расчётного модуля (СП 50).</summary>
public class TypeThermalProps
{
    /// <summary>Сопротивление теплопередаче R, м²·°C/Вт.</summary>
    public double R { get; set; } = 1.0;

    /// <summary>Коэффициент положения n (null — 1).</summary>
    public double? N { get; set; }

    /// <summary>Ключ добавки на открывание наружных дверей (heatloss.DOORS).</summary>
    public string Door { get; set; }

    /// <summary>Устаревшее поле профиля; температура хранится у физической границы.</summary>
    [System.Obsolete("Используйте ThermalBoundary.AdjacentTemperatureC.")]
    public double? TAdj { get; set; }
}
