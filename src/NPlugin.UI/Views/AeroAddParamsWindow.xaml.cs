using System.Windows;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.Views;

public partial class AeroAddParamsWindow : NPluginWindow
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
