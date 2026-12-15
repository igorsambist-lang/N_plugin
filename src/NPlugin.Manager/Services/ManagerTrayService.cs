using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.Win32;
using NPlugin.Core;
using NPlugin.Core.Localization;
using NPlugin.Core.Manager;

namespace NPlugin.Manager.Services;

/// <summary>
/// Значок NPlugin Manager в области уведомлений (трее), как у ModPlus:
/// открытие окна по клику, меню обновлений, автозапуска и полного выхода.
/// </summary>
public sealed class ManagerTrayService : IDisposable
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "NPluginManager";

    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _openItem;
    private readonly ToolStripMenuItem _updatesItem;
    private readonly ToolStripMenuItem _autostartItem;
    private readonly ToolStripMenuItem _gitHubItem;
    private readonly ToolStripMenuItem _exitItem;
    private bool _tipShown;
    private bool _suppressAutostartEvent;

    public event Action OpenRequested;
    public event Action CheckUpdatesRequested;
    public event Action ExitRequested;
    public event Action<bool> AutostartChanged;

    public ManagerTrayService()
    {
        _openItem = new ToolStripMenuItem();
        _openItem.Click += (s, e) => OpenRequested?.Invoke();

        _updatesItem = new ToolStripMenuItem();
        _updatesItem.Click += (s, e) => CheckUpdatesRequested?.Invoke();

        _autostartItem = new ToolStripMenuItem
        {
            CheckOnClick = true,
            Checked = IsAutostartEnabled(),
        };
        _autostartItem.CheckedChanged += (s, e) =>
        {
            if (_suppressAutostartEvent)
                return;

            try
            {
                if (_autostartItem.Checked != IsAutostartEnabled())
                    SetAutostartEnabled(_autostartItem.Checked);
                AutostartChanged?.Invoke(_autostartItem.Checked);
            }
            catch (Exception ex)
            {
                Log.Warn("Tray autostart toggle failed: " + ex.Message);
            }
        };

        _gitHubItem = new ToolStripMenuItem();
        _gitHubItem.Click += (s, e) => OpenUrl(GitHubReleaseService.RepoUrl);

        _exitItem = new ToolStripMenuItem();
        _exitItem.Click += (s, e) => ExitRequested?.Invoke();

        _menu = new ContextMenuStrip
        {
            Font = new Font("Segoe UI", 9.5f),
            ShowImageMargin = false,
        };
        _menu.Items.Add(_openItem);
        _menu.Items.Add(_updatesItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_autostartItem);
        _menu.Items.Add(_gitHubItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_exitItem);

        _notifyIcon = new NotifyIcon
        {
            Icon = LoadIcon(),
            Visible = true,
            ContextMenuStrip = _menu,
        };
        _notifyIcon.MouseClick += (s, e) =>
        {
            if (e.Button == MouseButtons.Left)
                OpenRequested?.Invoke();
        };
        _notifyIcon.DoubleClick += (s, e) => OpenRequested?.Invoke();

        RefreshTexts();
        LocalizationManager.Instance.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(LocalizationManager.CurrentLanguage))
                RefreshTexts();
        };
    }

    public void NotifyHiddenToTray()
    {
        if (_tipShown)
            return;

        _tipShown = true;
        ShowBalloon(Loc.Get("Manager_Title"), Loc.Get("Tray_HiddenTip"));
    }

    public void SetAutostartChecked(bool enabled)
    {
        _suppressAutostartEvent = true;
        try { _autostartItem.Checked = enabled; }
        finally { _suppressAutostartEvent = false; }
    }

    public void ShowBalloon(string title, string message)
    {
        try
        {
            _notifyIcon.ShowBalloonTip(3000, TruncateTooltip(title), message, ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            Log.Warn("Tray balloon tip failed: " + ex.Message);
        }
    }

    private void RefreshTexts()
    {
        _openItem.Text = Loc.Get("Tray_Open");
        _updatesItem.Text = Loc.Get("Tray_CheckUpdates");
        _autostartItem.Text = Loc.Get("Tray_Autostart");
        _gitHubItem.Text = Loc.Get("Manager_OpenGitHub");
        _exitItem.Text = Loc.Get("Tray_Exit");
        _notifyIcon.Text = TruncateTooltip(Loc.Get("Manager_Title"));
    }

    private static string TruncateTooltip(string text) =>
        text.Length <= 63 ? text : text.Substring(0, 63);

    private static Icon LoadIcon()
    {
        try
        {
            using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("NPlugin.Manager.nplugin.ico");
            if (resource != null)
            {
                using var copy = new MemoryStream();
                resource.CopyTo(copy);
                copy.Position = 0;
                return new Icon(copy);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Embedded tray icon load failed: " + ex.Message);
        }

        var exe = Environment.ProcessPath;
        return exe != null ? Icon.ExtractAssociatedIcon(exe) ?? SystemIcons.Application : SystemIcons.Application;
    }

    public static bool IsAutostartEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
        return key?.GetValue(RunValueName) is string value && !string.IsNullOrWhiteSpace(value);
    }

    public static void SetAutostartEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true) ?? Registry.CurrentUser.CreateSubKey(RunKeyPath);
        if (enabled)
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
                key.SetValue(RunValueName, $"\"{exe}\" --minimized");
        }
        else
        {
            key.DeleteValue(RunValueName, false);
        }
    }

    private static void OpenUrl(string url)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Log.Warn("Cannot open URL: " + ex.Message);
        }
    }

    public void Dispose()
    {
        try
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _menu.Dispose();
        }
        catch
        {
            // освобождение ресурсов трея не должно мешать завершению приложения
        }
    }
}
