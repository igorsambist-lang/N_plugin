using System;
using System.Windows;
using NPlugin.Core;
using NPlugin.UI.Infrastructure;
using NPlugin.Updater.Services;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Updater;

public partial class MainWindow : NPluginWindow
{
    private readonly UpdateExecutor _executor = new UpdateExecutor();
    private bool _busy;

    public MainWindow()
    {
        InitializeComponent();
        _executor.LogLine += AddLog;
        ServerUrlBox.Text = UpdaterConfig.Load(Paths.ConfigPath).ServerUrl;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var local = LocalVersion.Read(Paths.VersionPath);
        VersionLabel.Text = Loc.Format("Upd_VersionLabel", local ?? Loc.Get("Upd_NotInstalled"));
        _ = RunCheckAsync(false);
    }

    private void AddLog(string message)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            LogList.Items.Insert(0, $"{DateTime.Now:HH:mm:ss}  {message}");
            Log.Info(message);
        }));
    }

    private void SaveConfigClick(object sender, RoutedEventArgs e)
    {
        var config = UpdaterConfig.Load(Paths.ConfigPath);
        config.ServerUrl = ServerUrlBox.Text.Trim();
        config.Save(Paths.ConfigPath);
        AddLog(Loc.Get("Upd_SettingsSaved"));
    }

    private void CheckClick(object sender, RoutedEventArgs e)
    {
        _ = RunCheckAsync(false);
    }

    private void UpdateClick(object sender, RoutedEventArgs e)
    {
        _ = RunCheckAsync(true);
    }

    private async System.Threading.Tasks.Task RunCheckAsync(bool install)
    {
        if (_busy)
            return;

        _busy = true;
        UpdateButton.IsEnabled = false;
        StatusLabel.Text = install ? Loc.Get("Upd_Installing") : Loc.Get("Upd_Checking");
        try
        {
            var result = await _executor.CheckAndInstallAsync(install);
            StatusLabel.Text = result.Message;
            VersionLabel.Text = Loc.Format("Upd_VersionLabel", (result.Updated ? result.ServerVersion : result.LocalVersion) ?? "—");

            if (result.UpdateAvailable && !result.Updated && !result.Deferred)
                UpdateButton.IsEnabled = true;
        }
        finally
        {
            _busy = false;
        }
    }
}
