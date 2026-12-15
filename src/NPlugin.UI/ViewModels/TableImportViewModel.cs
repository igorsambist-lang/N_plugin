using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Microsoft.Win32;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.ViewModels;

public sealed class ImportedTableRow
{
    public long ViewId { get; set; }
    public string ViewName { get; set; }
    public string SourcePath { get; set; }
    public string WorksheetName { get; set; }
    public string CreatedAt { get; set; }
    public string Status { get; set; }
}

public sealed class TableImportSettings
{
    public string SourcePath { get; set; } = "";
    public string WorksheetName { get; set; } = "";
    public bool CreateNewView { get; set; } = true;
    public string ViewName { get; set; } = "";
    public long ExistingViewId { get; set; }
    public string LineStyle { get; set; } = "Thin Lines";
}

public class TableImportViewModel : ViewModelBase
{
    private ImportedTableRow _selectedTable;
    private string _sourcePath = "";
    private string _worksheetName = "";
    private bool _createNewView = true;
    private string _viewName = "Импортированная таблица";
    private long _existingViewId;
    private string _lineStyle = "Thin Lines";
    private string _status = "";

    public ObservableCollection<ImportedTableRow> Tables { get; } = new ObservableCollection<ImportedTableRow>();
    public ObservableCollection<string> Worksheets { get; } = new ObservableCollection<string>();
    public ObservableCollection<SelectableViewItem> DraftingViews { get; } = new ObservableCollection<SelectableViewItem>();
    public List<string> LineStyles { get; } = new List<string> { "Thin Lines", "Medium Lines", "Wide Lines" };

    public ImportedTableRow SelectedTable { get => _selectedTable; set => SetProperty(ref _selectedTable, value); }
    public string SourcePath { get => _sourcePath; set => SetProperty(ref _sourcePath, value); }
    public string WorksheetName { get => _worksheetName; set => SetProperty(ref _worksheetName, value); }
    public bool CreateNewView { get => _createNewView; set => SetProperty(ref _createNewView, value); }
    public string ViewName { get => _viewName; set => SetProperty(ref _viewName, value); }
    public long ExistingViewId { get => _existingViewId; set => SetProperty(ref _existingViewId, value); }
    public string LineStyle { get => _lineStyle; set => SetProperty(ref _lineStyle, value); }
    public string Status { get => _status; set => SetProperty(ref _status, value); }

    public RelayCommand BrowseCommand { get; }
    public RelayCommand ImportCommand { get; }
    public RelayCommand UpdateCommand { get; }
    public RelayCommand OpenViewCommand { get; }
    public RelayCommand OpenSourceCommand { get; }
    public RelayCommand DeleteCommand { get; }

    public event Action<string> SourceBrowseRequested;
    public event Action<TableImportSettings> ImportRequested;
    public event Action<IEnumerable<long>> UpdateRequested;
    public event Action<long> OpenViewRequested;
    public event Action<string> OpenSourceRequested;
    public event Action<IEnumerable<long>> DeleteRequested;

    public TableImportViewModel()
    {
        BrowseCommand = new RelayCommand(_ => Browse());
        ImportCommand = new RelayCommand(_ => ImportRequested?.Invoke(new TableImportSettings
        {
            SourcePath = SourcePath,
            WorksheetName = WorksheetName,
            CreateNewView = CreateNewView,
            ViewName = ViewName,
            ExistingViewId = ExistingViewId,
            LineStyle = LineStyle
        }), _ => !string.IsNullOrWhiteSpace(SourcePath) && !string.IsNullOrWhiteSpace(WorksheetName));
        UpdateCommand = new RelayCommand(_ => UpdateRequested?.Invoke(SelectedIds()), _ => SelectedTable != null);
        OpenViewCommand = new RelayCommand(_ => OpenViewRequested?.Invoke(SelectedTable.ViewId), _ => SelectedTable != null);
        OpenSourceCommand = new RelayCommand(_ => OpenSourceRequested?.Invoke(SelectedTable.SourcePath), _ => SelectedTable != null);
        DeleteCommand = new RelayCommand(_ => DeleteRequested?.Invoke(SelectedIds()), _ => SelectedTable != null);
    }

    public void SetTables(IEnumerable<ImportedTableRow> rows)
    {
        Tables.Clear();
        foreach (var row in rows) Tables.Add(row);
    }

    public void SetWorksheets(IEnumerable<string> names)
    {
        Worksheets.Clear();
        foreach (var name in names) Worksheets.Add(name);
        WorksheetName = Worksheets.FirstOrDefault() ?? "";
    }

    public void SetDraftingViews(IEnumerable<SelectableViewItem> views)
    {
        DraftingViews.Clear();
        foreach (var view in views) DraftingViews.Add(view);
        ExistingViewId = DraftingViews.FirstOrDefault()?.Id ?? 0;
    }

    private IEnumerable<long> SelectedIds()
    {
        if (SelectedTable != null) yield return SelectedTable.ViewId;
    }

    private void Browse()
    {
        var dialog = new OpenFileDialog { Filter = "Excel (*.xlsx;*.xlsm)|*.xlsx;*.xlsm" };
        if (dialog.ShowDialog() != true) return;
        SourcePath = dialog.FileName;
        SourceBrowseRequested?.Invoke(dialog.FileName);
        if (string.IsNullOrWhiteSpace(ViewName) || ViewName == "Импортированная таблица")
            ViewName = System.IO.Path.GetFileNameWithoutExtension(dialog.FileName);
    }
}
