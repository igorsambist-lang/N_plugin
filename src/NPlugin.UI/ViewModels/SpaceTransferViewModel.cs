using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.ViewModels;

/// <summary>Что переносить (аналог параметров системного «Именование пространств»).</summary>
public enum SpaceTransferMode
{
    NamesAndNumbers,
    NamesOnly,
    NumbersOnly,
}

/// <summary>Диалог «Перенос имён и номеров»: режим переноса + выбор уровней.</summary>
public class SpaceTransferViewModel : ViewModelBase
{
    public ObservableCollection<LevelOption> Levels { get; }

    private SpaceTransferMode _mode = SpaceTransferMode.NamesAndNumbers;
    public SpaceTransferMode Mode
    {
        get => _mode;
        set => SetProperty(ref _mode, value);
    }

    private bool _useAllLevels = true;
    public bool UseAllLevels
    {
        get => _useAllLevels;
        set => SetProperty(ref _useAllLevels, value);
    }

    public RelayCommand SelectAllCommand => new RelayCommand(_ =>
    {
        foreach (var level in Levels)
            level.IsSelected = true;
    });

    public RelayCommand SelectNoneCommand => new RelayCommand(_ =>
    {
        foreach (var level in Levels)
            level.IsSelected = false;
    });

    public SpaceTransferViewModel(IEnumerable<LevelOption> levels)
    {
        Levels = new ObservableCollection<LevelOption>(levels);
    }

    public HashSet<string> SelectedLevelNames()
    {
        return new HashSet<string>(Levels.Where(l => l.IsSelected).Select(l => l.Name), System.StringComparer.OrdinalIgnoreCase);
    }
}
