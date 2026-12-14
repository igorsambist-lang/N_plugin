using System.Windows;
using NPlugin.Manager.ViewModels;
using NPlugin.UI.Infrastructure;

namespace NPlugin.Manager;

public partial class MainWindow : NPluginWindow
{
    public ManagerMainViewModel VM { get; }

    public MainWindow()
    {
        InitializeComponent();
        VM = new ManagerMainViewModel();
        DataContext = VM;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        VM.Initialize(App.IsSetupMode);
        VM.Log("N Plugin Manager started.");
        _ = VM.Updates.CheckAsync();
    }
}
