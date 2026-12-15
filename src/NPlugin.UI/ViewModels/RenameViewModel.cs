using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using NPlugin.Core.Naming;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.ViewModels;

public sealed class RenameSettings
{
    public string Find { get; set; } = "";
    public string Replacement { get; set; } = "";
    public string Target { get; set; } = "Views";
    public bool CaseSensitive { get; set; }
    public bool WholeWord { get; set; }
    public bool SelectedOnly { get; set; }
}

public sealed class RenameResultRow
{
    public string ElementId { get; set; }
    public string OldName { get; set; }
    public string NewName { get; set; }
    public string Status { get; set; }
}

public class RenameViewModel : ViewModelBase
{
    private string _find = "";
    private string _replacement = "";
    private string _selectedTarget = "Views";
    private bool _caseSensitive;
    private bool _wholeWord;
    private bool _selectedOnly;
    private string _status = "";

    public Dictionary<string, string> Targets { get; } = new Dictionary<string, string>
    {
        ["Views"] = "Виды",
        ["Sheets"] = "Листы",
        ["Rooms"] = "Помещения",
        ["Families"] = "Семейства",
        ["Types"] = "Типы семейств",
        ["TitleBlocks"] = "Основные надписи",
        ["LineStyles"] = "Образцы линий"
    };

    public ObservableCollection<RenameResultRow> Results { get; } = new ObservableCollection<RenameResultRow>();

    public string Find { get => _find; set => SetProperty(ref _find, value); }
    public string Replacement { get => _replacement; set => SetProperty(ref _replacement, value); }
    public string SelectedTarget { get => _selectedTarget; set => SetProperty(ref _selectedTarget, value); }
    public bool CaseSensitive { get => _caseSensitive; set => SetProperty(ref _caseSensitive, value); }
    public bool WholeWord { get => _wholeWord; set => SetProperty(ref _wholeWord, value); }
    public bool SelectedOnly { get => _selectedOnly; set => SetProperty(ref _selectedOnly, value); }
    public string Status { get => _status; set => SetProperty(ref _status, value); }

    public RelayCommand ReplaceCommand { get; }
    public event Action<RenameSettings> ReplaceRequested;

    public RenameViewModel()
    {
        ReplaceCommand = new RelayCommand(_ => ReplaceRequested?.Invoke(new RenameSettings
        {
            Find = Find,
            Replacement = Replacement,
            Target = SelectedTarget,
            CaseSensitive = CaseSensitive,
            WholeWord = WholeWord,
            SelectedOnly = SelectedOnly
        }), _ => !string.IsNullOrEmpty(Find));
    }

    public void SetResults(IEnumerable<RenameResultRow> rows, string status)
    {
        Results.Clear();
        foreach (var row in rows) Results.Add(row);
        Status = status;
    }
}
