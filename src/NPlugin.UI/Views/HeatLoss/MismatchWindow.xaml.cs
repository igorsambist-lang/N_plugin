using System.Windows;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.Views.HeatLoss;

public partial class MismatchWindow : NPluginWindow
{
    public MismatchWindow(ViewModels.MismatchViewModel vm)
    {
        DataContext = vm;
        InitializeComponent();
    }

    private void UpdateAllClick(object sender, RoutedEventArgs e)
    {
        ((ViewModels.MismatchViewModel)DataContext).Resolve(ViewModels.MismatchResolution.UpdateAll);
        DialogResult = true;
        Close();
    }

    private void UpdateSelectedClick(object sender, RoutedEventArgs e)
    {
        ((ViewModels.MismatchViewModel)DataContext).Resolve(ViewModels.MismatchResolution.UpdateSelected);
        DialogResult = true;
        Close();
    }

    private void KeepAllClick(object sender, RoutedEventArgs e)
    {
        ((ViewModels.MismatchViewModel)DataContext).Resolve(ViewModels.MismatchResolution.KeepAll);
        DialogResult = true;
        Close();
    }
}
