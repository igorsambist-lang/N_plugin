using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using NPlugin.Core.Worksharing;
using NPlugin.UI.Infrastructure;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.UI.ViewModels;

public class WorksetResultRow
{
    public string Name { get; set; }
    public string Status { get; set; }
}

public class WorksetsViewModel : ViewModelBase
{
    private string _namesText = "";
    private string _status = Loc.Get("Worksets_EnterNames");
    private string _hintText = "";
    private bool _busy;

    public string NamesText
    {
        get => _namesText;
        set
        {
            if (SetProperty(ref _namesText, value))
                CreateCommand.RaiseCanExecuteChanged();
        }
    }

    public ObservableCollection<WorksetResultRow> Results { get; } = new ObservableCollection<WorksetResultRow>();

    public string Status
    {
        get => _status;
        set => SetProperty(ref _status, value);
    }

    public string HintText
    {
        get => _hintText;
        set
        {
            if (SetProperty(ref _hintText, value))
                OnPropertyChanged(nameof(HasHint));
        }
    }

    public bool HasHint => !string.IsNullOrEmpty(HintText);

    public bool Busy
    {
        get => _busy;
        set
        {
            if (SetProperty(ref _busy, value))
            {
                CreateCommand.RaiseCanExecuteChanged();
                ImportExcelCommand.RaiseCanExecuteChanged();
                AutoFillCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public event Action<IEnumerable<string>> CreateRequested;
    public event Action<string> ImportRequested;
    public event Action AutoFillRequested;

    public RelayCommand CreateCommand { get; }
    public RelayCommand ImportExcelCommand { get; }
    public RelayCommand AutoFillCommand { get; }

    public WorksetsViewModel()
    {
        CreateCommand = new RelayCommand(_ => CreateRequested?.Invoke(ParseNames()),
            _ => !Busy && !string.IsNullOrWhiteSpace(NamesText));
        ImportExcelCommand = new RelayCommand(_ => ImportExcel(), _ => !Busy);
        AutoFillCommand = new RelayCommand(_ => AutoFillRequested?.Invoke(), _ => !Busy);
    }

    public List<string> ParseNames() => WorksetNamePlanner.ParseLines(NamesText);

    public int AppendNames(IEnumerable<string> names)
    {
        var current = ParseNames();
        var merged = WorksetNamePlanner.Merge(current, names);
        var added = merged.Count - current.Count;
        NamesText = string.Join(Environment.NewLine, merged);
        return added;
    }

    public void SetResults(IEnumerable<WorksetResultRow> rows, string status, string hint = "")
    {
        Results.Clear();
        foreach (var row in rows)
            Results.Add(row);
        Status = status;
        HintText = hint ?? "";
    }

    private void ImportExcel()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = Loc.Get("Worksets_ExcelFilter"),
            Multiselect = false,
            Title = Loc.Get("Worksets_ImportExcel"),
        };
        if (dialog.ShowDialog() == true)
            ImportRequested?.Invoke(dialog.FileName);
    }
}
