using System.Windows;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.Views.HeatLoss;

public partial class SectorSettingsWindow : NPluginWindow
{
    public SectorSettingsWindow(ViewModels.SectorSettingsViewModel vm)
    {
        DataContext = vm;
        InitializeComponent();
        vm.RefreshRequested += () => Rose.Redraw();
    }

    private void OkClick(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }
}
