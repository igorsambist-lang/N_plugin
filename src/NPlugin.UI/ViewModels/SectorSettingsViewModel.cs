using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Settings;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.ViewModels;

/// <summary>Строка сектора в таблице настроек: ручная правка отвязывает сектор от опорного угла (ТЗ п. 3.8.5).</summary>
public class SectorRow : ViewModelBase
{
    private readonly SectorTable _table;
    private readonly Sector _sector;
    private readonly SectorSettingsViewModel _parent;

    public SectorRow(SectorTable table, Sector sector, SectorSettingsViewModel parent)
    {
        _table = table;
        _sector = sector;
        _parent = parent;
    }

    public string RumbName => _sector.Rumb.ToRussian();

    public double Start
    {
        get => _sector.Start;
        set
        {
            _table.SetSectorStart(_sector.Rumb, value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsManual));
            _parent.NotifySectorsChanged();
        }
    }

    public bool IsManual => _sector.IsManual;

    /// <summary>Публичное обновление после синхронного сдвига таблицы (SetBase/Reset).</summary>
    public void Refresh()
    {
        OnPropertyChanged(nameof(Start));
        OnPropertyChanged(nameof(IsManual));
    }
}

/// <summary>Настройка секторов румбов (вариант C, ТЗ п. 3.8.5): роза ветров + таблица + сброс; режим севера — профиль.</summary>
public class SectorSettingsViewModel : ViewModelBase
{
    private readonly SectorTable _table;
    private readonly HeatLossProfile _profile;

    public ObservableCollection<SectorRow> Rows { get; } = new ObservableCollection<SectorRow>();

    public IList<Sector> Sectors => _table.Sectors;

    public double BaseAzimuth
    {
        get => _table.BaseAzimuth;
        set
        {
            _table.SetBase(value);
            OnPropertyChanged();
            NotifySectorsChanged();
        }
    }

    public NorthMode North
    {
        get => _profile.North;
        set
        {
            _profile.North = value;
            OnPropertyChanged();
        }
    }

    public RelayCommand ResetCommand { get; }

    /// <summary>Сигнал перерисовки розы (ручные правки секторов, сброс).</summary>
    public event Action RefreshRequested;

    public SectorSettingsViewModel(HeatLossProfile profile)
    {
        _profile = profile;
        _table = profile.Sectors;
        ResetCommand = new RelayCommand(_ =>
        {
            _table.ResetToStandard();
            OnPropertyChanged(nameof(BaseAzimuth));
            NotifySectorsChanged();
        });
        RefreshRows();
    }

    public void NotifySectorsChanged() => RefreshRequested?.Invoke();

    private void RefreshRows()
    {
        Rows.Clear();
        foreach (var sector in _table.Sectors)
            Rows.Add(new SectorRow(_table, sector, this));
    }
}
