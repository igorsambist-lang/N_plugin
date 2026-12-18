using System.ComponentModel;
using System.Linq;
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

    private async void InstallNwcExportersClick(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { DataContext: RevitVersionRowVm row } button ||
            !int.TryParse(row.Year, out var year)) return;
        var configuration = System.IO.Path.Combine(NPlugin.Core.Paths.BaseDir, "nwc-installer-source.txt");
        var source = System.IO.File.Exists(configuration) ? System.IO.File.ReadAllText(configuration).Trim() : "";
        bool HasPackage(string directory) => System.IO.Directory.Exists(directory) &&
            (System.IO.File.Exists(System.IO.Path.Combine(directory, row.Year, "Setup.exe")) ||
             System.IO.Directory.EnumerateFiles(directory, "Autodesk_Navisworks_Exporters_" + row.Year + "*.sfx.exe").Any());
        if (!HasPackage(source))
        {
            using var picker = new System.Windows.Forms.FolderBrowserDialog { Description = "Папка с установщиками Autodesk Navisworks Exporters " + row.Year };
            if (picker.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
            source = picker.SelectedPath;
            if (!HasPackage(source))
            {
                MessageBox.Show(this, "В папке не найден установщик для Revit " + row.Year + ".");
                return;
            }
            System.IO.File.WriteAllText(configuration, source);
        }
        button.IsEnabled = false;
        try
        {
            var script = System.IO.Path.Combine(System.AppContext.BaseDirectory, "install-nwc-exporters.ps1");
            var start = new System.Diagnostics.ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
            foreach (var argument in new[] { "-NoProfile", "-File", script, "-Source", source, "-Year", year.ToString() })
                start.ArgumentList.Add(argument);
            using var process = System.Diagnostics.Process.Start(start);
            await process.WaitForExitAsync();
            VM.RefreshAll();
            MessageBox.Show(this, row.IsNwcExporterInstalled
                ? "Экспортёр NWC для Revit " + row.Year + " установлен. Перезапустите Revit, если он открыт."
                : "Установка NWC для Revit " + row.Year + " не подтверждена. Код установщика: " + process.ExitCode + ".",
                "Экспортёры NWC", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (System.Exception ex) { MessageBox.Show(this, ex.Message, "Экспортёры NWC"); }
        finally { button.IsEnabled = true; }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        VM.Initialize(App.IsSetupMode);
    }
}
