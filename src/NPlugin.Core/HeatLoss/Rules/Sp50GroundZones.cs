using System;
using System.Collections.Generic;

namespace NPlugin.Core.HeatLoss.Rules;

/// <summary>Редакция СП 50 для пола/стены по грунту (ТЗ п. 3.9.1).</summary>
public enum Sp50Edition
{
    /// <summary>Новая редакция: без зонирования, общая площадь одной конструкцией (ПЛ / НСГ).</summary>
    New,

    /// <summary>Старая редакция (СП 50.13330.2012 с Изм. 2): деление на зоны I–IV.</summary>
    Old,
}

/// <summary>
/// Арифметика зонирования по грунту по старой редакции СП 50 (ТЗ п. 3.9.2): полосы по 2 м,
/// базовые сопротивления зон I–IV. Построение полос относительно контура здания — задача Revit-адаптера (этап 4).
/// </summary>
public static class Sp50GroundZones
{
    /// <summary>Ширина полос зон II–IV, м.</summary>
    public const double StripWidth = 2.0;

    /// <summary>Базовые сопротивления теплопередаче зон I–IV, (м²·°C)/Вт (СП 50.13330.2012 с Изм. 2).</summary>
    public static readonly double[] ZoneResistances = { 2.1, 4.3, 8.6, 14.2 };

    /// <summary>
    /// Зона (1–4) для точки на расстоянии distance от линии отсчёта (м).
    /// firstStripWidth — эффективная полоса вдоль контура здания для пола ниже уровня земли
    /// (равна половине средней высоты стен в грунте); для пола на уровне земли — 2 м.
    /// </summary>
    public static int ZoneAt(double distance, double firstStripWidth)
    {
        if (distance < firstStripWidth)
            return 1;

        var beyond = distance - firstStripWidth;
        var zone = 2 + (int)Math.Floor(beyond / StripWidth);
        if (zone > 4)
            zone = 4;
        return zone;
    }

    /// <summary>
    /// Разбивка отрезка длиной totalLength на зоны. Площадь зоны IV принимается по оставшейся площади
    /// (СП 50.13330.2012); зоны II–IV по 2 м после эффективной полосы.
    /// </summary>
    public static List<(int Zone, double Width)> Split(double totalLength, double firstStripWidth)
    {
        var result = new List<(int, double)>();
        if (totalLength <= 0.0)
            return result;

        var first = firstStripWidth > 0.0 ? firstStripWidth : StripWidth;
        var widths = new double[4];
        widths[0] = Math.Min(first, totalLength);
        var remaining = totalLength - widths[0];
        for (var i = 1; i < 3; i++)
        {
            widths[i] = Math.Min(StripWidth, Math.Max(remaining, 0.0));
            remaining -= widths[i];
        }

        widths[3] = Math.Max(remaining, 0.0);

        for (var i = 0; i < 4; i++)
        {
            if (widths[i] > 0.0)
                result.Add((i + 1, widths[i]));
        }

        return result;
    }

    /// <summary>Сопротивление теплопередаче зоны (1–4).</summary>
    public static double Resistance(int zone)
    {
        if (zone < 1 || zone > 4)
            throw new ArgumentOutOfRangeException(nameof(zone), zone, "Зона должна быть от 1 до 4.");
        return ZoneResistances[zone - 1];
    }
}
