using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.Views;

public partial class RenameWindow : NPluginWindow
{
    public RenameWindow()
    {
        InitializeComponent();
        VM = new ViewModels.RenameViewModel();
        DataContext = VM;
    }

    public ViewModels.RenameViewModel VM { get; }
}
