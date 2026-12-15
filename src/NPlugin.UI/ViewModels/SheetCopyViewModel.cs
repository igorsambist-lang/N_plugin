using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.ViewModels;

public sealed class SheetCopySettings
{
    public List<long> SheetIds { get; set; } = new List<long>();
    public int Copies { get; set; } = 1;
    public bool CopyViews { get; set; } = true;
    public bool CopySchedules { get; set; } = true;
    public bool CopyLegends { get; set; } = true;
    public bool CopyText { get; set; } = true;
    public bool DuplicateSchedules { get; set; } = true;
    public bool DuplicateLegends { get; set; } = true;
    public string NameFind { get; set; } = "";
    public string NameReplacement { get; set; } = "";
    public string NumberFind { get; set; } = "";
    public string NumberReplacement { get; set; } = "";
}

public class SheetCopyViewModel : ViewModelBase
{
    private int _copies = 1;
    private bool _copyViews = true;
    private bool _copySchedules = true;
    private bool _copyLegends = true;
    private bool _copyText = true;
    private bool _duplicateSchedules = true;
    private bool _duplicateLegends = true;
    private string _nameFind = "";
    private string _nameReplacement = "";
    private string _numberFind = "";
    private string _numberReplacement = "";
    private string _status = "";

    public ObservableCollection<SelectableViewItem> Sheets { get; } = new ObservableCollection<SelectableViewItem>();
    public int Copies { get => _copies; set => SetProperty(ref _copies, Math.Max(1, value)); }
    public bool CopyViews { get => _copyViews; set => SetProperty(ref _copyViews, value); }
    public bool CopySchedules { get => _copySchedules; set => SetProperty(ref _copySchedules, value); }
    public bool CopyLegends { get => _copyLegends; set => SetProperty(ref _copyLegends, value); }
    public bool CopyText { get => _copyText; set => SetProperty(ref _copyText, value); }
    public bool DuplicateSchedules { get => _duplicateSchedules; set => SetProperty(ref _duplicateSchedules, value); }
    public bool DuplicateLegends { get => _duplicateLegends; set => SetProperty(ref _duplicateLegends, value); }
    public string NameFind { get => _nameFind; set => SetProperty(ref _nameFind, value); }
    public string NameReplacement { get => _nameReplacement; set => SetProperty(ref _nameReplacement, value); }
    public string NumberFind { get => _numberFind; set => SetProperty(ref _numberFind, value); }
    public string NumberReplacement { get => _numberReplacement; set => SetProperty(ref _numberReplacement, value); }
    public string Status { get => _status; set => SetProperty(ref _status, value); }
    public RelayCommand CopyCommand { get; }
    public event Action<SheetCopySettings> CopyRequested;

    public SheetCopyViewModel()
    {
        CopyCommand = new RelayCommand(_ => CopyRequested?.Invoke(new SheetCopySettings
        {
            SheetIds = Sheets.Where(s => s.IsSelected).Select(s => s.Id).ToList(),
            Copies = Copies,
            CopyViews = CopyViews,
            CopySchedules = CopySchedules,
            CopyLegends = CopyLegends,
            CopyText = CopyText,
            DuplicateSchedules = DuplicateSchedules,
            DuplicateLegends = DuplicateLegends,
            NameFind = NameFind,
            NameReplacement = NameReplacement,
            NumberFind = NumberFind,
            NumberReplacement = NumberReplacement
        }), _ => Sheets.Any(s => s.IsSelected));
    }

    public void SetSheets(IEnumerable<SelectableViewItem> sheets)
    {
        Sheets.Clear();
        foreach (var sheet in sheets) Sheets.Add(sheet);
    }
}
