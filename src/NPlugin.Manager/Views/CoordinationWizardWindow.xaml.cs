using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using NPlugin.Core.Coordination;
using NPlugin.Manager.Services;
using NPlugin.Manager.ViewModels;
using NPlugin.UI.Infrastructure;
using NPlugin.UI.Services;
using NPlugin.UI.ViewModels;

namespace NPlugin.Manager.Views;

public partial class CoordinationWizardWindow : NPluginWindow
{
    public CoordinationWizardViewModel VM { get; }

    public CoordinationWizardWindow(CoordinationTask task, CoordinationTaskStore store, CoordinationRunService runService, int step = 0)
    {
        InitializeComponent();
        VM = new CoordinationWizardViewModel(task, store, runService);
        DataContext = VM;
        Steps.SelectedIndex = step < 0 || step >= Steps.Items.Count ? 0 : step;
        VM.ExportOptionsRequested += OpenTemplateEditor;
        VM.EditTemplateRequested += OpenTemplateEditor;
    }

    private void BackClick(object sender, RoutedEventArgs e)
    {
        VM.Save();
        if (Steps.SelectedIndex > 0) Steps.SelectedIndex--;
    }

    private void NextClick(object sender, RoutedEventArgs e)
    {
        VM.Save();
        if (Steps.SelectedIndex < Steps.Items.Count - 1) Steps.SelectedIndex++;
    }

    private void ExportOptionsClick(object sender, RoutedEventArgs e) => VM.OpenExportOptions();

    private void OpenTemplateEditor()
    {
        var selectedId = VM.SelectedTemplate?.Id;
        var settings = ModelExportTemplateStore.Default.Load();
        if (VM.SelectedTemplate?.LocalProject != null && settings.Projects.All(project => project.Id != selectedId))
            settings.Projects.Add(VM.SelectedTemplate.LocalProject);
        var editor = new NPlugin.UI.Views.ModelExportWindow { Owner = this };
        editor.VM.LoadSettings(settings);
        editor.VM.RevitVersion = VM.SelectedTemplate?.RevitVersion ?? "";
        editor.VM.RevitServerHosts = VM.Templates.SelectMany(template => template.Models).Select(model => model.SourcePath)
            .Where(path => path?.StartsWith("RSN://", StringComparison.OrdinalIgnoreCase) == true)
            .Select(path => path.Substring(6).Split('/')[0]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (!string.IsNullOrWhiteSpace(selectedId))
            editor.VM.SelectedProject = editor.VM.Projects.FirstOrDefault(project => project.Id == selectedId) ?? editor.VM.SelectedProject;
        editor.ShowDialog();
        VM.ReloadTemplates(selectedId);
    }

    private void BrowseReportsClick(object sender, RoutedEventArgs e)
    {
        using (var dialog = new System.Windows.Forms.FolderBrowserDialog { Description = "Корень отчётов и истории" })
            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) VM.ReportsRoot = dialog.SelectedPath;
    }

    private void BrowseNwcClick(object sender, RoutedEventArgs e)
    {
        if (VM.SelectedModel == null) return;
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Navisworks Cache (*.nwc)|*.nwc", Multiselect = false };
        if (dialog.ShowDialog(this) == true) VM.SelectedModel.NwcPath = dialog.FileName;
    }

    private void ModelSelected(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is CoordinationModel model) VM.SelectedModel = model;
    }

    private void TestSelected(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is PlannedClashTest test) VM.SelectedTest = test;
    }

    private void OnClosing(object sender, CancelEventArgs e)
    {
        if (VM.IsBusy)
        {
            e.Cancel = true;
            return;
        }
        try { VM.Save(); }
        catch (Exception ex) { e.Cancel = true; System.Windows.MessageBox.Show(this, ex.Message, "Сохранение черновика", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
}
