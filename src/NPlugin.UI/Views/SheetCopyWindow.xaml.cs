using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.Views;

public partial class SheetCopyWindow : NPluginWindow
{
    public SheetCopyWindow()
    {
        InitializeComponent();
        VM = new ViewModels.SheetCopyViewModel();
        DataContext = VM;
    }

    public ViewModels.SheetCopyViewModel VM { get; }
}
