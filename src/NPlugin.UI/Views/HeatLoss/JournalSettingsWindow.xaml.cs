using System.Windows;
using NPlugin.Core.HeatLoss.Settings;

namespace NPlugin.UI.Views.HeatLoss;

public partial class JournalSettingsWindow : Window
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
