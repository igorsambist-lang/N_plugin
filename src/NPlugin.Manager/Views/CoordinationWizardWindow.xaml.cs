using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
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
    private ClashSide[] _matrixSides = Array.Empty<ClashSide>();

    public CoordinationWizardWindow(CoordinationTask task, CoordinationTaskStore store, CoordinationRunService runService, int step = 0)
    {
        InitializeComponent();
        VM = new CoordinationWizardViewModel(task, store, runService);
        DataContext = VM;
        VM.MatrixChanged += RefreshMatrix;
        VM.ModelSectionsRequired += () => Steps.SelectedIndex = 1;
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
        if (Steps.SelectedIndex == 1 && !VM.ValidateModelSections()) return;
        VM.Save();
        if (Steps.SelectedIndex < Steps.Items.Count - 1) Steps.SelectedIndex++;
    }

    private void StepChanged(object sender, SelectionChangedEventArgs e)
    {
        if (VM != null && ReferenceEquals(e.OriginalSource, Steps) && Steps.SelectedIndex == 3)
            VM.PrepareMatrix();
    }

    private void RefreshMatrix()
    {
        var previous = MatrixGrid.CurrentCell;
        var oldColumn = previous.Column?.DisplayIndex ?? -1;
        var oldRow = MatrixGrid.Items.IndexOf(previous.Item);
        MatrixGrid.ItemsSource = null;
        MatrixGrid.Columns.Clear();
        _matrixSides = ClashMatrixGenerator.MissingModelSections(VM.Task.Models).Length == 0
            ? VM.Task.Rows.OrderBy(side => side.Order).ToArray() : Array.Empty<ClashSide>();

        var labels = _matrixSides.Select(MatrixSideLabel).ToArray();
        MatrixGrid.Columns.Add(new DataGridTextColumn { Header = "A / B", Binding = new Binding("[0]"), Width = 220 });
        for (var column = 0; column < labels.Length; column++)
            MatrixGrid.Columns.Add(new DataGridTextColumn
            {
                Header = new TextBlock { Text = labels[column], TextWrapping = TextWrapping.Wrap, ToolTip = labels[column] },
                Binding = new Binding($"[{column + 1}]"),
                Width = 174,
                ElementStyle = MatrixCellStyle(),
            });

        var tests = VM.Task.Tests.ToLookup(test => test.RuleKey, StringComparer.Ordinal);
        MatrixGrid.ItemsSource = _matrixSides.Select((side, row) => new[] { labels[row] }
            .Concat(_matrixSides.Select((other, column) =>
            {
                if (column < row) return "↗";
                var rules = ClashMatrixGenerator.RulesForCell(VM.Task, side.RowId, other.RowId)
                    .Where(rule => rule.IsEnabled)
                    .Select(rule =>
                    {
                        var key = ClashMatrixGenerator.RuleKey(side.RowId, other.RowId, rule.RuleId);
                        var state = VM.Task.ExcludedRuleKeys.Contains(key) ? " · исключено" :
                            tests[key].Any(test => test.State == ClashPlanState.Frozen) ? " · заморожено" : "";
                        return $"{ClashKindInfo.AutodeskDisplayName(rule.Kind)} · {rule.Tolerance.ToMillimeters():0.####} мм{state}";
                    }).ToList();
                return rules.Count == 0 ? "—" : string.Join(Environment.NewLine, rules);
            })).ToArray()).ToArray();

        if (oldRow >= 0 && oldRow < _matrixSides.Length && oldColumn > 0 && oldColumn < MatrixGrid.Columns.Count)
            MatrixGrid.CurrentCell = new DataGridCellInfo(MatrixGrid.Items[oldRow], MatrixGrid.Columns[oldColumn]);
        UpdateMatrixRuleEditor();
    }

    private static Style MatrixCellStyle()
    {
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
        return style;
    }

    private static string MatrixSideLabel(ClashSide side)
    {
        if (side.IsSectionMerge) return side.DisplayName + $" ({side.MergedModelIds.Count})";
        var label = $"{side.SectionCode} · {side.DisplayName}";
        var detail = string.IsNullOrWhiteSpace(side.ParameterGuid) ? side.LocalizedCategoryName : side.ParameterValue;
        return string.IsNullOrWhiteSpace(detail) ? label : label + " · " + detail;
    }

    private (ClashSide Left, ClashSide Right) SelectedMatrixPair()
    {
        var current = MatrixGrid.CurrentCell;
        var row = MatrixGrid.Items.IndexOf(current.Item);
        var column = (current.Column?.DisplayIndex ?? 0) - 1;
        return row >= 0 && row < _matrixSides.Length && column >= row && column < _matrixSides.Length
            ? (_matrixSides[row], _matrixSides[column]) : (null, null);
    }

    private void MatrixCurrentCellChanged(object sender, EventArgs e)
    {
        if (VM != null) UpdateMatrixRuleEditor();
    }

    private void UpdateMatrixRuleEditor()
    {
        var pair = SelectedMatrixPair();
        MatrixRuleOptions.IsEnabled = pair.Left != null && VM.Task.ToleranceChoiceConfirmed;
        MatrixPairLabel.Text = pair.Left == null ? "Выберите ячейку на диагонали или выше." :
            MatrixSideLabel(pair.Left) + " × " + MatrixSideLabel(pair.Right);
        if (pair.Left == null) return;
        var rules = ClashMatrixGenerator.RulesForCell(VM.Task, pair.Left.RowId, pair.Right.RowId);
        foreach (var box in MatrixRuleOptions.Children.OfType<CheckBox>())
            box.IsChecked = rules.Any(rule => rule.IsEnabled && rule.Kind.ToString() == (string)box.Tag);
    }

    private void MatrixRuleClicked(object sender, RoutedEventArgs e)
    {
        var pair = SelectedMatrixPair();
        if (pair.Left == null || !(sender is CheckBox box) || !Enum.TryParse<ClashKind>((string)box.Tag, out var kind)) return;
        VM.SetMatrixRule(pair.Left.RowId, pair.Right.RowId, kind, box.IsChecked == true);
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
