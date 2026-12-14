using System.Windows;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.Views.HeatLoss;

public partial class ModelSelectionWindow : NPluginWindow
{
    public ModelSelectionWindow(ViewModels.ModelSelectionViewModel vm)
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
