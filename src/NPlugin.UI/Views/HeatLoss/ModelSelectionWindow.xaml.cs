using System.Windows;

namespace NPlugin.UI.Views.HeatLoss;

public partial class ModelSelectionWindow : Window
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
