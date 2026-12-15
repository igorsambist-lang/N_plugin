using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.Views;

public partial class ScheduleExportWindow : NPluginWindow
{
    public ScheduleExportWindow()
    {
        InitializeComponent();
        VM = new ViewModels.ScheduleExportViewModel();
        DataContext = VM;
    }

    public ViewModels.ScheduleExportViewModel VM { get; }
}
