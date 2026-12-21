using System.Windows;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.Views;

public partial class TagSolverWindow : NPluginWindow
{
    public ViewModels.TagSolverViewModel VM { get; }

    public TagSolverWindow(ViewModels.TagSolverViewModel vm)
    {
        InitializeComponent();
        VM = vm;
        DataContext = vm;
        vm.CloseRequested += Close;
        Loaded += (s, e) => vm.RequestLoad();
        Closing += (s, e) => { if (vm.PlanOnly && vm.Busy) { vm.CancelCommand.Execute(null); e.Cancel = true; } };
    }
}
