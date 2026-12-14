using System.Windows;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.Views;

public partial class CalcsWindow : NPluginWindow
{
    public CalcsWindow(ViewModels.CalcsViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
    }
}
