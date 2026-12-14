using System.Collections.Generic;
using System.Collections.ObjectModel;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.ViewModels;

public enum MismatchResolution
{
    /// <summary>Массовая повторная привязка (все несоответствия).</summary>
    UpdateAll,

    /// <summary>Повторная привязка только выделенных строк.</summary>
    UpdateSelected,

    /// <summary>Оставить как есть — ко всем несоответствиям, без изменений.</summary>
    KeepAll,
}

/// <summary>Строка несоответствия «помещение ↔ пространство» (ТЗ п. 3.2.6).</summary>
public class MismatchRow : ViewModelBase
{
    public string SpaceId { get; set; }
    public string RoomNumber { get; set; }
    public string RoomName { get; set; }
    public string SpaceNumber { get; set; }
    public string SpaceName { get; set; }

    private bool _isSelected = true;
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

/// <summary>Диалог несоответствий: открывается только при наличии расхождений, строки подсвечены жёлтым.</summary>
public class MismatchViewModel : ViewModelBase
{
    public ObservableCollection<MismatchRow> Rows { get; }

    public MismatchResolution Result { get; private set; } = MismatchResolution.KeepAll;

    public MismatchViewModel(IEnumerable<MismatchRow> rows)
    {
        Rows = new ObservableCollection<MismatchRow>(rows);
    }

    public void Resolve(MismatchResolution resolution)
    {
        Result = resolution;
    }
}
