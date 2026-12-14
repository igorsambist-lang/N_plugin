using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using NPlugin.Core.HeatLoss.Domain;

namespace NPlugin.UI.ViewModels;

/// <summary>Цвет сводки: 0 — 🟢, 1 — 🟡, 2 — 🔴, иначе прозрачный.</summary>
public class SeverityToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var severity = value is int i ? i : -1;
        switch (severity)
        {
            case 0: return new SolidColorBrush(Color.FromRgb(0x2E, 0xA3, 0x4A));
            case 1: return new SolidColorBrush(Color.FromRgb(0xE1, 0xA8, 0x00));
            case 2: return new SolidColorBrush(Color.FromRgb(0xD0, 0x30, 0x30));
            default: return Brushes.Transparent;
        }
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}

/// <summary>Румб → русская аббревиатура (пусто для null — ПР/ПТ/ВС/ФО/ПЛ/НСГ).</summary>
public class RumbToTextConverter : IValueConverter
{
    public static readonly RumbToTextConverter Instance = new RumbToTextConverter();

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return value is Rumb rumb ? rumb.ToRussian() : "";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
