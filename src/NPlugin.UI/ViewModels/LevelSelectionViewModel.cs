using System.Collections.Generic;
using System.Collections.ObjectModel;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.ViewModels;

/// <summary>Уровень в диалоге авторазмещения пространств (как в системной функции Revit, ТЗ п. 3.2.3).</summary>
public class LevelOption : ViewModelBase
{
    public string Name { get; set; }
    public double Elevation { get; set; }

    private bool _isSelected = true;
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

public class LevelSelectionViewModel : ViewModelBase
{
    public ObservableCollection<LevelOption> Levels { get; }

    public LevelSelectionViewModel(IEnumerable<LevelOption> levels)
    {
        Levels = new ObservableCollection<LevelOption>(levels);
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

    public IEnumerable<LevelOption> SelectedLevels => Levels;
}
