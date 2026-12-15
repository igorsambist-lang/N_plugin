using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using NPlugin.UI.Infrastructure;
using NPlugin.UI.ViewModels;

namespace NPlugin.UI.Views;

public partial class ClashBypassWindow : NPluginWindow
{
    public ClashBypassWindow()
    {
        InitializeComponent();
    }

    public ClashBypassSettings Settings { get; private set; }

    private void Accept(object sender, RoutedEventArgs e)
    {
        if (!TryParse(ClearanceBox.Text, out var clearance) || clearance < 0
            || !TryParse(AngleBox.Text, out var angle) || angle < 15 || angle > 90)
        {
            MessageBox.Show("Проверьте зазор и угол (15–90°).", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        Settings = new ClashBypassSettings
        {
            ClearanceMillimeters = clearance,
            AngleDegrees = angle,
            Direction = ((ComboBoxItem)DirectionBox.SelectedItem).Tag.ToString()
        };
        DialogResult = true;
    }

    private static bool TryParse(string text, out double value) =>
        double.TryParse((text ?? "").Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
}
