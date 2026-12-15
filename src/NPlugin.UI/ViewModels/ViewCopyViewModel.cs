using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.ViewModels;

public sealed class SelectableViewItem : ViewModelBase
{
    private bool _isSelected;
    public long Id { get; set; }
    public string Name { get; set; }
    public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value); }
}

public sealed class ViewCopySettings
{
    public List<long> ViewIds { get; set; } = new List<long>();
    public int Copies { get; set; } = 1;
    public string Mode { get; set; } = "Duplicate";
}

public class ViewCopyViewModel : ViewModelBase
{
    private int _copies = 1;
    private string _mode = "Duplicate";
    private string _status = "";

    public ObservableCollection<SelectableViewItem> Views { get; } = new ObservableCollection<SelectableViewItem>();
    public Dictionary<string, string> Modes { get; } = new Dictionary<string, string>
    {
        ["Duplicate"] = "Копировать",
        ["WithDetailing"] = "Копировать с детализацией",
        ["Dependent"] = "Создать зависимый вид"
    };
    public int Copies { get => _copies; set => SetProperty(ref _copies, Math.Max(1, value)); }
    public string Mode { get => _mode; set => SetProperty(ref _mode, value); }
    public string Status { get => _status; set => SetProperty(ref _status, value); }
    public RelayCommand CopyCommand { get; }
    public event Action<ViewCopySettings> CopyRequested;

    public ViewCopyViewModel()
    {
        CopyCommand = new RelayCommand(_ => CopyRequested?.Invoke(new ViewCopySettings
        {
            ViewIds = Views.Where(v => v.IsSelected).Select(v => v.Id).ToList(),
            Copies = Copies,
            Mode = Mode
        }), _ => Views.Any(v => v.IsSelected));
    }

    public void SetViews(IEnumerable<SelectableViewItem> views)
    {
        Views.Clear();
        foreach (var view in views) Views.Add(view);
    }
}
