using System.Linq;
using System.Windows;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.Views.HeatLoss;

public partial class LevelSelectionWindow : NPluginWindow
{
    public LevelSelectionWindow(ViewModels.LevelSelectionViewModel vm)
    {
        DataContext = vm;
        InitializeComponent();
    }

    private void OkClick(object sender, RoutedEventArgs e)
    {
        var vm = (ViewModels.LevelSelectionViewModel)DataContext;
        if (!vm.Levels.Any(l => l.IsSelected))
        {
            MessageBox.Show(this, "Выберите хотя бы один уровень.", "N Plugin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        DialogResult = true;
        Close();
    }
}
