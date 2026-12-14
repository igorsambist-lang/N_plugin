using System.Windows;

namespace NPlugin.UI.Views.HeatLoss;

public partial class SpaceTransferWindow : Window
{
    public SpaceTransferWindow(ViewModels.SpaceTransferViewModel vm)
    {
        DataContext = vm;
        InitializeComponent();
    }

    private void OkClick(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }
}
