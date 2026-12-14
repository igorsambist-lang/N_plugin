using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows;
using NPlugin.Core;
using NPlugin.Core.Localization;
using NPlugin.Manager.Services;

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
    private bool _realExit;

    public static bool IsSetupMode { get; private set; }
    public static bool StartMinimized { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        var args = e.Args ?? Array.Empty<string>();
        var isExit = HasArg(args, "--exit");
        IsSetupMode = HasArg(args, "--setup");
        var isUpdates = HasArg(args, "--updates");
        StartMinimized = HasArg(args, "--minimized");

        _mutex = new Mutex(true, MutexName, out var createdNew);
        if (!createdNew)
        {
            SignalRunningInstance(isExit ? ExitEventName : ShowEventName);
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
        StartIpcListener(_showEvent, () => Dispatcher.Invoke(() => ShowMainWindow(IsSetupMode ? "plugins" : null, isUpdates)));
        StartIpcListener(_exitEvent, () => Dispatcher.Invoke(ExitApplication));

        _tray = new ManagerTrayService();
        _tray.OpenRequested += () => Dispatcher.Invoke(() => ShowMainWindow());
        _tray.CheckUpdatesRequested += () => Dispatcher.Invoke(() => ShowMainWindow("updates", checkUpdates: true));
        _tray.ExitRequested += () => Dispatcher.Invoke(ExitApplication);

        _mainWindow = new MainWindow();
        if (!StartMinimized)
            ShowMainWindow(IsSetupMode ? "plugins" : null);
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
