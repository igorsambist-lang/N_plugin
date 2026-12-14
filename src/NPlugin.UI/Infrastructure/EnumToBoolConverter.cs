using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace NPlugin.UI.Infrastructure;

/// <summary>Для RadioButton по enum: IsChecked = (значение == параметру); ConvertBack возвращает параметр при установке.</summary>
public class EnumToBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value == null || parameter == null)
            return false;

        var parameterValue = parameter is string name
            ? Enum.Parse(value.GetType(), name)
            : parameter;
        return value.Equals(parameterValue);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (!(value is bool isChecked) || !isChecked || parameter == null)
            return Binding.DoNothing;

        return parameter is string name ? Enum.Parse(targetType, name) : parameter;
    }
}
