using System;
using System.ComponentModel;
using System.Linq;
using System.IO;
using System.Threading;
using NPlugin.Core.Exporting;
using NPlugin.Core.Remote;
using NPlugin.Services;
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
    private bool _closingAfterQueue;
    private ClashSide[] _matrixSides = Array.Empty<ClashSide>();
    private double _matrixZoom = 1.0;

    public CoordinationWizardWindow(CoordinationTask task, CoordinationTaskStore store, CoordinationRunService runService, int step = 0)
    {
        InitializeComponent();
        VM = new CoordinationWizardViewModel(task, store, runService);
        DataContext = VM;
        VM.MatrixChanged += RefreshMatrix;
        VM.JobQueued += () => { _closingAfterQueue = true; Close(); };
        VM.ConfirmNwcExport += message => System.Windows.MessageBox.Show(this, message, "Подготовка NWC",
            MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
        VM.ModelSectionsRequired += () =>
        {
            Steps.SelectedIndex = 1;
            MessageBox.Show(this, VM.Status, "Укажите разделы моделей", MessageBoxButton.OK, MessageBoxImage.Information);
        };
        Steps.SelectedIndex = step < 0 || step >= Steps.Items.Count ? 0 : step;
        VM.ExportOptionsRequested += OpenTemplateEditor;
        VM.EditTemplateRequested += OpenTemplateEditor;
    }

    private void BackClick(object sender, RoutedEventArgs e)
    {
        if (!VM.TrySave()) return;
        if (Steps.SelectedIndex > 0) Steps.SelectedIndex--;
    }

    private void NextClick(object sender, RoutedEventArgs e)
    {
        if (Steps.SelectedIndex == 1 && !VM.ValidateModelSections()) return;
        if (!VM.TrySave()) return;
        if (Steps.SelectedIndex < Steps.Items.Count - 1) Steps.SelectedIndex++;
    }

    private void StepChanged(object sender, SelectionChangedEventArgs e)
    {
        if (VM == null || !ReferenceEquals(e.OriginalSource, Steps)) return;
        if (VM.IsBusy && Steps.SelectedIndex != 2) { Steps.SelectedIndex = 2; return; }
        if (Steps.SelectedIndex >= 2 && !VM.ValidateModelSections()) return;
        if (Steps.SelectedIndex == 4 && VM.Tests.Count == 0)
        {
            Steps.SelectedIndex = 3;
            GeneratePlanButton.Focus();
            return;
        }
        if (Steps.SelectedIndex >= 3 && !VM.ValidateMatrixParameter())
        {
            Steps.SelectedIndex = 2;
            return;
        }
        if (Steps.SelectedIndex == 2 || Steps.SelectedIndex == 3) VM.PrepareMatrix();
        if (Steps.SelectedIndex == 7) VM.PrepareOutputNames();
        if (Steps.SelectedIndex == 8) VM.RefreshPreflight();
    }

    private void RefreshMatrix()
    {
        var previous = MatrixGrid.CurrentCell;
        var oldColumn = previous.Column?.DisplayIndex ?? -1;
        var oldRow = MatrixGrid.Items.IndexOf(previous.Item);
        MatrixGrid.ItemsSource = null;
        MatrixGrid.Columns.Clear();
        _matrixSides = ClashMatrixGenerator.MissingModelSections(VM.Task.Models).Length == 0
            ? VM.Task.Rows.Where(side => !VM.Task.ExcludedMatrixRowIds.Contains(side.RowId)).OrderBy(side => side.Order).ToArray() : Array.Empty<ClashSide>();

        var labels = _matrixSides.Select(MatrixSideLabel).ToArray();
        MatrixGrid.Columns.Add(new DataGridTextColumn { Header = "A / B", Binding = new Binding("[0]"), Width = 220 });
        for (var column = 0; column < labels.Length; column++)
            MatrixGrid.Columns.Add(new DataGridTextColumn
            {
                Header = new TextBlock { Text = labels[column], TextWrapping = TextWrapping.Wrap, ToolTip = labels[column] },
                Binding = new Binding($"[{column + 1}]"),
                Width = 174,
                ElementStyle = MatrixCellStyle(),
                CellStyle = MatrixCellColor(column + 1),
            });

        var tests = VM.Task.Tests.ToLookup(test => test.RuleKey, StringComparer.Ordinal);
        var sequence = 0;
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
                        var name = tests[key].FirstOrDefault()?.DisplayName;
                        if (!VM.Task.ExcludedRuleKeys.Contains(key))
                        {
                            sequence++;
                            if (string.IsNullOrWhiteSpace(name))
                                name = ClashMatrixGenerator.BuildName(side, other, rule.Kind, VM.Task.NameSettings, sequence);
                        }
                        var prefix = rule.Kind == ClashKind.Hard ? "H" : rule.Kind == ClashKind.Duplicates ? "D" :
                            rule.Kind == ClashKind.Clearance ? "C" : "HC";
                        return $"{prefix} · {rule.Tolerance.ToMillimeters():0.####} мм{state}" +
                            (string.IsNullOrWhiteSpace(name) ? "" : " · " + name);
                    }).ToList();
                return rules.Count == 0 ? "—" : string.Join(Environment.NewLine, rules);
            })).ToArray()).ToArray();

        if (oldRow >= 0 && oldRow < _matrixSides.Length && oldColumn > 0 && oldColumn < MatrixGrid.Columns.Count)
            MatrixGrid.CurrentCell = new DataGridCellInfo(MatrixGrid.Items[oldRow], MatrixGrid.Columns[oldColumn]);
        UpdateMatrixRuleEditor();
    }

    private void MatrixGridPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        SetMatrixZoom(_matrixZoom + Math.Sign(e.Delta) * 0.1);
        e.Handled = true;
    }

    private void ResetMatrixZoomClick(object sender, RoutedEventArgs e) => SetMatrixZoom(1.0);

    private void SetMatrixZoom(double zoom)
    {
        _matrixZoom = Math.Max(0.4, Math.Min(2.0, Math.Round(zoom, 2)));
        MatrixZoomTransform.ScaleX = _matrixZoom;
        MatrixZoomTransform.ScaleY = _matrixZoom;
        MatrixZoomLabel.Text = $"{_matrixZoom:P0}";
    }

    private static Style MatrixCellStyle()
    {
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
        return style;
    }

    private static Style MatrixCellColor(int column)
    {
        var style = new Style(typeof(DataGridCell));
        style.Setters.Add(new Setter(UIElement.SnapsToDevicePixelsProperty, true));
        var binding = new Binding($"[{column}]") { Converter = new MatrixPatternConverter() };
        style.Setters.Add(new Setter(Control.BackgroundProperty, binding));
        return style;
    }

    private sealed class MatrixPatternConverter : IValueConverter
    {
        public object Convert(object value, Type type, object parameter, System.Globalization.CultureInfo culture)
        {
            var lines = (value as string ?? "").Split('\n');
            var types = string.Join("+", lines.Select(line => line.Split('·')[0].Trim()).Distinct().OrderBy(kind => kind));
            var color = types == "H" ? "#FFE8F1FB" : types == "D+H" ? "#FFECE8F8" :
                types.Contains("C") ? "#FFE6F3EE" : types == "↗" ? "#FFF3F5F8" : "#FFFFFFFF";
            return new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(color));
        }

        public object ConvertBack(object value, Type type, object parameter, System.Globalization.CultureInfo culture)
            => Binding.DoNothing;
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

    private void LoadFopClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Файл общих параметров Revit (*.txt)|*.txt" };
        if (dialog.ShowDialog(this) == true) VM.LoadSharedParameters(dialog.FileName);
    }

    private void ExportOptionsClick(object sender, RoutedEventArgs e) => VM.OpenExportOptions();

    private void OpenTemplateEditor()
    {
        var selectedId = VM.SelectedTemplate?.Id;
        var settings = ModelExportTemplateStore.Default.Load();
        if (VM.SelectedTemplate?.LocalProject != null && settings.Projects.All(project => project.Id != selectedId))
            settings.Projects.Add(VM.SelectedTemplate.LocalProject);
        var editor = new NPlugin.UI.Views.ModelExportWindow { Owner = this };
        editor.VM.AllowNwcSources = true;
        editor.VM.LoadSettings(settings);
        editor.VM.RevitVersion = VM.SelectedTemplate?.RevitVersion ?? "";
        editor.VM.RevitServerHosts = VM.Templates.SelectMany(template => template.Models).Select(model => model.SourcePath)
            .Where(path => path?.StartsWith("RSN://", StringComparison.OrdinalIgnoreCase) == true)
            .Select(path => path.Substring(6).Split('/')[0]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (!string.IsNullOrWhiteSpace(selectedId))
            editor.VM.SelectedProject = editor.VM.Projects.FirstOrDefault(project => project.Id == selectedId) ?? editor.VM.SelectedProject;
        using var exportLifetime = new CancellationTokenSource();
        CancellationTokenSource runningExport = null;
        editor.VM.CancelRequested += () => runningExport?.Cancel();
        editor.VM.LoadViewsRequested += async model =>
        {
            var year = editor.VM.SelectedProject?.RevitVersion;
            if (string.IsNullOrWhiteSpace(year) || model == null || string.IsNullOrWhiteSpace(model.Path))
            {
                editor.VM.Status = "Для загрузки видов укажите модель и версию Revit.";
                return;
            }
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(exportLifetime.Token);
            runningExport = cancellation;
            editor.VM.Busy = true;
            editor.VM.Status = "Загрузка 3D-видов…";
            try
            {
                using var lease = await HeavyWorkGate.AcquireAsync(cancellation.Token);
                var bridge = new RevitBridgeClient();
                var ready = await bridge.EnsureRevitReadyAsync(year, TimeSpan.FromSeconds(120), cancellation.Token);
                if (ready.RevitVersion != year)
                    throw new InvalidOperationException("Открыт Revit " + ready.RevitVersion + ", требуется Revit " + year + ".");
                var names = await bridge.ListViewsAsync(model.Path, cancellation.Token);
                editor.VM.SetAvailableViews(model, names);
                editor.VM.Status = $"Загружено 3D-видов: {names.Length}.";
            }
            catch (OperationCanceledException) { editor.VM.Status = "Загрузка видов остановлена."; }
            catch (Exception ex) { editor.VM.Status = "Ошибка загрузки видов. " + ex.Message; }
            finally { runningExport = null; editor.VM.Busy = false; }
        };
        editor.VM.ExportRequested += async configuration =>
        {
            var projects = configuration.Projects.Where(project => project.Models.Any(model => model.IsExport)).ToList();
            if (projects.Any(project => project.IsScheduled))
            {
                editor.VM.Status = "Настройте расписание через задачу Desktop или запустите публикацию сейчас.";
                return;
            }
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(exportLifetime.Token);
            runningExport = cancellation;
            editor.VM.Busy = true;
            try
            {
                editor.VM.SaveTemplates();
                var rows = new System.Collections.Generic.List<ExportSummaryRow>();
                var bridge = new RevitBridgeClient();
                foreach (var project in projects)
                {
                    if (string.IsNullOrWhiteSpace(project.RevitVersion))
                        throw new InvalidOperationException("Укажите версию Revit для объекта «" + project.Name + "».");
                    editor.VM.Status = "Подготовка Revit " + project.RevitVersion + "…";
                    using var lease = await HeavyWorkGate.AcquireAsync(cancellation.Token);
                    var ready = await bridge.EnsureRevitReadyAsync(project.RevitVersion, TimeSpan.FromSeconds(120), cancellation.Token);
                    if (ready.RevitVersion != project.RevitVersion)
                        throw new InvalidOperationException("Открыт Revit " + ready.RevitVersion + ". Для объекта требуется Revit " + project.RevitVersion + ".");
                    var request = ModelExportJobAdapter.FromProject(project, ExportJobSource.Loopback);
                    if (request.Models.Any(model => string.Equals(Path.GetExtension(model.Path), ".nwc", StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidOperationException("Готовые NWC сохранены в шаблоне. Для них используйте проверенный комплект в задаче коллизий.");
                    request.HeavyWorkOwnerToken = lease.Token;
                    if (ready.NwcExporterAvailable == false && request.Models.Any(model => model.Formats.Contains(ModelExportFormats.Nwc)))
                        throw new InvalidOperationException("В Revit " + ready.RevitVersion + " недоступен экспорт NWC.");
                    var result = await bridge.ExecuteAsync(request, item => editor.VM.Status = "Экспорт: " + Path.GetFileName(item.ModelPath), cancellation.Token);
                    rows.AddRange(result.Items.Select(item => new ExportSummaryRow
                    {
                        Model = Path.GetFileName(item.ModelPath), Format = item.Format,
                        Outcome = item.Outcome.ToString(), Reason = item.ErrorMessage,
                    }));
                    editor.VM.SetSummary(rows);
                }
                editor.VM.Status = $"Экспорт завершён. Успешно: {rows.Count(row => row.Outcome == nameof(ExportItemOutcome.Succeeded))} из {rows.Count}.";
            }
            catch (OperationCanceledException) { editor.VM.Status = "Экспорт остановлен."; }
            catch (Exception ex) { editor.VM.Status = "Ошибка экспорта. " + ex.Message; }
            finally { runningExport = null; editor.VM.Busy = false; }
        };
        editor.Closing += (_, args) => { if (editor.VM.Busy) { args.Cancel = true; runningExport?.Cancel(); } };
        editor.ShowDialog();
        VM.ReloadTemplates(selectedId);
    }

    private void BrowseReportsClick(object sender, RoutedEventArgs e)
    {
        using (var dialog = new System.Windows.Forms.FolderBrowserDialog { Description = "Корень отчётов и истории" })
            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) { VM.ReportsRoot = dialog.SelectedPath; VM.SuggestReportName(); }
    }

    private void ChooseNwfClick(object sender, RoutedEventArgs e)
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog { Description = "Папка для рабочего NWF", SelectedPath = VM.WorkingNwfDirectory };
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) VM.WorkingNwfDirectory = dialog.SelectedPath;
    }

    private void CreateReportFolderClick(object sender, RoutedEventArgs e) => VM.SuggestReportName();

    private void ChooseNwdClick(object sender, RoutedEventArgs e)
    {
        using var picker = new System.Windows.Forms.FolderBrowserDialog { Description = "Папка для модели NWD", SelectedPath = VM.NwdDirectory };
        if (picker.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        VM.NwdDirectory = picker.SelectedPath;
        VM.SuggestNwdName();
    }

    private void SuggestNwdNameClick(object sender, RoutedEventArgs e) => VM.SuggestNwdName();

    private void BrowseNwcClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: CoordinationModel model }) return;
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Navisworks Cache (*.nwc)|*.nwc", Multiselect = false };
        if (dialog.ShowDialog(this) == true && !string.Equals(model.NwcPath, dialog.FileName, StringComparison.OrdinalIgnoreCase))
        {
            model.NwcSha256 = "";
            model.ExportedAtUtc = null;
            model.FreshnessUnknown = true;
            model.NwcPath = dialog.FileName;
            VM.TrySave();
            if (sender is Button button && button.Parent is Grid row)
                foreach (var field in row.Children.OfType<TextBox>())
                    field.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
        }
    }

    private void ModelSelected(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is CoordinationModel model) VM.SelectedModel = model;
    }

    private void FreezeTestClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element && element.DataContext is PlannedClashTest test)
        {
            VM.SelectedTest = test;
            VM.FreezeTestCommand.Execute(null);
        }
    }

    private void ExcludeTestClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element && element.DataContext is PlannedClashTest test)
        {
            VM.SelectedTest = test;
            VM.ExcludeTestCommand.Execute(null);
        }
    }

    private void EditTestDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGrid grid || grid.SelectedItem is not PlannedClashTest test ||
            e.OriginalSource is not DependencyObject source) return;
        var row = ItemsControl.ContainerFromElement(grid, source) as DataGridRow;
        if (row == null || grid.CurrentColumn?.Header?.ToString() == "Действия") return;
        e.Handled = true;
        var name = new TextBox { Text = test.DisplayName, Margin = new Thickness(0, 4, 0, 12) };
        var tolerance = new TextBox { Text = test.Tolerance.ToMillimeters().ToString("0.####"), Margin = new Thickness(0, 4, 0, 12) };
        var message = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var ok = new Button { Content = "Сохранить", IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right };
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = "Название проверки" });
        panel.Children.Add(name);
        panel.Children.Add(new TextBlock { Text = "Допуск, мм" });
        panel.Children.Add(tolerance);
        panel.Children.Add(message);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(new Button { Content = "Отмена", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) });
        buttons.Children.Add(ok);
        panel.Children.Add(buttons);
        var window = new NPluginWindow { Owner = this, Title = "Редактирование проверки", Width = 480,
            ResizeMode = ResizeMode.NoResize, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, Content = panel };
        window.Loaded += (_, _) => { name.Focus(); name.SelectAll(); };
        ok.Click += (_, _) =>
        {
            try
            {
                VM.EditMatrixTest(test, name.Text, LinearTolerance.Parse(tolerance.Text, LengthUnit.Millimeters));
                window.DialogResult = true;
            }
            catch (Exception ex) { message.Text = ex.Message; }
        };
        window.ShowDialog();
    }

    private void ToggleMatrixRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ClashSide row }) return;
        VM.ToggleMatrixRow(row);
        MatrixDataGrid.SelectedItem = row;
        MatrixDataGrid.ScrollIntoView(row);
    }

    private void OnClosing(object sender, CancelEventArgs e)
    {
        if (_closingAfterQueue) return;
        if (VM.IsBusy)
        {
            e.Cancel = true;
            return;
        }
        if (!VM.TrySave()) e.Cancel = true;
    }
}
