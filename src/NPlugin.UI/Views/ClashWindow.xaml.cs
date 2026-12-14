using System.Windows;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.Views;

public partial class ClashWindow : NPluginWindow
{
    public ViewModels.ClashViewModel VM { get; }

    public ClashWindow()
    {
        InitializeComponent();
        VM = new ViewModels.ClashViewModel();
        DataContext = VM;
    }
}
