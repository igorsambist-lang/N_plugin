using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.Views;

public partial class TableImportWindow : NPluginWindow
{
    public TableImportWindow()
    {
        InitializeComponent();
        VM = new ViewModels.TableImportViewModel();
        DataContext = VM;
    }

    public ViewModels.TableImportViewModel VM { get; }
}
