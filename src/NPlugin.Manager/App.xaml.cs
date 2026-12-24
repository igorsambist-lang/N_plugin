using System;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows;
using NPlugin.Core;
using NPlugin.Core.Localization;
using NPlugin.Manager.Services;
using NPlugin.Manager.ViewModels;

namespace NPlugin.Manager;

public partial class App : Application
{
    private const string MutexName = "Local\\NPluginManager.SingleInstance";
    private const string ShowEventName = "Local\\NPluginManager.Show";
    private const string ExitEventName = "Local\\NPluginManager.Exit";

    private Mutex _mutex;
    private EventWaitHandle _showEvent;
    private EventWaitHandle _exitEvent;
    private MainWindow _mainWindow;
    private ManagerTrayService _tray;
    private ManagerSettings _settings;
    private string _notifiedVersion;
    private bool _realExit;

    public static bool IsSetupMode { get; private set; }
    public static bool StartMinimized { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        var args = e.Args ?? Array.Empty<string>();
        var previewProbe = args.ToList().IndexOf("--render-clash-preview-probe");
        if (previewProbe >= 0 && previewProbe + 1 < args.Length)
        {
            base.OnStartup(e);
            try { Views.ClashSchematicPreviewWindow.RenderProbe(args[previewProbe + 1]); Shutdown(0); }
            catch (Exception ex) { Console.Error.WriteLine(ex); Shutdown(2); }
            return;
        }
        var uiProbe = args.ToList().IndexOf("--clash-analysis-ui-probe");
        if (uiProbe >= 0 && uiProbe + 2 < args.Length)
        {
            base.OnStartup(e);
            try
            {
                var result = ClashAnalysisUiProbe.Run(int.Parse(args[uiProbe + 1], CultureInfo.InvariantCulture), args[uiProbe + 2]);
                System.IO.File.WriteAllText(args[uiProbe + 2] + ".json", Json.Serialize(result));
                Console.WriteLine(Json.Serialize(result));
                Shutdown(0);
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); Shutdown(2); }
            return;
        }
        var policyProbe = args.ToList().IndexOf("--priority-policy-editor-probe");
        if (policyProbe >= 0 && policyProbe + 1 < args.Length)
        {
            base.OnStartup(e);
            try { Views.PriorityPolicyEditorWindow.RenderProbe(args[policyProbe + 1]); Shutdown(0); }
            catch (Exception ex) { Console.Error.WriteLine(ex); Shutdown(2); }
            return;
        }
        var bcfProbe = args.ToList().IndexOf("--clash-analysis-bcf-probe");
        if (bcfProbe >= 0 && bcfProbe + 2 < args.Length)
        {
            base.OnStartup(e);
            try
            {
                var result = ClashAnalysisBcfProbe.Run(args[bcfProbe + 1], args[bcfProbe + 2]);
                System.IO.File.WriteAllText(System.IO.Path.Combine(args[bcfProbe + 1], "probe.json"), Json.Serialize(result));
                Console.WriteLine(Json.Serialize(result));
                Shutdown(result.Valid ? 0 : 2);
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); Shutdown(2); }
            return;
        }
        var isExit = HasArg(args, "--exit");
        IsSetupMode = HasArg(args, "--setup");
        var isUpdates = HasArg(args, "--updates");
        StartMinimized = HasArg(args, "--minimized");
        var startPage = IsSetupMode ? "plugins" : HasArg(args, "--tasks") ? "tasks" : null;

        _mutex = new Mutex(true, MutexName, out var createdNew);
        if (!createdNew)
        {
            SignalRunningInstance(isExit ? ExitEventName : ShowEventName);
            _mutex.Dispose();
            _mutex = null;
            Shutdown();
            return;
        }

        if (isExit)
        {
            _mutex.Dispose();
            _mutex = null;
            Shutdown();
            return;
        }

        Paths.EnsureBaseDirs();
        Log.Init(System.IO.Path.Combine(Paths.LogsDir, "manager.log"));
        LocalizationManager.Instance.Initialize(CultureInfo.CurrentUICulture.Name);

        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        _exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);
        StartIpcListener(_showEvent, () => Dispatcher.Invoke(() => ShowMainWindow(startPage, isUpdates)));
        StartIpcListener(_exitEvent, () => Dispatcher.Invoke(ExitApplication));

        _tray = new ManagerTrayService();
        _tray.OpenRequested += () => Dispatcher.Invoke(() => ShowMainWindow());
        _tray.CheckUpdatesRequested += () => Dispatcher.Invoke(() => ShowMainWindow("updates", checkUpdates: true));
        _tray.ExitRequested += () => Dispatcher.Invoke(ExitApplication);

        _settings = ManagerSettings.Load();
        _tray.AutostartChanged += enabled =>
        {
            _settings.AutostartPreferenceSaved = true;
            _settings.Save();
        };
        EnsureDefaultAutostart();

        _mainWindow = new MainWindow();
        _mainWindow.VM.Updates.PropertyChanged += OnUpdatesPropertyChanged;

        Log.Info("N Plugin Manager started.");
        _ = _mainWindow.VM.Updates.CheckAsync();
        RemoteExportWorker.Default.Start();
        CoordinationBackgroundWorker.Default.Start();

        if (!StartMinimized)
            ShowMainWindow(startPage);
    }

    private void EnsureDefaultAutostart()
    {
        if (_settings.AutostartPreferenceSaved)
        {
            _tray.SetAutostartChecked(ManagerTrayService.IsAutostartEnabled());
            return;
        }

        try
        {
            if (!ManagerTrayService.IsAutostartEnabled())
                ManagerTrayService.SetAutostartEnabled(true);
            _tray.SetAutostartChecked(ManagerTrayService.IsAutostartEnabled());
            Log.Info("Autostart enabled by default.");
        }
        catch (Exception ex)
        {
            Log.Warn("Cannot enable default autostart: " + ex.Message);
        }
        finally
        {
            _settings.AutostartPreferenceSaved = true;
            _settings.Save();
        }
    }

    private void OnUpdatesPropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(UpdatesViewModel.CanInstallUpdate) || _mainWindow == null)
            return;

        var updates = _mainWindow.VM.Updates;
        if (!updates.CanInstallUpdate || updates.IsBusy || _mainWindow.IsVisible)
            return;

        var version = updates.LatestVersion;
        if (string.IsNullOrEmpty(version) || version == "—" || version == _notifiedVersion)
            return;

        _notifiedVersion = version;
        _tray?.ShowBalloon(Loc.Get("Manager_Title"), Loc.Format("Tray_UpdateAvailable", version));
    }

    public void ShowMainWindow(string page = null, bool checkUpdates = false)
    {
        _mainWindow?.ShowFromTray(page, checkUpdates);
    }

    public void NotifyHiddenToTray()
    {
        _tray?.NotifyHiddenToTray();
        Log.Info("Manager window hidden to system tray.");
    }

    public void ExitApplication()
    {
        if (_realExit)
            return;

        _realExit = true;
        Log.Info("Manager exiting.");
        _tray?.Dispose();
        if (_mainWindow != null)
        {
            _mainWindow.AllowRealClose = true;
            _mainWindow.Close();
        }
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        CoordinationBackgroundWorker.Default.Dispose();
        RemoteExportWorker.Default.Dispose();
        _showEvent?.Dispose();
        _exitEvent?.Dispose();
        if (_mutex != null)
        {
            try { _mutex.ReleaseMutex(); } catch { }
            _mutex.Dispose();
        }
        base.OnExit(e);
    }

    private static bool HasArg(string[] args, string name) =>
        args.Any(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));

    private static void SignalRunningInstance(string eventName)
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(eventName, out var handle))
            {
                using (handle)
                    handle.Set();
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Failed to signal running Manager instance: " + ex.Message);
        }
    }

    private static void StartIpcListener(EventWaitHandle handle, Action onSignal)
    {
        var thread = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    handle.WaitOne();
                    onSignal();
                }
                catch
                {
                    break;
                }
            }
        })
        {
            IsBackground = true,
            Name = "NPluginManagerIpc",
        };
        thread.Start();
    }
}
