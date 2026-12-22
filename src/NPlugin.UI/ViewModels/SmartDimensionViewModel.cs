using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using Microsoft.Win32;
using NPlugin.Core;
using NPlugin.Core.Documentation;
using NPlugin.UI.Infrastructure;
using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.UI.ViewModels;

public sealed class DimensionSourceRow
{
    public long Id { get; set; }
    public string Name { get; set; }
    public bool Selected { get; set; }
    public DimensionSourceKind Kind { get; set; }
    public int Priority { get; set; }
}

public sealed class SmartDimensionViewModel : ViewModelBase
{
    private SmartDimensionSettings _settings = SmartDimensionSettings.CreateDefault();
    public SmartDimensionSettings Settings { get => _settings; private set { if (SetProperty(ref _settings, value)) { OnPropertyChanged(nameof(MepRules)); OnPropertyChanged(nameof(EquipmentRules)); } } }
    public IEnumerable<DimensionCategoryRule> MepRules => Settings.Categories.Where(rule => rule.Category <= DimensionTargetKind.Conduit || rule.Category == DimensionTargetKind.Fitting);
    public IEnumerable<DimensionCategoryRule> EquipmentRules => Settings.Categories.Where(rule => rule.Category == DimensionTargetKind.Equipment || rule.Category == DimensionTargetKind.Terminal || rule.Category == DimensionTargetKind.Accessory);
    public ObservableCollection<DimensionSourceRow> Sources { get; } = new ObservableCollection<DimensionSourceRow>();
    public ObservableCollection<TagViewRow> Views { get; } = new ObservableCollection<TagViewRow>();
    public ObservableCollection<LocalizedChoice<string>> DimensionTypes { get; } = new ObservableCollection<LocalizedChoice<string>> { new LocalizedChoice<string>(string.Empty, Loc.Get("Dimension_DefaultType")) };
    public ObservableCollection<string> Results { get; } = new ObservableCollection<string>();
    private DimensionCategoryRule _selectedRule;
    public DimensionCategoryRule SelectedRule { get => _selectedRule; set { if (SetProperty(ref _selectedRule, value)) OnPropertyChanged(nameof(HasSelectedRule)); } }
    public bool HasSelectedRule => SelectedRule != null;
    public List<LocalizedChoice<DimensionRunMode>> RunModes { get; } = Localized<DimensionRunMode>("DimensionMode_");
    public List<LocalizedChoice<DimensionAnchor>> Anchors { get; } = Localized<DimensionAnchor>("DimensionAnchor_");
    public List<LocalizedChoice<DimensionSupport>> Supports { get; } = Localized<DimensionSupport>("DimensionSupport_");
    public List<LocalizedChoice<WallAnchor>> WallAnchors { get; } = Localized<WallAnchor>("DimensionWall_");
    public List<LocalizedChoice<DimensionSourceKind>> SourceKinds { get; } = Localized<DimensionSourceKind>("DimensionSource_");
    private static List<LocalizedChoice<T>> Localized<T>(string prefix) where T : struct => Enum.GetValues(typeof(T)).Cast<T>().Select(value => new LocalizedChoice<T>(value, Loc.Get(prefix + value))).ToList();

    private bool _activeView = true;
    public bool ActiveView { get => _activeView; set => SetProperty(ref _activeView, value); }
    private bool _busy;
    public bool Busy { get => _busy; set => SetProperty(ref _busy, value); }
    private int _progressMaximum = 1;
    public int ProgressMaximum { get => _progressMaximum; set => SetProperty(ref _progressMaximum, Math.Max(1, value)); }
    private string _progressSummary = string.Empty;
    public string ProgressSummary { get => _progressSummary; set => SetProperty(ref _progressSummary, value); }
    private int _progressCurrent;
    public int ProgressCurrent { get => _progressCurrent; set => SetProperty(ref _progressCurrent, value); }
    private string _status;
    public string Status { get => _status; set => SetProperty(ref _status, value); }
    public bool CancelRequested { get; private set; }
    public event Action LoadRequested;
    public event Action<bool> RunRequested;
    public event Action<long> NavigateRequested;
    private string _selectedResult;
    public string SelectedResult { get => _selectedResult; set => SetProperty(ref _selectedResult, value); }
    private int _activeTab;
    public int ActiveTab { get => _activeTab; set => SetProperty(ref _activeTab, value); }
    public RelayCommand NavigateCommand { get; }
    public RelayCommand LoadCommand { get; }
    public RelayCommand AnalyzeCommand { get; }
    public RelayCommand CreateCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand SavePresetCommand { get; }
    public RelayCommand LoadPresetCommand { get; }
    public RelayCommand ExportReportCommand { get; }
    public RelayCommand SelectAllViewsCommand { get; }
    public RelayCommand SelectNoViewsCommand { get; }

    public SmartDimensionViewModel()
    {
        SelectedRule = MepRules.FirstOrDefault();
        LoadCommand = new RelayCommand(_ => LoadRequested?.Invoke(), _ => !Busy);
        AnalyzeCommand = new RelayCommand(_ => Start(true), _ => !Busy);
        CreateCommand = new RelayCommand(_ => Start(false), _ => !Busy);
        CancelCommand = new RelayCommand(_ => CancelRequested = true, _ => Busy);
        SavePresetCommand = new RelayCommand(_ => Save(), _ => !Busy);
        LoadPresetCommand = new RelayCommand(_ => Load(), _ => !Busy);
        NavigateCommand = new RelayCommand(_ => { if (TryResultId(out var id)) NavigateRequested?.Invoke(id); }, parameter => !Busy && TryResultId(out _));
        ExportReportCommand = new RelayCommand(_ => Export(), _ => !Busy && Results.Count > 0);
        SelectAllViewsCommand = new RelayCommand(_ => { foreach (var row in Views) row.IsSelected = true; }, _ => !Busy);
        SelectNoViewsCommand = new RelayCommand(_ => { foreach (var row in Views) row.IsSelected = false; }, _ => !Busy);
    }

    private bool TryResultId(out long id)
    {
        id = 0;
        if (string.IsNullOrWhiteSpace(SelectedResult)) return false;
        var colon = SelectedResult.IndexOf(':');
        return colon > 0 && long.TryParse(SelectedResult.Substring(0, colon).Trim(), out id) && id > 0;
    }
    private void Start(bool analysis)
    {
        try { Settings.Validate(); }
        catch (Exception ex) { Status = ex.Message; return; }
        CancelRequested = false;
        Busy = true;
        Results.Clear();
        ProgressCurrent = 0;
        ProgressMaximum = 1;
        ProgressSummary = string.Empty;
        RunRequested?.Invoke(analysis);
    }

    private void Save()
    {
        var dialog = new SaveFileDialog { Filter = "JSON (*.json)|*.json", AddExtension = true, DefaultExt = ".json" };
        if (dialog.ShowDialog() != true) return;
        try { Settings.Validate(); File.WriteAllText(dialog.FileName, Json.Serialize(Settings)); }
        catch (Exception ex) { Status = ex.Message; }
    }

    private void Load()
    {
        var dialog = new OpenFileDialog { Filter = "JSON (*.json)|*.json" };
        if (dialog.ShowDialog() != true) return;
        try { var settings = Json.Deserialize<SmartDimensionSettings>(File.ReadAllText(dialog.FileName)); settings.Validate(); Settings = settings; }
        catch (Exception ex) { Status = ex.Message; }
    }

    private void Export()
    {
        var dialog = new SaveFileDialog { Filter = "Text (*.txt)|*.txt", AddExtension = true, DefaultExt = ".txt" };
        if (dialog.ShowDialog() != true) return;
        try { File.WriteAllLines(dialog.FileName, Results); }
        catch (Exception ex) { Status = ex.Message; }
    }

    public void RequestLoad() => LoadRequested?.Invoke();
}
