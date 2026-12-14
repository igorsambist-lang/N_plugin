using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace NPlugin.UI.Infrastructure;

/// <summary>bool → FontWeight (true = Bold).</summary>
public class BoolToBoldConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is bool b && b ? FontWeights.Bold : FontWeights.Normal;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is FontWeight w && w == FontWeights.Bold;
}

/// <summary>Инвертированная видимость: видимо, когда false.</summary>
public class InverseToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is bool b && b ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is Visibility v && v == Visibility.Collapsed;
}
