using System.ComponentModel;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.Views;

public partial class ParametrizationWindow : NPluginWindow
{
    public ParametrizationWindow()
    {
        InitializeComponent();
        VM = new ViewModels.ParametrizationViewModel();
        DataContext = VM;
    }

    public ViewModels.ParametrizationViewModel VM { get; }

    protected override void OnClosing(CancelEventArgs e)
    {
        VM.Persist();
        base.OnClosing(e);
    }
}
