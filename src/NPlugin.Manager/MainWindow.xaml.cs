using System.ComponentModel;
using System.Windows;
using NPlugin.Manager.ViewModels;
using NPlugin.UI.Infrastructure;

namespace NPlugin.Manager;

public partial class MainWindow : NPluginWindow
{
    public ManagerMainViewModel VM { get; }
    public bool AllowRealClose { get; set; }

    public MainWindow()
    {
        InitializeComponent();
        VM = new ManagerMainViewModel();
        DataContext = VM;
    }

    public void ShowFromTray(string page = null, bool checkUpdates = false)
    {
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;

        Activate();
        Topmost = true;
        Topmost = false;

        if (!string.IsNullOrEmpty(page))
            VM.SelectPage(page);
        if (checkUpdates)
            _ = VM.Updates.CheckAsync();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowRealClose)
        {
            e.Cancel = true;
            Hide();
            if (Application.Current is App app)
                app.NotifyHiddenToTray();
            return;
        }

        base.OnClosing(e);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        VM.Initialize(App.IsSetupMode);
        VM.Log("N Plugin Manager started.");
        _ = VM.Updates.CheckAsync();
    }
}
