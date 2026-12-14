using System.Windows;

namespace NPlugin.UI.Views;

public partial class TagSolverWindow : Window
{
    public ViewModels.TagSolverViewModel VM { get; }

    public TagSolverWindow(ViewModels.TagSolverViewModel vm)
    {
        InitializeComponent();
        VM = vm;
        DataContext = vm;
        vm.CloseRequested += Close;
        Loaded += (s, e) => vm.RequestLoad();
    }
}
