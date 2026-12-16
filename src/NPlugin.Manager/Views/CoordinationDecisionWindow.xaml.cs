using NPlugin.UI.Infrastructure;

namespace NPlugin.Manager.Views;

public partial class CoordinationDecisionWindow : NPluginWindow
{
    public CoordinationDecisionWindow()
    {
        InitializeComponent();
        DataContext = new ViewModels.CoordinationDecisionQueueViewModel();
    }
}
