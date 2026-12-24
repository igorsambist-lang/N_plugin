using NPlugin.Core.Coordination;
using NPlugin.UI.Infrastructure;

namespace NPlugin.Manager.Views;

public partial class ClashAnalysisWindow : NPluginWindow
{
    public ClashAnalysisWindow(CoordinationTask task, CoordinationTaskStore tasks, ViewModels.ClashAnalysisViewModel viewModel = null)
    {
        InitializeComponent();
        DataContext = viewModel ?? new ViewModels.ClashAnalysisViewModel(task, tasks);
        Closed += (_, __) => (DataContext as ViewModels.ClashAnalysisViewModel)?.Dispose();
    }
}
