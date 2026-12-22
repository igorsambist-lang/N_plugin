using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using Autodesk.Revit.UI;

namespace NPlugin.Application;

public class NPluginApp : IExternalApplication
{
    internal static readonly Dictionary<Type, Window> OpenWindows = new Dictionary<Type, Window>();

    public Result OnStartup(UIControlledApplication application)
    {
#if !REVIT2025_OR_GREATER
        NPlugin.Core.PluginAssemblyResolver.Install(System.IO.Path.GetDirectoryName(typeof(NPluginApp).Assembly.Location));
#endif
        try
        {
            System.IO.Directory.CreateDirectory(NPlugin.Core.Paths.LogsDir);
            NPlugin.Core.Log.Init(System.IO.Path.Combine(NPlugin.Core.Paths.LogsDir, "plugin.log"));
        }
        catch
        {
            // логирование недоступно — не критично
        }

            NPlugin.Core.Localization.LocalizationManager.Instance.Initialize(application.ControlledApplication.Language.ToString());
            RibbonBuilder.Build(application);
        SelfTestTrigger.Start(application);
        ScheduledExportTrigger.Start(application);
        RevitBridgeHost.Start(new Infrastructure.RevitActionRunner(), application.ControlledApplication);
        return Result.Succeeded;
    }

    public Result OnShutdown(UIControlledApplication application)
    {
        RevitBridgeHost.Stop();
        return Result.Succeeded;
    }

    /// <summary>Показывает modeless-окно одного экземпляра на тип; при повторном вызове активирует существующее.</summary>
    public static T GetOrCreateWindow<T>(Func<T> factory) where T : Window
    {
        if (OpenWindows.TryGetValue(typeof(T), out var existing))
        {
            if (existing.IsVisible)
            {
                existing.Activate();
                return (T)existing;
            }

            OpenWindows.Remove(typeof(T));
        }

        var window = factory();
        OpenWindows[typeof(T)] = window;
        window.Closed += (s, e) => OpenWindows.Remove(typeof(T));
        try
        {
            new WindowInteropHelper(window).Owner = Process.GetCurrentProcess().MainWindowHandle;
        }
        catch
        {
            // владелец недоступен — окно всё равно покажется
        }

        window.Show();
        return window;
    }
}
