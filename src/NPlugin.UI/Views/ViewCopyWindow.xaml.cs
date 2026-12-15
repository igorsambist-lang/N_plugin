using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.Views;

public partial class ViewCopyWindow : NPluginWindow
{
    public ViewCopyWindow()
    {
        InitializeComponent();
        VM = new ViewModels.ViewCopyViewModel();
        DataContext = VM;
    }

    public ViewModels.ViewCopyViewModel VM { get; }
}
