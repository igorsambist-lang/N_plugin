using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using NPlugin.Core;
using NPlugin.Core.Localization;

namespace NPlugin.Manager;

public partial class App : Application
{
    public static bool IsSetupMode { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        Paths.EnsureBaseDirs();
        Log.Init(System.IO.Path.Combine(Paths.LogsDir, "manager.log"));
        LocalizationManager.Instance.Initialize(CultureInfo.CurrentUICulture.Name);

        IsSetupMode = e.Args.Any(a => string.Equals(a, "--setup", StringComparison.OrdinalIgnoreCase));
        base.OnStartup(e);
        new MainWindow().Show();
    }
}
