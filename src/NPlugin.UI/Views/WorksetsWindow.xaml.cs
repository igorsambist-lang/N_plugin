using System.Windows;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.Views;

public partial class WorksetsWindow : NPluginWindow
{
    public ViewModels.WorksetsViewModel VM { get; }

    public WorksetsWindow()
    {
        InitializeComponent();
        VM = new ViewModels.WorksetsViewModel();
        DataContext = VM;
    }
}
