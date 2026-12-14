using System.Windows;
using NPlugin.Core.HeatLoss.Settings;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.Views.HeatLoss;

public partial class JournalSettingsWindow : NPluginWindow
{
    public JournalSettingsWindow(JournalSettings settings)
    {
        DataContext = settings;
        InitializeComponent();
    }

    private void OkClick(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }
}
