using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using NPlugin.Core.Localization;

namespace NPlugin.UI.Infrastructure;

/// <summary>
/// Базовый UserControl плагина: подключает NPluginTheme при разборе XAML,
/// включая шаблоны DataTemplate внутри окон.
/// </summary>
public class NPluginUserControl : UserControl
{
    private static readonly Uri ThemeUri = new Uri("/NPlugin.UI;component/Themes/NPluginTheme.xaml", UriKind.Relative);
    private static readonly Lazy<ResourceDictionary> Theme = new Lazy<ResourceDictionary>(
        () => new ResourceDictionary { Source = ThemeUri });

    public NPluginUserControl()
    {
        EnsureTheme();
        SetBinding(FlowDirectionProperty, new Binding(nameof(LocalizationManager.IsRightToLeft))
        {
            Source = LocalizationManager.Instance,
            Converter = NPluginWindow.FlowDirectionConverter.Instance,
        });
        Initialized += (s, e) => EnsureTheme();
    }

    private void EnsureTheme()
    {
        foreach (var dict in Resources.MergedDictionaries)
        {
            if (dict.Source == ThemeUri)
                return;
        }

        Resources.MergedDictionaries.Insert(0, Theme.Value);
    }
}
