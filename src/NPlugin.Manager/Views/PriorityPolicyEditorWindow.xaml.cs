using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NPlugin.Core;
using NPlugin.Core.ClashAnalysis;
using NPlugin.UI.Infrastructure;

namespace NPlugin.Manager.Views;

public partial class PriorityPolicyEditorWindow : NPluginWindow
{
    public PriorityPolicyEditorWindow(ClashAnalysisProfile profile)
    {
        Profile = Json.Deserialize<ClashAnalysisProfile>(Json.Serialize(profile ?? PriorityPolicyResolver.DefaultProfile()));
        Rules = new ObservableCollection<PriorityRule>(Profile.PriorityPolicy.Rules);
        Profile.PriorityPolicy.Rules = Rules.ToList();
        DataContext = this;
        InitializeComponent();
    }

    public ClashAnalysisProfile Profile { get; }
    public ObservableCollection<PriorityRule> Rules { get; }
    public PriorityRule SelectedRule { get; set; }

    public ClashAnalysisProfile AcceptProfile()
    {
        Profile.PriorityPolicy.Rules = Rules.ToList();
        return Profile;
    }

    private void Add(object sender, RoutedEventArgs e)
    {
        var rule = new PriorityRule
        {
            RuleId = "custom-" + Guid.NewGuid().ToString("N").Substring(0, 8),
            DisplayName = "Новое правило",
            Mobility = MobilityPolicy.NoAutoProposal,
            AllowedOperations = new List<ClashDisposition>(),
        };
        Rules.Add(rule);
        SelectedRule = rule;
        RulesGrid.SelectedItem = rule;
        RulesGrid.ScrollIntoView(rule);
    }

    private void Remove(object sender, RoutedEventArgs e)
    {
        if (SelectedRule != null) Rules.Remove(SelectedRule);
    }

    private void Cancel(object sender, RoutedEventArgs e) => DialogResult = false;
    private void Accept(object sender, RoutedEventArgs e)
    {
        AcceptProfile();
        DialogResult = true;
    }

    public static void RenderProbe(string path)
    {
        var window = new PriorityPolicyEditorWindow(PriorityPolicyResolver.DefaultProfile());
        window.Show();
        window.UpdateLayout();
        window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Render);
        var bitmap = new RenderTargetBitmap(1320, 720, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
        using (var stream = File.Create(path)) new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } }.Save(stream);
        window.Close();
    }
}

public sealed class PriorityOperationsConverter : IValueConverter
{
    public static PriorityOperationsConverter Instance { get; } = new PriorityOperationsConverter();

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is IEnumerable<ClashDisposition> values ? string.Join(",", values) : "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var result = new List<ClashDisposition>();
        foreach (var item in (value?.ToString() ?? "").Split(',').Select(item => item.Trim()).Where(item => item.Length > 0))
        {
            if (!Enum.TryParse(item, true, out ClashDisposition operation)) throw new FormatException("Неизвестная операция: " + item);
            result.Add(operation);
        }
        return result;
    }
}
