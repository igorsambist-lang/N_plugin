using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NPlugin.UI.ViewModels;

namespace NPlugin.UI.Views;

public partial class ExportHierarchyView : UserControl
{
    public ExportHierarchyView()
    {
        InitializeComponent();
    }

    private ModelExportViewModel VM => DataContext as ModelExportViewModel;

    private void ProjectSelected(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ModelExportProject project && VM != null) VM.SelectedProject = project;
    }

    private void ModelSelected(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ModelRow model && model.Project != null && VM != null)
        {
            VM.SelectedProject = model.Project;
            model.Project.SelectedModel = model;
        }
    }

    private void BrowseProjectOutputClick(object sender, RoutedEventArgs e)
    {
        if (!((sender as FrameworkElement)?.DataContext is ModelExportProject project)) return;
        using var dialog = new System.Windows.Forms.FolderBrowserDialog { Description = "Папка экспорта по умолчанию" };
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) project.OutputDir = dialog.SelectedPath;
    }

    private void BrowseModelPathClick(object sender, RoutedEventArgs e)
    {
        if (!((sender as FrameworkElement)?.DataContext is ModelRow model)) return;
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Revit (*.rvt)|*.rvt" };
        if (dialog.ShowDialog() == true) model.Path = dialog.FileName;
    }

    private void BrowseRvtClick(object sender, RoutedEventArgs e)
    {
        if (!((sender as FrameworkElement)?.DataContext is ModelRow model)) return;
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "Revit (*.rvt)|*.rvt", FileName = model.OutputName + ".rvt" };
        if (dialog.ShowDialog() == true) model.RvtOutputFile = dialog.FileName;
    }

    private void BrowseNwcClick(object sender, RoutedEventArgs e) => BrowseFolder(sender, true);

    private void BrowseIfcClick(object sender, RoutedEventArgs e) => BrowseFolder(sender, false);

    private static void BrowseFolder(object sender, bool nwc)
    {
        if (!((sender as FrameworkElement)?.DataContext is ModelRow model)) return;
        using var dialog = new System.Windows.Forms.FolderBrowserDialog { Description = nwc ? "Папка NWC" : "Папка IFC" };
        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        if (nwc) model.NwcOutputDir = dialog.SelectedPath;
        else model.IfcOutputDir = dialog.SelectedPath;
    }

    private void ExportOptionsClick(object sender, RoutedEventArgs e)
    {
        if (!((sender as FrameworkElement)?.DataContext is ModelExportProject project) || VM == null) return;
        VM.SelectedProject = project;
        var window = new ExportOptionsWindow(project, project.SelectedModel) { Owner = Window.GetWindow(this) };
        window.ShowDialog();
    }
}
