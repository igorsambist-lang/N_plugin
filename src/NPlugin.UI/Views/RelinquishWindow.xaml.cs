using System.Windows;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.Views;

public partial class RelinquishWindow : NPluginWindow
{
    public ViewModels.RelinquishViewModel VM { get; }

    public RelinquishWindow()
    {
        InitializeComponent();
        VM = new ViewModels.RelinquishViewModel();
        DataContext = VM;
    }
}
