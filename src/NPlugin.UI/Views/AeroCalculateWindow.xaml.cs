using System.Windows;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.Views;

public partial class AeroCalculateWindow : NPluginWindow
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
