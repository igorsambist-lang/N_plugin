using System;
using System.Globalization;
using System.Windows;
using NPlugin.Core.Localization;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.Views;

public partial class MepRotationWindow : NPluginWindow
{
    public MepRotationWindow()
    {
        InitializeComponent();
        LongitudinalBox.IsEnabled = false;
        ConnectedBox.Checked += (s, e) => LongitudinalBox.IsEnabled = true;
        ConnectedBox.Unchecked += (s, e) =>
        {
            LongitudinalBox.IsChecked = false;
            LongitudinalBox.IsEnabled = false;
        };
    }

    public event Action<double, bool, bool, bool> RotateRequested;
    public bool Accepted { get; private set; }

    public bool HasChanges
    {
        set => AcceptButton.IsEnabled = value;
    }

    private void RotateClockwise(object sender, RoutedEventArgs e) => Rotate(true);
    private void RotateCounterClockwise(object sender, RoutedEventArgs e) => Rotate(false);

    private void Rotate(bool clockwise)
    {
        var text = AngleBox.Text?.Trim() ?? "";
        if (!double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var angle)
            || angle <= 0 || angle > 360)
        {
            MessageBox.Show(Loc.Get("Rotation_InvalidAngle"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        RotateRequested?.Invoke(angle, clockwise, ConnectedBox.IsChecked == true, LongitudinalBox.IsChecked == true);
    }

    private void Accept(object sender, RoutedEventArgs e)
    {
        Accepted = true;
        DialogResult = true;
    }

    private void Cancel(object sender, RoutedEventArgs e)
    {
        Accepted = false;
        DialogResult = false;
    }
}
