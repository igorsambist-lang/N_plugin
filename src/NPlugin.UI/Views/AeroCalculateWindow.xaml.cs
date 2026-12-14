using System.Windows;

namespace NPlugin.UI.Views;

public partial class AeroCalculateWindow : Window
{
    public ViewModels.AeroCalculateViewModel VM { get; }

    public AeroCalculateWindow(ViewModels.AeroCalculateViewModel vm)
    {
        InitializeComponent();
        VM = vm;
        DataContext = vm;
        vm.CloseRequested += () => DialogResult = true;
    }
}
