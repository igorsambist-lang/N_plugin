using System.Windows;
using NPlugin.UI.Infrastructure;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.UI.Views;

public partial class ModelExportWindow : NPluginWindow
{
    public ViewModels.ModelExportViewModel VM { get; }

    public ModelExportWindow()
    {
        InitializeComponent();
        VM = new ViewModels.ModelExportViewModel();
        DataContext = VM;
    }

    private void BrowseOutputClick(object sender, RoutedEventArgs e)
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = Loc.Get("Export_PickOutputFolder")
        };
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK && VM.SelectedProject != null)
            VM.SelectedProject.OutputDir = dialog.SelectedPath;
    }

    private void ExportOptionsClick(object sender, RoutedEventArgs e)
    {
        if (VM.SelectedProject == null) return;
        var window = new ExportOptionsWindow(VM.SelectedProject, VM.SelectedProject.SelectedModel) { Owner = this };
        window.ShowDialog();
    }
}
