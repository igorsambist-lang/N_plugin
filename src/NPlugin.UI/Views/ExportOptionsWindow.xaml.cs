using System.Linq;
using System.Windows;
using NPlugin.Core.Exporting;
using NPlugin.UI.Infrastructure;
using NPlugin.UI.ViewModels;

namespace NPlugin.UI.Views;

public partial class ExportOptionsWindow : NPluginWindow
{
    private readonly ModelExportProject _project;
    private readonly ModelRow _model;

    public ExportOptionsWindow(ModelExportProject project, ModelRow model = null)
    {
        _project = project;
        _model = model;
        Options = model?.ExportOverrides?.Clone() ?? project.ExportOptions?.Clone() ?? new ExportOptionsSettings();
        InitializeComponent();
        DataContext = Options;
        IfcVersions.ItemsSource = new[] { "Default", "IFC2x3", "IFC2x3CV2", "IFC4", "IFC4RV", "IFC4DTV" };
        OverrideCheck.Visibility = model == null ? Visibility.Collapsed : Visibility.Visible;
        OverrideCheck.IsChecked = model?.ExportOverrides != null;
        var formats = model == null ? project.Models.Select(item => item.Format).ToArray() : new[] { model.Format };
        NwcGroup.Visibility = formats.Contains(ModelExportFormats.Nwc) ? Visibility.Visible : Visibility.Collapsed;
        IfcGroup.Visibility = formats.Contains(ModelExportFormats.Ifc) ? Visibility.Visible : Visibility.Collapsed;
        RvtGroup.Visibility = formats.Any(format => format != ModelExportFormats.Nwc && format != ModelExportFormats.Ifc) ? Visibility.Visible : Visibility.Collapsed;
        if (model == null && formats.Length == 0) NwcGroup.Visibility = IfcGroup.Visibility = RvtGroup.Visibility = Visibility.Visible;
    }

    public ExportOptionsSettings Options { get; private set; }

    private void CopyProfileClick(object sender, RoutedEventArgs e)
    {
        Options = _project.ExportOptions?.Clone() ?? new ExportOptionsSettings();
        DataContext = Options;
    }

    private void ResetClick(object sender, RoutedEventArgs e)
    {
        Options = new ExportOptionsSettings();
        DataContext = Options;
    }

    private void SaveClick(object sender, RoutedEventArgs e)
    {
        if (double.IsNaN(Options.NwcFacetingFactor) || double.IsInfinity(Options.NwcFacetingFactor) || Options.NwcFacetingFactor <= 0)
        {
            MessageBox.Show(this, "FacetingFactor должен быть положительным конечным числом.", "Настройки экспорта", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (_model != null)
            _model.ExportOverrides = OverrideCheck.IsChecked == true ? Options.Clone() : null;
        else
            _project.ExportOptions = Options.Clone();
        DialogResult = true;
        Close();
    }

    private void CancelClick(object sender, RoutedEventArgs e) => Close();
}
