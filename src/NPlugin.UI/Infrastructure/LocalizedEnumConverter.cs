using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.UI.Infrastructure;

public sealed class LocalizedEnumConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value == null ? string.Empty : Loc.Get((parameter as string ?? string.Empty) + value);
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => DependencyProperty.UnsetValue;
}
