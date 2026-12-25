using System.Windows;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.Views.HeatLoss;

public partial class SpacePreparationWindow : NPluginWindow
{
    public SpacePreparationWindow(ViewModels.SpacePreparationViewModel vm)
    {
        DataContext = vm;
        InitializeComponent();
    }

    private void ApplyClick(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }
}
