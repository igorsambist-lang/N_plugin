using NPlugin.UI.Infrastructure;
using NPlugin.UI.ViewModels;

namespace NPlugin.UI.Views;

public partial class SmartDimensionWindow : NPluginWindow
{
    public SmartDimensionWindow(SmartDimensionViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        Loaded += (sender, args) => viewModel.RequestLoad();
        Closing += (sender, args) => { if (viewModel.Busy) { viewModel.CancelCommand.Execute(null); args.Cancel = true; } };
    }
}
