using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Reporting;
using NPlugin.Core.HeatLoss.Rules;
using NPlugin.Core.HeatLoss.Settings;
using NPlugin.UI.Infrastructure;
using NPlugin.UI.Views.HeatLoss;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.UI.ViewModels;

/// <summary>Строка экспликации: обёртка над доменной моделью; правки сразу уходят в модель через событие.</summary>
public class RoomExplicationRow : ViewModelBase
{
    private readonly RoomExplication _room;
    private ExplicationViewModel _parent;

    public RoomExplicationRow(RoomExplication room)
    {
        _room = room;
    }

    internal void Attach(ExplicationViewModel parent)
    {
        _parent = parent;
    }

    public string SpaceId => _room.SpaceId;
    public string RoomId => _room.RoomId;
    public string Number => _room.Number;
    public string Name => _room.Name;
    public string LevelName => _room.LevelName;
    public double RoomArea => _room.RoomArea;
    public double SpaceArea => _room.SpaceArea;
    public double Volume => _room.Volume;
    public string BindingStatus => _room.BindingStatus;
    public bool HasSpace => _room.HasSpace;

    public string DecisionKey => _room.DecisionKey;
    public HeatLossZoneDecisionKind ZoneDecision
    {
        get => _room.Decision.Kind;
        set
        {
            if (value == _room.Decision.Kind) return;
            _room.Decision.Kind = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsComplete));
            OnPropertyChanged(nameof(IsExcluded));
            _parent?.NotifyDecision(this);
        }
    }

    public string DecisionReason
    {
        get => _room.Decision.Reason;
        set
        {
            if (value == _room.Decision.Reason) return;
            _room.Decision.Reason = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsComplete));
            OnPropertyChanged(nameof(IsExcluded));
            _parent?.NotifyDecision(this);
        }
    }

    public bool IsExcluded => _room.IsExcluded;

    public double? Temperature
    {
        get => _room.Temperature;
        set
        {
            if (value.HasValue && (double.IsNaN(value.Value) || double.IsInfinity(value.Value) || value.Value <= -273.15 || value.Value > 100.0)) return;
            _room.Temperature = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsComplete));
            _parent?.NotifyEdit(this, nameof(Temperature));
        }
    }

    public double Ventilation
    {
        get => _room.Ventilation;
        set
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value < 0.0) return;
            _room.Ventilation = value;
            _room.IsVentilationConfirmed = true;
            _room.VentilationSource = "User.Explication.Ventilation";
            _room.VentilationRevision = "manual:" + _room.SpaceId;
            OnPropertyChanged();
            _parent?.NotifyEdit(this, nameof(Ventilation));
        }
    }

    public bool IsCorner
    {
        get => _room.IsCorner;
        set
        {
            _room.IsCorner = value;
            OnPropertyChanged();
            _parent?.NotifyEdit(this, nameof(IsCorner));
        }
    }

    /// <summary>Заполнены обе температуры (вентиляция 0 — валидное значение, ТЗ п. 3.3.4).</summary>
    public bool IsComplete => _room.IsComplete;
}

/// <summary>
/// Вкладка «Экспликация помещений» (ТЗ п. 3.2, 3.4). Данные приходят из сервиса через ApplySync;
/// все обращения к Revit — события, к которым подписывается HeatLossService.
/// </summary>
public class ExplicationViewModel : ViewModelBase, IHeatLossTab
{
    private readonly HeatLossProfile _profile;

    public string Title => Loc.Get("Heat_TabExplication");

    /// <summary>Родительский оркестратор (обновляет доступность вкладок после синхронизации).</summary>
    public HeatLossViewModel Owner { get; set; }

    public ObservableCollection<RoomExplicationRow> Rooms { get; } = new ObservableCollection<RoomExplicationRow>();

    /// <summary>Представление с группировкой по уровням, фильтрацией и сортировкой.</summary>
    public System.ComponentModel.ICollectionView RoomsView { get; }

    private string _filterNumber = "";
    public string FilterNumber { get => _filterNumber; set { _filterNumber = value; ApplyFilter(); } }
    private string _filterName = "";
    public string FilterName { get => _filterName; set { _filterName = value; ApplyFilter(); } }
    private string _filterLevel = "";
    public string FilterLevel { get => _filterLevel; set { _filterLevel = value; ApplyFilter(); } }

    private bool _showFilters;
    public bool ShowFilters
    {
        get => _showFilters;
        private set => SetProperty(ref _showFilters, value);
    }

    public RelayCommand ToggleFiltersCommand { get; }

    /// <summary>Уровни для выпадающего фильтра (без повторов).</summary>
    public ObservableCollection<string> LevelFilterOptions { get; } = new ObservableCollection<string>();

    private string _rowsCounter = Loc.Get("Common_RowsZero");
    public string RowsCounter
    {
        get => _rowsCounter;
        private set => SetProperty(ref _rowsCounter, value);
    }

    public RelayCommand ResetFiltersCommand { get; }

    /// <summary>Маппинг колонок на параметры категории «Пространство» (ТЗ п. 3.4.2).</summary>
    public ParameterMapping Mapping => _profile.Mapping;

    private string _modelLabel = Loc.Get("Heat_ModelNotSelected");
    public string ModelLabel
    {
        get => _modelLabel;
        private set => SetProperty(ref _modelLabel, value);
    }

    private bool _modelSelected;
    public bool ModelSelected
    {
        get => _modelSelected;
        private set
        {
            if (SetProperty(ref _modelSelected, value))
            {
                OnPropertyChanged(nameof(ShowGrid));
                OnPropertyChanged(nameof(ShowSetupPanel));
            }
        }
    }

    private bool _hasSpaces;
    public bool HasSpaces
    {
        get => _hasSpaces;
        private set
        {
            if (SetProperty(ref _hasSpaces, value))
            {
                OnPropertyChanged(nameof(ShowGrid));
                OnPropertyChanged(nameof(ShowSetupPanel));
                OnPropertyChanged(nameof(SetupText));
            }
        }
    }

    /// <summary>Помещений без пространства — пока > 0, доступно авторазмещение (ТЗ п. 3.2.2).</summary>
    private int _roomsWithoutSpaces;
    public int RoomsWithoutSpaces
    {
        get => _roomsWithoutSpaces;
        private set
        {
            if (SetProperty(ref _roomsWithoutSpaces, value))
            {
                OnPropertyChanged(nameof(ShowSetupPanel));
                OnPropertyChanged(nameof(SetupText));
            }
        }
    }

    public string SetupText => HasSpaces
        ? Loc.Get("Heat_RoomsWithoutSpacePrefix") + RoomsWithoutSpaces + Loc.Get("Heat_PlaceMissingHint")
        : Loc.Get("Heat_NoSpacesInModel");

    private bool _busy;
    public bool Busy
    {
        get => _busy;
        set => SetProperty(ref _busy, value);
    }

    private string _status = "";
    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    public bool ShowGrid => Rooms.Count > 0 && !Busy;
    public bool ShowSetupPanel => !Busy && (!HasSpaces || Rooms.Any(row => !row.HasSpace && !row.IsExcluded));

    public bool IsComplete => Rooms.Any(r => r.HasSpace && !r.IsExcluded) && Rooms.All(r => r.IsComplete);

    public IReadOnlyDictionary<HeatLossZoneDecisionKind, string> ZoneDecisionOptions { get; } =
        new Dictionary<HeatLossZoneDecisionKind, string>
        {
            [HeatLossZoneDecisionKind.Automatic] = "По модели",
            [HeatLossZoneDecisionKind.Standalone] = "Самостоятельная зона",
            [HeatLossZoneDecisionKind.Excluded] = "Исключить",
        };

    internal void NotifyDecision(RoomExplicationRow row)
    {
        if (string.IsNullOrWhiteSpace(row.DecisionKey)) return;
        _profile.ZoneDecisions = _profile.ZoneDecisions ?? new Dictionary<string, HeatLossZoneDecision>();
        if (row.ZoneDecision == HeatLossZoneDecisionKind.Automatic)
            _profile.ZoneDecisions.Remove(row.DecisionKey);
        else
            _profile.ZoneDecisions[row.DecisionKey] = new HeatLossZoneDecision { Kind = row.ZoneDecision, Reason = row.DecisionReason };
        OnPropertyChanged(nameof(IsComplete));
        OnPropertyChanged(nameof(ShowSetupPanel));
        Owner?.Results.MarkCurrentResultStale();
        Owner?.RefreshState();
    }

    public RelayCommand SelectModelCommand { get; }
    public RelayCommand PlaceSpacesCommand { get; }
    public RelayCommand TransferCommand { get; }
    public RelayCommand ReloadCommand { get; }
    public RelayCommand MappingSettingsCommand { get; }

    /// <summary>Выбор модели АР и связанных моделей (ТЗ п. 3.1.1).</summary>
    public event Action ModelSelectionRequested;

    /// <summary>Авторазмещение пространств (ТЗ п. 3.2.2–3.2.4).</summary>
    public event Action PlacementRequested;

    /// <summary>Перенос имён и номеров из помещений (аналог системного «Именование пространств»).</summary>
    public event Action TransferRequested;

    /// <summary>Повторная синхронизация экспликации с моделью (проверка при каждом открытии, ТЗ п. 3.2.5).</summary>
    public event Action ReloadRequested;

    /// <summary>Пользовательская правка — запись значений в параметры пространства (ТЗ п. 3.4.3).</summary>
    public event Action<RoomExplicationRow, string> EditCommitted;

    public ExplicationViewModel(HeatLossProfile profile)
    {
        _profile = profile;
        ModelSelected = !string.IsNullOrEmpty(profile.ModelPath);
        if (ModelSelected)
            ModelLabel = System.IO.Path.GetFileName(profile.ModelPath);

        RoomsView = System.Windows.Data.CollectionViewSource.GetDefaultView(Rooms);
        RoomsView.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(RoomExplicationRow.LevelName)));
        RoomsView.Filter = FilterRoom;

        ResetFiltersCommand = new RelayCommand(_ =>
        {
            _filterNumber = _filterName = _filterLevel = "";
            OnPropertyChanged(nameof(FilterNumber));
            OnPropertyChanged(nameof(FilterName));
            OnPropertyChanged(nameof(FilterLevel));
            ApplyFilter();
        });

        ToggleFiltersCommand = new RelayCommand(_ => ShowFilters = !ShowFilters);

        SelectModelCommand = new RelayCommand(_ => ModelSelectionRequested?.Invoke(), _ => !Busy);
        PlaceSpacesCommand = new RelayCommand(_ => PlacementRequested?.Invoke(), _ => !Busy && ModelSelected);
        TransferCommand = new RelayCommand(_ => TransferRequested?.Invoke(), _ => !Busy && ModelSelected);
        ReloadCommand = new RelayCommand(_ => ReloadRequested?.Invoke(), _ => !Busy && ModelSelected);
        MappingSettingsCommand = new RelayCommand(_ =>
        {
            new MappingSettingsWindow(_profile.Mapping).ShowDialog();
        });
    }

    /// <summary>Проверка при каждом открытии вкладки (ТЗ п. 3.2.5).</summary>
    public void OnActivated()
    {
        if (!Busy && ModelSelected)
            ReloadRequested?.Invoke();
    }

    public void SetBusy(bool busy)
    {
        Busy = busy;
        OnPropertyChanged(nameof(ShowGrid));
        OnPropertyChanged(nameof(ShowSetupPanel));
    }

    /// <summary>Сервис передаёт актуальные данные экспликации.</summary>
    public void ApplySync(ExplicationSyncResult result)
    {
        Rooms.Clear();
        foreach (var room in result.Rooms)
        {
            var row = new RoomExplicationRow(room);
            row.Attach(this);
            Rooms.Add(row);
        }

        ApplyFilter();

        LevelFilterOptions.Clear();
        foreach (var level in result.Rooms.Select(r => r.LevelName ?? "").Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(l => l, StringComparer.OrdinalIgnoreCase))
            LevelFilterOptions.Add(level);

        HasSpaces = result.HasSpaces;
        OnPropertyChanged(nameof(ShowGrid));
        OnPropertyChanged(nameof(ShowSetupPanel));
        RoomsWithoutSpaces = result.RoomsWithoutSpaces;
        ModelSelected = result.ModelFound;
        ModelLabel = result.ModelLabel;
        Status = result.Status ?? "";
        OnPropertyChanged(nameof(IsComplete));
        Owner?.RefreshState();
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }

    private void ApplyFilter()
    {
        if (RoomsView == null)
            return;
        RoomsView.Refresh();
        var visible = 0;
        foreach (var _ in RoomsView)
            visible++;
        RowsCounter = Loc.Get("Common_RowsPrefix") + visible + Loc.Get("Common_Of") + Rooms.Count;
    }

    private bool FilterRoom(object item)
    {
        if (!(item is RoomExplicationRow row))
            return false;

        return Matches(row.Number, _filterNumber)
            && Matches(row.Name, _filterName)
            && Matches(row.LevelName, _filterLevel);
    }

    private static bool Matches(string value, string filter)
    {
        return string.IsNullOrWhiteSpace(filter)
               || (value ?? "").IndexOf(filter.Trim(), StringComparison.OrdinalIgnoreCase) >= 0;
    }

    internal void NotifyEdit(RoomExplicationRow row, string field)
    {
        if (row.HasSpace)
            EditCommitted?.Invoke(row, field);
        OnPropertyChanged(nameof(IsComplete));
        OnPropertyChanged(nameof(ShowSetupPanel));
        Owner?.Results.MarkCurrentResultStale();
        Owner?.RefreshState();
    }

    /// <summary>Статусная строка из представления (например, результат вставки).</summary>
    public void SetStatusNote(string text)
    {
        Status = text;
    }
}

/// <summary>
/// Вкладка «Конструкции» (ТЗ п. 3.5): режимы «по умолчанию»/«автоанализ», ручное управление перечнем
/// типов, утверждение режима, предпросмотр сбора. Данные — профиль; обращения к модели — события.
/// </summary>
public class ConstructionsViewModel : ViewModelBase, IHeatLossTab
{
    private readonly HeatLossProfile _profile;

    public string Title => Loc.Get("Heat_TabConstructions");

    /// <summary>Родительский оркестратор.</summary>
    public HeatLossViewModel Owner { get; set; }

    /// <summary>Категории для выбора в таблице типов.</summary>
    public KnownCategory[] Categories => KnownCategories.All;

    /// <summary>Перечень типов (объекты — из профиля; правки сохраняются автоматически).</summary>
    public ObservableCollection<ConstructionTypeDef> Types { get; } = new ObservableCollection<ConstructionTypeDef>();

    private ConstructionsMode _mode;
    public ConstructionsMode Mode
    {
        get => _mode;
        set
        {
            if (SetProperty(ref _mode, value))
                IsApproved = false; // смена режима требует повторного утверждения
        }
    }

    /// <summary>Утверждение = выбор режима (ТЗ п. 3.5.5).</summary>
    public bool IsApproved { get; private set; }

    public bool IsComplete => IsApproved;

    private bool _busy;
    public bool Busy
    {
        get => _busy;
        set
        {
            if (SetProperty(ref _busy, value))
                Owner?.RefreshState();
        }
    }

    private ConstructionTypeDef _selectedType;
    public ConstructionTypeDef SelectedType
    {
        get => _selectedType;
        set
        {
            if (SetProperty(ref _selectedType, value))
                OnPropertyChanged(nameof(SelectedResistanceText));
        }
    }

    public string SelectedResistanceText
    {
        get => SelectedType != null && _profile.TypeThermal.TryGetValue(SelectedType.Code ?? "", out var value)
            ? value.R.ToString(System.Globalization.CultureInfo.CurrentCulture) : "";
        set
        {
            if (SelectedType == null || string.IsNullOrWhiteSpace(SelectedType.Code))
                return;
            if (double.TryParse((value ?? "").Replace(',', '.'), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var resistance)
                && resistance > 0 && !double.IsInfinity(resistance))
            {
                if (!_profile.TypeThermal.TryGetValue(SelectedType.Code, out var existing))
                    _profile.TypeThermal[SelectedType.Code] = existing = new TypeThermalProps();
                existing.R = resistance;
            }
            else
                _profile.TypeThermal.Remove(SelectedType.Code);
            OnPropertyChanged();
            Owner?.Results.MarkCurrentResultStale();
        }
    }

    private string _previewText = "";
    public string PreviewText
    {
        get => _previewText;
        private set => SetProperty(ref _previewText, value);
    }

    public bool ShowPreview => IsApproved;

    public RelayCommand AutoAnalyzeCommand { get; }
    public RelayCommand ApproveCommand { get; }
    public RelayCommand AddTypeCommand { get; }
    public RelayCommand RemoveTypeCommand { get; }
    public RelayCommand ResetTypesCommand { get; }

    /// <summary>Автоанализ используемых в модели типов семейств (ТЗ п. 3.5.3).</summary>
    public event Action AutoAnalysisRequested;

    /// <summary>Утвердить выбранный режим — снимает блокировку «Далее», запускает предпросмотр.</summary>
    public event Action ApprovalRequested;

    /// <summary>Обновить предпросмотр сбора (после правок перечня).</summary>
    public event Action PreviewRequested;

    public ConstructionsViewModel(HeatLossProfile profile)
    {
        _profile = profile;
        _mode = profile.ConstructionsMode;
        IsApproved = false;
        RebuildTypes();

        AutoAnalyzeCommand = new RelayCommand(_ => AutoAnalysisRequested?.Invoke(),
            _ => !Busy && Mode == ConstructionsMode.AutoAnalysis);
        ApproveCommand = new RelayCommand(_ =>
        {
            _profile.ConstructionsMode = Mode;
            IsApproved = true;
            ApprovalRequested?.Invoke();
        }, _ => !Busy);
        AddTypeCommand = new RelayCommand(_ =>
        {
            var def = new ConstructionTypeDef { Code = SuggestCode(), Name = Loc.Get("Constructions_NewType"), Approved = true };
            _profile.ConstructionTypes.Add(def);
            Types.Add(def);
        }, _ => !Busy);
        RemoveTypeCommand = new RelayCommand(_ =>
        {
            if (SelectedType == null)
                return;
            _profile.ConstructionTypes.Remove(SelectedType);
            Types.Remove(SelectedType);
            PreviewRequested?.Invoke();
        }, _ => !Busy && SelectedType != null);
        ResetTypesCommand = new RelayCommand(_ =>
        {
            _profile.ConstructionTypes = ConstructionTypeCatalog.Defaults();
            RebuildTypes();
            PreviewRequested?.Invoke();
        }, _ => !Busy);
    }

    public void OnActivated()
    {
        if (IsApproved)
            PreviewRequested?.Invoke();
    }

    public void SetBusy(bool busy)
    {
        Busy = busy;
    }

    /// <summary>Сервис передаёт результат автоанализа — перечень типов заменяется (логика B, ТЗ п. 3.5.5).</summary>
    public void ReplaceTypes(IReadOnlyList<ConstructionTypeDef> types)
    {
        _profile.ConstructionTypes = types.ToList();
        RebuildTypes();
    }

    /// <summary>Результат предпросмотра сбора.</summary>
    public void SetPreview(int segmentCount, IReadOnlyDictionary<string, int> unapproved)
    {
        var text = Loc.Get("Heat_CollectedApprovedTypes") + segmentCount;
        if (unapproved.Count > 0)
        {
            text += Loc.Get("Heat_UnapprovedExcludedSuffix")
                    + string.Join(", ", unapproved.Select(u => u.Key + " (" + u.Value + ")"));
        }

        PreviewText = text;
    }

    private void RebuildTypes()
    {
        Types.Clear();
        foreach (var type in _profile.ConstructionTypes)
            Types.Add(type);
    }

    private string SuggestCode()
    {
        var max = 0;
        foreach (var type in Types)
        {
            var code = type.Code ?? "";
            var digits = 0;
            var splitAt = 0;
            while (splitAt < code.Length && !char.IsDigit(code[splitAt]))
                splitAt++;
            if (splitAt > 0 && splitAt < code.Length && int.TryParse(code.Substring(splitAt), out var index))
                max = Math.Max(max, index);
        }

        return "Т" + (max + 1);
    }
}

/// <summary>Проблемный элемент в списке (обёртка с уведомлением UI).</summary>
public class ProblemRow : ViewModelBase
{
    private readonly ProblemItem _problem;

    public ProblemRow(ProblemItem problem)
    {
        _problem = problem;
    }

    public ProblemKind Kind => _problem.Kind;
    public string Message => _problem.Message;
    public string RoomNumber => _problem.RoomNumber;
    public string ElementId => _problem.ElementId;

    public bool Resolved
    {
        get => _problem.Resolved;
        set
        {
            if (_problem.Resolved == value)
                return;
            _problem.Resolved = value;
            OnPropertyChanged();
        }
    }
}

/// <summary>Уровень в выборе области анализа.</summary>
public class ScopeLevelOption
{
    public string Name { get; set; }
    public int SpaceCount { get; set; }
    public override string ToString() => Name + " (" + SpaceCount + ")";
}

/// <summary>Пространство в выборе области анализа.</summary>
public class ScopeSpaceOption
{
    public string Id { get; set; }
    public string Label { get; set; }
    public override string ToString() => Label;
}

/// <summary>
/// Вкладка «Теплопотери» (ТЗ п. 3.9.1, 3.10, 3.11): область анализа с предпросмотром,
/// единственная кнопка «Рассчитать», таблица результатов с фильтрацией/сортировкой,
/// два прогресс-бара и отмена, сводка, проблемные элементы, журнал.
/// </summary>
public class ResultsViewModel : ViewModelBase, IHeatLossTab
{
    private readonly HeatLossProfile _profile;

    public string Title => Loc.Get("Title_HeatLoss_2");

    public HeatLossViewModel Owner { get; set; }

    public bool IsComplete => true; // финальная вкладка — «Далее» не требуется

    public Sp50Edition GroundEdition
    {
        get => _profile.GroundEdition;
        set
        {
            _profile.GroundEdition = value;
            OnPropertyChanged();
            MarkCurrentResultStale();
        }
    }

    /// <summary>Пользовательская отметка земли, м; пусто — по топотелу/0.000 (ТЗ п. 3.9.3).</summary>
    public string DesignTemperatureText
    {
        get => _profile.DesignTOut?.ToString(System.Globalization.CultureInfo.CurrentCulture) ?? "";
        set
        {
            if (double.TryParse((value ?? "").Replace(',', '.'), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var temperature)
                && temperature > -273.15 && temperature < 100)
                _profile.DesignTOut = temperature;
            else
                _profile.DesignTOut = null;
            OnPropertyChanged();
            MarkCurrentResultStale();
        }
    }

    public string WindSpeedText
    {
        get => _profile.DesignWindSpeed?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";
        set
        {
            if (string.IsNullOrWhiteSpace(value)) _profile.DesignWindSpeed = null;
            else if (double.TryParse(value.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var speed)
                && speed >= 0 && !double.IsInfinity(speed)) _profile.DesignWindSpeed = speed;
            else return;
            OnPropertyChanged(); MarkCurrentResultStale();
        }
    }
    public string ClimateSource
    {
        get => _profile.ClimateSource ?? "";
        set { _profile.ClimateSource = value; OnPropertyChanged(); MarkCurrentResultStale(); }
    }

    public string InfiltrationNotApplicableReason
    {
        get => _profile.InfiltrationNotApplicableReason ?? "";
        set { _profile.InfiltrationNotApplicableReason = value; OnPropertyChanged(); MarkCurrentResultStale(); }
    }

    public string GroundLevelText
    {
        get => _profile.GroundLevelOffset?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";
        set
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                _profile.GroundLevelOffset = null;
            }
            else if (double.TryParse(value.Replace(',', '.'), System.Globalization.NumberStyles.Float,
                         System.Globalization.CultureInfo.InvariantCulture, out var parsed))
            {
                _profile.GroundLevelOffset = parsed;
            }

            OnPropertyChanged();
            MarkCurrentResultStale();
        }
    }

    // ---- Область анализа (ТЗ п. 3.10.1–3.10.2) ----

    private AnalysisScopeKind _scopeKind = AnalysisScopeKind.WholeModel;
    public AnalysisScopeKind ScopeKind
    {
        get => _scopeKind;
        set
        {
            if (SetProperty(ref _scopeKind, value))
            {
                MarkCurrentResultStale();
                UpdateScopePreview();
            }
        }
    }

    public ObservableCollection<ScopeLevelOption> Levels { get; } = new ObservableCollection<ScopeLevelOption>();
    public ObservableCollection<ScopeSpaceOption> Spaces { get; } = new ObservableCollection<ScopeSpaceOption>();
    private bool _updatingScopeOptions;

    private ScopeLevelOption _selectedLevel;
    public ScopeLevelOption SelectedLevel
    {
        get => _selectedLevel;
        set
        {
            if (SetProperty(ref _selectedLevel, value))
            {
                if (!_updatingScopeOptions)
                    MarkCurrentResultStale();
                UpdateScopePreview();
            }
        }
    }

    private ScopeSpaceOption _selectedSpace;
    public ScopeSpaceOption SelectedSpace
    {
        get => _selectedSpace;
        set
        {
            if (SetProperty(ref _selectedSpace, value))
            {
                if (!_updatingScopeOptions)
                    MarkCurrentResultStale();
                UpdateScopePreview();
            }
        }
    }

    private string _scopePreview = "";
    public string ScopePreview
    {
        get => _scopePreview;
        private set => SetProperty(ref _scopePreview, value);
    }

    public bool ShowLevelSelector => ScopeKind == AnalysisScopeKind.Level;
    public bool ShowSpaceSelector => ScopeKind == AnalysisScopeKind.SingleSpace;

    public AnalysisScope CaptureScope()
    {
        return new AnalysisScope
        {
            Kind = ScopeKind,
            LevelName = SelectedLevel?.Name,
            SpaceId = SelectedSpace?.Id,
            SpaceLabel = SelectedSpace?.Label,
        };
    }

    // ---- Прогресс (ТЗ п. 3.10.6) ----

    private bool _showProgress;
    public bool ShowProgress
    {
        get => _showProgress;
        private set => SetProperty(ref _showProgress, value);
    }

    private int _globalProgress;
    private int _exportStagesDone;
    public int GlobalProgress
    {
        get => _globalProgress;
        private set => SetProperty(ref _globalProgress, value);
    }

    private string _globalText = "";
    public string GlobalText
    {
        get => _globalText;
        private set => SetProperty(ref _globalText, value);
    }

    private int _localProgress;
    public int LocalProgress
    {
        get => _localProgress;
        private set => SetProperty(ref _localProgress, value);
    }

    private string _localText = "";
    public string LocalText
    {
        get => _localText;
        private set => SetProperty(ref _localText, value);
    }

    public bool CancelRequested { get; private set; }

    // ---- Результаты (ТЗ п. 3.10.4–3.10.5) ----

    public ObservableCollection<ConstructionRow> Rows { get; } = new ObservableCollection<ConstructionRow>();
    public ObservableCollection<HeatLossZoneReport> ZoneRows { get; } = new ObservableCollection<HeatLossZoneReport>();
    public System.ComponentModel.ICollectionView RowsView { get; }

    private HeatLossReportSnapshot _currentReport;
    public HeatLossReportSnapshot CurrentReport
    {
        get => _currentReport;
        private set
        {
            if (SetProperty(ref _currentReport, value))
            {
                OnPropertyChanged(nameof(HasReport));
                OnPropertyChanged(nameof(CanWrite));
                OnPropertyChanged(nameof(ReportRevision));
                OnPropertyChanged(nameof(ReportStatus));
            }
        }
    }

    public bool HasReport => CurrentReport != null;
    public bool CanWrite => CurrentReport?.Status == HeatLossReportStatus.Verified && !Busy;
    public string ReportRevision => CurrentReport?.InputRevision ?? "—";
    public string ReportStatus => CurrentReport == null ? "" : CurrentReport.Status == HeatLossReportStatus.Verified ? Loc.Get("Heat_ReportVerified") : Loc.Get("Heat_ReportPreliminary");

    private string _filterLevel = "";
    public string FilterLevel { get => _filterLevel; set { _filterLevel = value; ApplyFilter(); } }
    private string _filterRoom = "";
    public string FilterRoom { get => _filterRoom; set { _filterRoom = value; ApplyFilter(); } }
    private string _filterName = "";
    public string FilterName { get => _filterName; set { _filterName = value; ApplyFilter(); } }
    private string _filterType = "";
    public string FilterType { get => _filterType; set { _filterType = value; ApplyFilter(); } }
    private string _filterRumb = "";
    public string FilterRumb { get => _filterRumb; set { _filterRumb = value; ApplyFilter(); } }
    private string _filterCount = "";
    public string FilterCount { get => _filterCount; set { _filterCount = value; ApplyFilter(); } }
    private string _filterA = "";
    public string FilterA { get => _filterA; set { _filterA = value; ApplyFilter(); } }
    private string _filterB = "";
    public string FilterB { get => _filterB; set { _filterB = value; ApplyFilter(); } }
    private string _filterF = "";
    public string FilterF { get => _filterF; set { _filterF = value; ApplyFilter(); } }

    private bool _showFilters;
    public bool ShowFilters
    {
        get => _showFilters;
        private set => SetProperty(ref _showFilters, value);
    }

    public RelayCommand ToggleFiltersCommand { get; }

    /// <summary>Уровни для выпадающего фильтра (без повторов).</summary>
    public ObservableCollection<string> LevelFilterOptions { get; } = new ObservableCollection<string>();

    private string _rowsCounter = Loc.Get("Common_RowsZero");
    public string RowsCounter
    {
        get => _rowsCounter;
        private set => SetProperty(ref _rowsCounter, value);
    }

    public ObservableCollection<string> UnapprovedItems { get; } = new ObservableCollection<string>();
    public bool ShowUnapproved => UnapprovedItems.Count > 0;

    // ---- Сводка и проблемные (ТЗ п. 3.10.7–3.10.8) ----

    private int _summarySeverity = -1;
    public int SummarySeverity
    {
        get => _summarySeverity;
        private set => SetProperty(ref _summarySeverity, value);
    }

    private string _summaryText = "";
    public string SummaryText
    {
        get => _summaryText;
        private set => SetProperty(ref _summaryText, value);
    }

    private string _statusNote = "";
    public string StatusNote
    {
        get => _statusNote;
        private set => SetProperty(ref _statusNote, value);
    }

    public ObservableCollection<ProblemRow> Problems { get; } = new ObservableCollection<ProblemRow>();

    private ProblemRow _selectedProblem;
    public ProblemRow SelectedProblem
    {
        get => _selectedProblem;
        set => SetProperty(ref _selectedProblem, value);
    }

    private bool _showProblemsPanel;
    public bool ShowProblemsPanel
    {
        get => _showProblemsPanel;
        set => SetProperty(ref _showProblemsPanel, value);
    }

    private string _journalNote = "";
    public string JournalNote
    {
        get => _journalNote;
        private set => SetProperty(ref _journalNote, value);
    }

    private bool _busy;
    public bool Busy
    {
        get => _busy;
        set
        {
            if (SetProperty(ref _busy, value))
            {
                OnPropertyChanged(nameof(CanWrite));
                Owner?.RefreshState();
            }
        }
    }

    public RelayCommand CalculateCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand ResetFiltersCommand { get; }
    public RelayCommand ShowElementCommand { get; }
    public RelayCommand RefreshProblemsCommand { get; }
    public RelayCommand ToggleProblemsCommand { get; }
    public RelayCommand SectorSettingsCommand { get; }
    public RelayCommand JournalSettingsCommand { get; }
    public RelayCommand ExportCommand { get; }
    public RelayCommand PreviewWriteCommand { get; }
    public RelayCommand WriteCommand { get; }
    public RelayCommand SaveAndCloseCommand { get; }

    public event Action ScopeOptionsRequested;
    public event Action CalculateRequested;
    public event Action CancelRequestedHandler;
    public event Action<string> ShowElementRequested;
    public event Action RefreshProblemsRequested;
    public event Action ExportRequested;
    public event Action PreviewWriteRequested;
    public event Action WriteRequested;
    public event Action SaveAndCloseRequested;

    private AnalysisSnapshot _snapshot;

    private HeatLossIntegratedInput _calculationInput;
    public RelayCommand ReviewInputCommand { get; }
    public RelayCommand ExportInputCommand { get; }
    public RelayCommand ImportInputCommand { get; }
    public RelayCommand ClearInputCommand { get; }

    public void SetCalculationInput(HeatLossIntegratedInput input)
    {
        _calculationInput = input;
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }

    private void ExportCalculationInput()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "JSON (*.json)|*.json", FileName = "heatloss-input.json" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var input = NPlugin.Core.Json.Deserialize<HeatLossIntegratedInput>(NPlugin.Core.Json.Serialize(_calculationInput));
            var existing = new HashSet<string>(input.Ground.Select(item => item.BoundaryId));
            foreach (var boundary in input.Transmission.Boundaries.Where(item => item.Environment == BoundaryEnvironment.Ground && !existing.Contains(item.BoundaryId)))
            {
                var zone = input.Transmission.Zones.FirstOrDefault(item => item.ZoneId == boundary.ZoneId);
                input.Ground.Add(new GroundConstructionInput
                {
                    ZoneId = boundary.ZoneId,
                    BoundaryId = boundary.BoundaryId,
                    Kind = boundary.ConstructionTypeCode?.StartsWith("НСГ", StringComparison.Ordinal) == true ? GroundConstructionKind.Wall : GroundConstructionKind.Floor,
                    TemperatureDeltaK = zone?.TemperatureC - input.Transmission.OutdoorTemperatureC,
                    Zones = new List<GroundZoneArea>(),
                });
            }
            System.IO.File.WriteAllText(dialog.FileName, NPlugin.Core.Json.Serialize(input));
            SetJournalNote("Шаблон исходных данных выгружен. Заполните подтверждённые данные Г.7 и воздушного баланса.");
        }
        catch (Exception ex) { SetJournalNote("Ошибка выгрузки исходных данных: " + ex.Message); }
    }

    private void ImportCalculationInput()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "JSON (*.json)|*.json" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var input = NPlugin.Core.Json.Deserialize<HeatLossIntegratedInput>(System.IO.File.ReadAllText(dialog.FileName));
            var revision = input?.Transmission?.GeometryRevision;
            if (string.IsNullOrWhiteSpace(revision) || _calculationInput == null
                || revision != _calculationInput.Transmission.GeometryRevision)
                throw new InvalidOperationException("Ревизия геометрии не совпадает. Рассчитайте модель и выгрузите актуальный шаблон.");
            _profile.SupplementalGeometryRevision = revision;
            _profile.GroundInputs = input.Ground ?? new List<GroundConstructionInput>();
            _profile.AirInput = input.Air;
            MarkCurrentResultStale();
            SetJournalNote("Исходные данные импортированы. Повторите расчёт для проверки.");
        }
        catch (Exception ex) { SetJournalNote("Ошибка импорта исходных данных: " + ex.Message); }
    }

    public ResultsViewModel(HeatLossProfile profile)
    {
        _profile = profile;
        RowsView = System.Windows.Data.CollectionViewSource.GetDefaultView(Rows);
        RowsView.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(ConstructionRow.LevelName)));
        RowsView.Filter = FilterRow;

        CalculateCommand = new RelayCommand(_ => CalculateRequested?.Invoke(), _ => !Busy);
        ReviewInputCommand = new RelayCommand(_ =>
        {
            var input = NPlugin.Core.Json.Deserialize<HeatLossIntegratedInput>(NPlugin.Core.Json.Serialize(_calculationInput));
            if (new HeatLossInputsWindow(input).ShowDialog() != true) return;
            _profile.SupplementalGeometryRevision = input.Transmission.GeometryRevision;
            _profile.GroundInputs = input.Ground;
            _profile.AirInput = input.Air;
            MarkCurrentResultStale();
            SetJournalNote("Исходные данные сохранены. Повторите расчёт для проверки.");
        }, _ => !Busy && _calculationInput != null);
        ExportInputCommand = new RelayCommand(_ => ExportCalculationInput(), _ => !Busy && _calculationInput != null);
        ImportInputCommand = new RelayCommand(_ => ImportCalculationInput(), _ => !Busy && _calculationInput != null);
        ClearInputCommand = new RelayCommand(_ => { _profile.GroundInputs.Clear(); _profile.AirInput = null; _profile.SupplementalGeometryRevision = null; MarkCurrentResultStale(); }, _ => !Busy);
        CancelCommand = new RelayCommand(_ =>
        {
            CancelRequested = true;
            CancelRequestedHandler?.Invoke();
        }, _ => Busy);
        ResetFiltersCommand = new RelayCommand(_ =>
        {
            _filterLevel = _filterRoom = _filterName = _filterType = _filterRumb = "";
            _filterCount = _filterA = _filterB = _filterF = "";
            OnPropertyChanged(nameof(FilterLevel)); OnPropertyChanged(nameof(FilterRoom));
            OnPropertyChanged(nameof(FilterName)); OnPropertyChanged(nameof(FilterType));
            OnPropertyChanged(nameof(FilterRumb)); OnPropertyChanged(nameof(FilterCount));
            OnPropertyChanged(nameof(FilterA)); OnPropertyChanged(nameof(FilterB)); OnPropertyChanged(nameof(FilterF));
            ApplyFilter();
        });
        ShowElementCommand = new RelayCommand(_ =>
        {
            if (SelectedProblem != null && !string.IsNullOrEmpty(SelectedProblem.ElementId))
                ShowElementRequested?.Invoke(SelectedProblem.ElementId);
        }, _ => SelectedProblem != null && !string.IsNullOrEmpty(SelectedProblem.ElementId));
        RefreshProblemsCommand = new RelayCommand(_ => RefreshProblemsRequested?.Invoke(),
            _ => Problems.Any(p => !p.Resolved));
        ToggleProblemsCommand = new RelayCommand(_ => ShowProblemsPanel = !ShowProblemsPanel);
        ToggleFiltersCommand = new RelayCommand(_ => ShowFilters = !ShowFilters);
        ExportCommand = new RelayCommand(_ => ExportRequested?.Invoke(), _ => HasReport && !Busy);
        PreviewWriteCommand = new RelayCommand(_ => PreviewWriteRequested?.Invoke(), _ => HasReport && !Busy);
        WriteCommand = new RelayCommand(_ => WriteRequested?.Invoke(), _ => CanWrite);
        SaveAndCloseCommand = new RelayCommand(_ =>
        {
            SaveAndCloseRequested?.Invoke();
            Owner?.CloseWindow?.Invoke();
        }, _ => !Busy);
        SectorSettingsCommand = new RelayCommand(_ =>
        {
            new SectorSettingsWindow(new SectorSettingsViewModel(_profile)).ShowDialog();
            MarkCurrentResultStale();
        });
        JournalSettingsCommand = new RelayCommand(_ =>
        {
            new JournalSettingsWindow(_profile.Journal).ShowDialog();
        });
    }

    public void OnActivated()
    {
        ScopeOptionsRequested?.Invoke();
    }

    public void SetBusy(bool busy)
    {
        Busy = busy;
        if (Owner != null)
            Owner.Busy = busy;
    }

    /// <summary>Сервис передаёт уровни и пространства для выбора области.</summary>
    public void SetScopeOptions(IEnumerable<ScopeLevelOption> levels, IEnumerable<ScopeSpaceOption> spaces)
    {
        _updatingScopeOptions = true;
        try
        {
            var keepLevel = SelectedLevel?.Name;
            var keepSpace = SelectedSpace?.Id;
            Levels.Clear();
            foreach (var level in levels)
                Levels.Add(level);
            Spaces.Clear();
            foreach (var space in spaces)
                Spaces.Add(space);
            SelectedLevel = Levels.FirstOrDefault(l => l.Name == keepLevel) ?? Levels.FirstOrDefault();
            SelectedSpace = Spaces.FirstOrDefault(s => s.Id == keepSpace) ?? Spaces.FirstOrDefault();
            UpdateScopePreview();
        }
        finally
        {
            _updatingScopeOptions = false;
        }
    }

    private void UpdateScopePreview()
    {
        OnPropertyChanged(nameof(ShowLevelSelector));
        OnPropertyChanged(nameof(ShowSpaceSelector));
        switch (ScopeKind)
        {
            case AnalysisScopeKind.WholeModel:
                ScopePreview = Loc.Get("Heat_SpacesInScopePrefix") + Spaces.Count;
                break;
            case AnalysisScopeKind.Level:
                ScopePreview = SelectedLevel == null ? Loc.Get("Heat_LevelNotSelected") : Loc.Get("Heat_SpacesOnLevelPrefix") + SelectedLevel.SpaceCount;
                break;
            default:
                ScopePreview = SelectedSpace == null ? Loc.Get("Heat_SpaceNotSelected") : Loc.Get("Common_SelectedPrefix") + SelectedSpace.Label;
                break;
        }
    }

    public void StartProgress(int total, string stage)
    {
        CancelRequested = false;
        ShowProgress = true;
        GlobalProgress = 0;
        GlobalText = Loc.Get("Common_ZeroOf") + total + " — " + stage;
        LocalProgress = 0;
        LocalText = "—";
        StatusNote = Loc.Get("Status_Calculating");
    }

    public void ReportProgress(int done, int total, string roomNumber, string roomName, int constructions, double avgMinutes, string stage)
    {
        GlobalProgress = total == 0 ? 0 : done * 100 / total;
        GlobalText = done + Loc.Get("Common_Of") + total + " — " + stage;
        LocalProgress = 100;
        LocalText = Loc.Get("Common_RoomNumPrefix") + roomNumber + " «" + roomName + Loc.Get("Heat_ConstructionsOpenParen") + constructions
                    + Loc.Get("Common_AvgSuffix") + avgMinutes.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) + Loc.Get("Unit_MinPerRoom");
    }

    public void StartExportProgress(int stages)
    {
        CancelRequested = false;
        ShowProgress = true;
        GlobalProgress = 0;
        _exportStagesDone = 0;
        GlobalText = Loc.Get("Common_ZeroOf") + stages + " — " + Loc.Get("Heat_ExportRunning");
        LocalProgress = 0;
        LocalText = "—";
        StatusNote = Loc.Get("Heat_ExportRunning");
    }

    public void ReportExportProgress(string stage)
    {
        var completed = Math.Min(7, ++_exportStagesDone);
        GlobalProgress = completed * 100 / 7;
        GlobalText = completed + Loc.Get("Common_Of") + "7 — " + stage;
        LocalProgress = GlobalProgress;
        LocalText = stage;
    }

    public void ApplyExportCompleted()
    {
        ShowProgress = false;
        StatusNote = Loc.Get("Heat_ExportFinished");
    }

    public void ApplyExportCancelled()
    {
        ShowProgress = false;
        StatusNote = Loc.Get("Heat_ExportCancelled");
    }

    public void MarkCurrentResultStale()
    {
        if (CurrentReport == null || CurrentReport.Status == HeatLossReportStatus.Stale)
            return;
        CurrentReport.Status = HeatLossReportStatus.Stale;
        CurrentReport.PreliminaryReason = Loc.Get("Heat_ResultInvalidated");
        OnPropertyChanged(nameof(ReportStatus));
        OnPropertyChanged(nameof(CanWrite));
        SummarySeverity = 1;
        StatusNote = Loc.Get("Heat_ResultInvalidated");
        Owner?.RefreshState();
    }

    public void InvalidateResults()
    {
        _snapshot = null;
        CurrentReport = null;
        Rows.Clear();
        ZoneRows.Clear();
        Problems.Clear();
        UnapprovedItems.Clear();
        OnPropertyChanged(nameof(ShowUnapproved));
        SummarySeverity = 1;
        SummaryText = Loc.Get("Heat_ResultInvalidated");
        Owner?.RefreshState();
    }

    public void ApplySnapshot(AnalysisSnapshot snapshot, HeatLossReportSnapshot report = null)
    {
        _snapshot = snapshot;
        CurrentReport = report;
        ZoneRows.Clear();
        foreach (var zone in report?.Zones ?? Enumerable.Empty<HeatLossZoneReport>())
            ZoneRows.Add(zone);
        Rows.Clear();
        var index = 1;
        foreach (var row in snapshot.Rows)
        {
            row.RowIndex = index++;
            Rows.Add(row);
        }

        RowsView.Refresh();

        LevelFilterOptions.Clear();
        foreach (var level in snapshot.Rows.Select(r => r.LevelName ?? "").Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(l => l, StringComparer.OrdinalIgnoreCase))
            LevelFilterOptions.Add(level);

        UnapprovedItems.Clear();
        foreach (var item in snapshot.UnapprovedTypes)
            UnapprovedItems.Add(item.Key + " (" + item.Value + Loc.Get("Heat_NotInAnalysisSuffix"));
        OnPropertyChanged(nameof(ShowUnapproved));

        Problems.Clear();
        foreach (var problem in snapshot.Problems)
            Problems.Add(new ProblemRow(problem));

        ShowProgress = false;
        SummarySeverity = snapshot.Summary.Severity;
        SummaryText = Loc.Get("Common_SpacesPrefix") + snapshot.Summary.SpacesDone + "/" + snapshot.Summary.SpacesTotal
                      + Loc.Get("Heat_ConstructionsCountSuffix") + snapshot.Summary.ConstructionsDone + Loc.Get("Heat_ProblemsSuffix") + snapshot.Summary.ProblemsCount;
        StatusNote = snapshot.Summary.Cancelled ? Loc.Get("Heat_CalcCancelled") : report != null && report.Status != HeatLossReportStatus.Verified ? Loc.Get("Heat_CalcPreliminary") : Loc.Get("Heat_CalcFinished");
        UpdateCounter();
        RefreshSummary();
        Owner?.MarkRecalculated();
    }

    public void ApplyBlocked(string reason)
    {
        ShowProgress = false;
        SummarySeverity = 2;
        SummaryText = Loc.Get("Heat_CalcBlocked");
        StatusNote = reason;
    }

    public void ApplyCancelled()
    {
        InvalidateResults();
        ShowProgress = false;
        SummarySeverity = 1;
        SummaryText = Loc.Get("Heat_CalcCancelled");
        StatusNote = Loc.Get("Heat_CalcCancelledPartial");
    }

    public void RefreshSummary()
    {
        ApplyFilter();
        if (_snapshot == null)
            return;

        var unresolved = Problems.Count(p => !p.Resolved);
        SummarySeverity = _snapshot.Summary.HasErrors ? 2 : CurrentReport != null && CurrentReport.Status != HeatLossReportStatus.Verified ? 1 : unresolved > 0 ? 1 : 0;
        var loadSuffix = CurrentReport?.Building.TotalDesignLoadW.HasValue == true
            ? Loc.Get("Heat_TotalLoadSuffix") + CurrentReport.Building.TotalDesignLoadW.Value.ToString("0.###", Loc.Culture) + Loc.Get("Unit_WattSpaced")
            : string.Empty;
        SummaryText = Loc.Get("Common_SpacesPrefix") + _snapshot.Summary.SpacesDone + "/" + _snapshot.Summary.SpacesTotal
                      + Loc.Get("Heat_ConstructionsCountSuffix") + _snapshot.Summary.ConstructionsDone + Loc.Get("Heat_ProblemsSuffix") + unresolved + loadSuffix;
    }

    public void SetJournalNote(string note)
    {
        JournalNote = note;
    }

    private void ApplyFilter()
    {
        if (RowsView == null)
            return;
        RowsView.Refresh();
        UpdateCounter();
    }

    private bool FilterRow(object item)
    {
        if (!(item is ConstructionRow row))
            return false;

        return Matches(row.LevelName, FilterLevel)
            && Matches(row.RoomNumber, FilterRoom)
            && Matches(row.RoomName, FilterName)
            && Matches(row.TypeCode, FilterType)
            && Matches(row.Orientation?.ToRussian() ?? "", FilterRumb)
            && Matches(row.Count, FilterCount)
            && Matches(row.A, FilterA)
            && Matches(row.B, FilterB)
            && Matches(row.F, FilterF);
    }

    private static bool Matches(string value, string filter)
    {
        return string.IsNullOrWhiteSpace(filter)
               || (value ?? "").IndexOf(filter.Trim(), StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static bool Matches(double value, string filter)
    {
        return string.IsNullOrWhiteSpace(filter)
               || value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture).IndexOf(filter.Trim(), StringComparison.OrdinalIgnoreCase) >= 0
               || value.ToString("0.###", Loc.Culture).IndexOf(filter.Trim(), StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static bool Matches(int value, string filter)
    {
        return string.IsNullOrWhiteSpace(filter) || value.ToString().IndexOf(filter.Trim(), StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private void UpdateCounter()
    {
        var visible = 0;
        foreach (var _ in RowsView)
            visible++;
        RowsCounter = Loc.Get("Common_RowsPrefix") + visible + Loc.Get("Common_Of") + Rows.Count;
    }
}
