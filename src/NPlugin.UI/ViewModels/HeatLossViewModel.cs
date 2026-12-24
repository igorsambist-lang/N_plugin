using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using NPlugin.Core.HeatLoss.Settings;
using NPlugin.UI.Infrastructure;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.UI.ViewModels;

/// <summary>Вкладка мастера теплопотерь: условие завершения определяет доступность «Далее» (ТЗ п. 3.3.4).</summary>
public interface IHeatLossTab
{
    string Title { get; }

    /// <summary>Условие разблокировки «Далее» для этой вкладки.</summary>
    bool IsComplete { get; }

    /// <summary>Вкладка стала текущей (проверка данных при каждом открытии, ТЗ п. 3.2.5).</summary>
    void OnActivated();
}

/// <summary>Заголовок вкладки в шапке мастера.</summary>
public class HeatLossTabHeader : ViewModelBase
{
    public int Index { get; }
    public string Title { get; }

    private bool _isEnabled;
    public bool IsEnabled
    {
        get => _isEnabled;
        set => SetProperty(ref _isEnabled, value);
    }

    private bool _isCurrent;
    public bool IsCurrent
    {
        get => _isCurrent;
        set => SetProperty(ref _isCurrent, value);
    }

    private string _statusText = "";
    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    private string _nextActionText = "";
    public string NextActionText
    {
        get => _nextActionText;
        set => SetProperty(ref _nextActionText, value);
    }

    private int _severity;
    public int Severity
    {
        get => _severity;
        set => SetProperty(ref _severity, value);
    }

    public HeatLossTabHeader(int index, string title)
    {
        Index = index;
        Title = title;
    }
}

/// <summary>
/// Оркестратор мастера теплопотерь: строгий порядок вкладок Экспликация → Конструкции → Теплопотери (ТЗ п. 3.3).
/// «Далее» заблокирована, пока не заполнены пользовательские данные текущей вкладки; просмотр заблокированных
/// вкладок без редактирования; «Назад» без ограничений; индикатор «требуется пересчёт» (п. 3.3.5).
/// </summary>
public class HeatLossViewModel : ViewModelBase
{
    public HeatLossProfile Profile { get; }

    public ExplicationViewModel Explication { get; }
    public ConstructionsViewModel Constructions { get; }
    public ResultsViewModel Results { get; }

    private readonly IReadOnlyList<IHeatLossTab> _tabs;
    public IReadOnlyList<HeatLossTabHeader> TabHeaders { get; }

    private int _currentTabIndex;
    public int CurrentTabIndex
    {
        get => _currentTabIndex;
        private set
        {
            if (_currentTabIndex == 2 && value != 2)
            {
                NeedsRecalculation = true;
                Results?.MarkCurrentResultStale();
            }
            if (SetProperty(ref _currentTabIndex, value))
            {
                OnPropertyChanged(nameof(CurrentTab));
                OnPropertyChanged(nameof(ShowRecalcIndicator));
                OnPropertyChanged(nameof(ShowNextButton));
                RefreshTabHeaders();
                _tabs[value].OnActivated();
            }
        }
    }

    public IHeatLossTab CurrentTab => _tabs[_currentTabIndex];

    private bool _busy;
    public bool Busy
    {
        get => _busy;
        set => SetProperty(ref _busy, value);
    }

    /// <summary>Данные изменены на предыдущих вкладках — на вкладке «Теплопотери» нужен пересчёт (ТЗ п. 3.3.5).</summary>
    public bool NeedsRecalculation { get; private set; }

    /// <summary>Индикатор виден только на финальной вкладке.</summary>
    public bool ShowRecalcIndicator => CurrentTabIndex == 2 && NeedsRecalculation;

    public bool ShowNextButton => CurrentTabIndex < 2;

    public ICommand GoNextCommand { get; }
    public ICommand GoBackCommand { get; }
    public ICommand SelectTabCommand { get; }

    /// <summary>Индикатор «требуется пересчёт» + действие закрытия окна («Сохранить и закрыть»).</summary>
    public Action CloseWindow { get; set; }

    public HeatLossViewModel(HeatLossProfile profile)
    {
        Profile = profile ?? new HeatLossProfile();
        Explication = new ExplicationViewModel(Profile);
        Constructions = new ConstructionsViewModel(Profile);
        Results = new ResultsViewModel(Profile);
        Explication.Owner = this;
        Constructions.Owner = this;
        Results.Owner = this;

        _tabs = new IHeatLossTab[] { Explication, Constructions, Results };
        TabHeaders = new[]
        {
            new HeatLossTabHeader(0, Explication.Title),
            new HeatLossTabHeader(1, Constructions.Title),
            new HeatLossTabHeader(2, Results.Title),
        };

        GoNextCommand = new RelayCommand(_ => GoNext(), _ => CanGoNext());
        GoBackCommand = new RelayCommand(_ => GoBack(), _ => CurrentTabIndex > 0 && !Busy);
        SelectTabCommand = new RelayCommand(
            p => CurrentTabIndex = (int)p,
            p => !Busy && p is int index && IsTabEnabled(index));

        RefreshTabHeaders();
    }

    /// <summary>Вызывается окном при загрузке: активация начальной вкладки (первая проверка экспликации).</summary>
    public void ActivateCurrentTab()
    {
        CurrentTab.OnActivated();
    }

    /// <summary>Доступность вкладки: 1 — после заполнения экспликации; 2 — после утверждения режима конструкций (ТЗ п. 3.3.4).</summary>
    public bool IsTabEnabled(int index)
    {
        if (index <= 0)
            return true;
        if (index == 1)
            return Explication.IsComplete;
        if (index == 2)
            return Constructions.IsApproved;
        return false;
    }

    /// <summary>Вызывается вкладками при изменении их состояния (заполнение данных, утверждение режима).</summary>
    public void RefreshState()
    {
        RefreshTabHeaders();
    }

    /// <summary>Сброс индикатора после пересчёта на вкладке «Теплопотери».</summary>
    public void MarkRecalculated()
    {
        NeedsRecalculation = false;
        OnPropertyChanged(nameof(ShowRecalcIndicator));
    }

    private bool CanGoNext()
    {
        if (Busy)
            return false;

        switch (CurrentTabIndex)
        {
            case 0:
                return Explication.IsComplete;
            case 1:
                return Constructions.IsComplete;
            default:
                return false; // финальная вкладка — «Далее» не требуется (ТЗ п. 3.3.4)
        }
    }

    private void GoNext()
    {
        // CanExecute гарантирует условия текущей вкладки — пропуск невозможен.
        if (CurrentTabIndex < _tabs.Count - 1)
            CurrentTabIndex++;
    }

    private void GoBack()
    {
        if (CurrentTabIndex == 2)
        {
            NeedsRecalculation = true;
        }

        if (CurrentTabIndex > 0)
            CurrentTabIndex--;
    }

    private void RefreshTabHeaders()
    {
        foreach (var header in TabHeaders)
        {
            header.IsEnabled = IsTabEnabled(header.Index);
            header.IsCurrent = header.Index == CurrentTabIndex;
            switch (header.Index)
            {
                case 0:
                    header.StatusText = Explication.IsComplete ? Loc.Get("Heat_StepReady") : Loc.Get("Heat_StepReview");
                    header.NextActionText = Explication.IsComplete ? Loc.Get("Heat_NextConstructions") : Loc.Get("Heat_NextCheckRooms");
                    header.Severity = Explication.IsComplete ? 0 : 1;
                    break;
                case 1:
                    header.StatusText = Constructions.IsApproved ? Loc.Get("Heat_StepReady") : Loc.Get("Heat_StepReview");
                    header.NextActionText = Constructions.IsApproved ? Loc.Get("Heat_NextResults") : Loc.Get("Heat_NextConfirmThermal");
                    header.Severity = Constructions.IsApproved ? 0 : 1;
                    break;
                default:
                    header.StatusText = Results.CurrentReport == null ? Loc.Get("Heat_StepWaiting") : Results.CurrentReport.Status == global::NPlugin.Core.HeatLoss.Reporting.HeatLossReportStatus.Verified ? Loc.Get("Heat_StepReady") : Loc.Get("Heat_StepPreliminary");
                    header.NextActionText = Results.CurrentReport == null ? Loc.Get("Heat_NextCalculate") : Results.CurrentReport.Status == global::NPlugin.Core.HeatLoss.Reporting.HeatLossReportStatus.Verified ? Loc.Get("Heat_NextExport") : Loc.Get("Heat_NextResolveProblems");
                    header.Severity = Results.CurrentReport == null ? 1 : Results.CurrentReport.Status == global::NPlugin.Core.HeatLoss.Reporting.HeatLossReportStatus.Verified ? 0 : 2;
                    break;
            }
        }
    }
}
