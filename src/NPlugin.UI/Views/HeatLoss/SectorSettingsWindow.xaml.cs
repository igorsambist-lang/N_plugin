using System.Windows;

namespace NPlugin.UI.Views.HeatLoss;

public partial class SectorSettingsWindow : Window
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
