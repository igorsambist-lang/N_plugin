using System.Windows;

namespace NPlugin.UI.Views;

public partial class AeroAddParamsWindow : Window
{
    public ViewModels.AeroAddParamsViewModel VM { get; }

    public AeroAddParamsWindow(ViewModels.AeroAddParamsViewModel vm)
    {
        InitializeComponent();
        VM = vm;
        DataContext = vm;
        vm.CloseRequested += () => DialogResult = true;
    }
}
