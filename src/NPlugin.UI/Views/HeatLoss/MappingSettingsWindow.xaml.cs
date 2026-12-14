using System.Windows;
using NPlugin.Core.HeatLoss.Settings;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.Views.HeatLoss;

public partial class MappingSettingsWindow : NPluginWindow
{
    private readonly ParameterMapping _defaults = new ParameterMapping();

    public MappingSettingsWindow(ParameterMapping mapping)
    {
        DataContext = mapping;
        InitializeComponent();
    }

    private void ResetClick(object sender, RoutedEventArgs e)
    {
        var mapping = (ParameterMapping)DataContext;
        mapping.TemperatureParam = _defaults.TemperatureParam;
        mapping.VentilationParam = _defaults.VentilationParam;
        mapping.CornerParam = _defaults.CornerParam;
    }

    private void OkClick(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }
}
