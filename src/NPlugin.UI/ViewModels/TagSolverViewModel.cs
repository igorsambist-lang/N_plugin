using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.IO;
using System.ComponentModel;
using System.Windows.Data;
using Microsoft.Win32;
using NPlugin.UI.Infrastructure;
using NPlugin.Core;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.UI.ViewModels;

/// <summary>Тип марки (id семейства + имя).</summary>
public class TagTypeItem
{
    public long Id { get; set; }
    public string Name { get; set; }

    public string FamilyName { get; set; }
    public string DisplayName => string.IsNullOrWhiteSpace(FamilyName) ? Name : FamilyName + " — " + Name;
    public override string ToString() => DisplayName;
}

/// <summary>Группа элементов в дереве маркировки.</summary>
public class TagCategoryRow : ViewModelBase
{
    public string Key { get; set; }
    public string Name { get; set; }
    public int Count { get; set; }
    public bool IsPipeOptions { get; set; }

    public ObservableCollection<TagCategoryRow> Children { get; } = new ObservableCollection<TagCategoryRow>();
    public ObservableCollection<TagTypeItem> TagTypes { get; } = new ObservableCollection<TagTypeItem>();

    private bool _isSelected = true;
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
                foreach (var child in Children)
                    child.IsSelected = value;
        }
    }

    private TagTypeItem _selectedTagType;
    public TagTypeItem SelectedTagType
    {
        get => _selectedTagType;
        set => SetProperty(ref _selectedTagType, value);
    }

    public bool HasChildren => Children.Count > 0;
}

/// <summary>Вид в списке выбора для маркировки.</summary>
public class TagViewRow : ViewModelBase
{
    public long Id { get; set; }
    public string Name { get; set; }
    public string Details { get; set; }

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

/// <summary>Снимок состояния строки для сохранения между запусками.</summary>
public class TagRowState
{
    public string Key { get; set; }
    public bool IsSelected { get; set; }
    public long TagTypeId { get; set; }
    public string TagTypeName { get; set; }
    public string TagFamilyName { get; set; }
}

public class TagSolverSettings
{
    public TagLayoutMode LayoutMode { get; set; }
    public PlanTaggingMode PlanMode { get; set; }
    public bool AllowCrowded { get; set; }
    public bool AutoSelectValidTagType { get; set; } = true;
    public List<TagRowState> Rows { get; set; } = new List<TagRowState>();
    public bool CreateTags { get; set; } = true;
    public bool AllowDuplicateTags { get; set; }
    public bool SolveCollisions { get; set; } = true;
    public bool TagVerticalPipes { get; set; }
    public bool PipeIsSegment { get; set; }
    public string MinPipeLengthMm { get; set; } = "1000";
    public bool PlaceElevationMarks { get; set; }
    public bool ElevationOnEquipment { get; set; } = true;
    public bool ElevationOnTerminals { get; set; } = true;
    public bool ElevationOnDucts { get; set; } = true;
    public bool ElevationOnPipes { get; set; } = true;
    public long ElevationMarkTypeId { get; set; }
}

public class TagSolverViewModel : ViewModelBase
{
    public List<LocalizedChoice<TagLayoutMode>> LayoutModes { get; } = new List<LocalizedChoice<TagLayoutMode>>
    {
        new LocalizedChoice<TagLayoutMode>(TagLayoutMode.Automatic, Loc.Get("TagLayout_Automatic")),
        new LocalizedChoice<TagLayoutMode>(TagLayoutMode.Detailed, Loc.Get("TagLayout_Detailed")),
        new LocalizedChoice<TagLayoutMode>(TagLayoutMode.Zoned, Loc.Get("TagLayout_Zoned"))
    };
    private TagLayoutMode _layoutMode;
    public TagLayoutMode LayoutMode { get => _layoutMode; set => SetProperty(ref _layoutMode, value); }
    private static TagSolverSettings _lastSettings = new TagSolverSettings();
    private static TagSolverSettings _lastPlanSettings = new TagSolverSettings();
    public bool PlanOnly { get; }
    public bool CancellationRequested { get; private set; }
    public List<LocalizedChoice<PlanTaggingMode>> PlanModes { get; } = new List<LocalizedChoice<PlanTaggingMode>>
    {
        new LocalizedChoice<PlanTaggingMode>(PlanTaggingMode.AddMissing, Loc.Get("PlanTag_AddMissing")),
        new LocalizedChoice<PlanTaggingMode>(PlanTaggingMode.SkipTaggedViews, Loc.Get("PlanTag_SkipViews")),
        new LocalizedChoice<PlanTaggingMode>(PlanTaggingMode.UpdateOwned, Loc.Get("PlanTag_Update")),
        new LocalizedChoice<PlanTaggingMode>(PlanTaggingMode.RecreateOwned, Loc.Get("PlanTag_Recreate")),
        new LocalizedChoice<PlanTaggingMode>(PlanTaggingMode.Analyze, Loc.Get("PlanTag_Analyze"))
    };
    private PlanTaggingMode _planMode;
    public PlanTaggingMode PlanMode { get => _planMode; set => SetProperty(ref _planMode, value); }
    private bool _allowCrowded;
    public bool AllowCrowded { get => _allowCrowded; set => SetProperty(ref _allowCrowded, value); }
    private bool _autoSelectValidTagType = true;
    public bool AutoSelectValidTagType { get => _autoSelectValidTagType; set => SetProperty(ref _autoSelectValidTagType, value); }
    public ICollectionView FilteredViews { get; }
    private string _viewSearch = string.Empty;
    public string ViewSearch { get => _viewSearch; set { if (SetProperty(ref _viewSearch, value)) FilteredViews.Refresh(); } }
    public RelayCommand SelectVisibleViewsCommand { get; }
    public RelayCommand ClearViewsCommand { get; }
    public RelayCommand SavePresetCommand { get; }
    public RelayCommand LoadPresetCommand { get; }

    private bool MatchesView(object item)
    {
        if (!(item is TagViewRow row)) return false;
        var tokens = (ViewSearch ?? string.Empty).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        return tokens.All(token => (row.Name + " " + row.Details).IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0);
    }

    private void SavePreset()
    {
        var dialog = new SaveFileDialog { Filter = "JSON (*.json)|*.json", DefaultExt = ".json", AddExtension = true };
        if (dialog.ShowDialog() != true) return;
        try { File.WriteAllText(dialog.FileName, Json.Serialize(CaptureSettings())); }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    private void LoadPreset()
    {
        var dialog = new OpenFileDialog { Filter = "JSON (*.json)|*.json" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var settings = Json.Deserialize<TagSolverSettings>(File.ReadAllText(dialog.FileName));
            if (settings == null || settings.Rows == null || !Enum.IsDefined(typeof(PlanTaggingMode), settings.PlanMode))
                throw new InvalidDataException(Loc.Get("PlanTag_InvalidPreset"));
            ApplySettings(settings);
            if (PlanOnly) { AllowDuplicateTags = false; PlaceElevationMarks = false; _lastPlanSettings = CaptureSettings(); }
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }
    public bool ShowElevationOptions => !PlanOnly;
    public string WindowTitle => Loc.Get(PlanOnly ? "Ribbon_PlanTagging" : "Ribbon_TagOnView");

    public ObservableCollection<TagCategoryRow> Categories { get; } = new ObservableCollection<TagCategoryRow>();
    public ObservableCollection<TagTypeItem> ElevationMarkTypes { get; } = new ObservableCollection<TagTypeItem>();
    public ObservableCollection<TagViewRow> AvailableViews { get; } = new ObservableCollection<TagViewRow>();

    private string _status = Loc.Get("Tag_LoadingCategories");
    public string Status
    {
        get => _status;
        set => SetProperty(ref _status, value);
    }

    private bool _busy = true;
    public bool Busy
    {
        get => _busy;
        set => SetProperty(ref _busy, value);
    }

    private bool _useActiveView = true;
    public bool UseActiveView
    {
        get => _useActiveView;
        set
        {
            if (SetProperty(ref _useActiveView, value))
                OnPropertyChanged(nameof(IsViewsSelectionVisible));
        }
    }

    public bool IsViewsSelectionVisible => !UseActiveView;

    // прогресс: виды и марки на текущем виде
    private int _viewsTotal;
    public int ViewsTotal
    {
        get => _viewsTotal;
        set => SetProperty(ref _viewsTotal, value);
    }

    private int _viewsDone;
    public int ViewsDone
    {
        get => _viewsDone;
        set => SetProperty(ref _viewsDone, value);
    }

    private int _tagsTotal = 1;
    public int TagsTotal
    {
        get => _tagsTotal;
        set => SetProperty(ref _tagsTotal, Math.Max(1, value));
    }

    private int _tagsDone;
    public int TagsDone
    {
        get => _tagsDone;
        set => SetProperty(ref _tagsDone, value);
    }

    public double ViewsPercent => ViewsTotal > 0 ? (double)ViewsDone / ViewsTotal : 0;
    public double TagsPercent => TagsTotal > 0 ? (double)TagsDone / TagsTotal : 0;

    public void ResetProgress(int viewsTotal)
    {
        ViewsTotal = Math.Max(1, viewsTotal);
        ViewsDone = 0;
        TagsTotal = 1;
        TagsDone = 0;
    }

    public void ViewStep()
    {
        ViewsDone++;
        OnPropertyChanged(nameof(ViewsPercent));
        PumpDispatcher();
    }

    public void BeginView(int tagsTotal)
    {
        TagsTotal = Math.Max(1, tagsTotal);
        TagsDone = 0;
        OnPropertyChanged(nameof(TagsPercent));
        PumpDispatcher();
    }

    public void TagStep(string text)
    {
        TagsDone = Math.Min(TagsDone + 1, TagsTotal);
        Status = text;
        OnPropertyChanged(nameof(TagsPercent));
        PumpDispatcher();
    }

    /// <summary>
    /// Прокачка очереди диспетчера: расчёт выполняется на потоке UI,
    /// без этого обновления прогресса отрисовались бы только в конце.
    /// </summary>
    private static void PumpDispatcher()
    {
        try
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher == null)
                return;
            var frame = new System.Windows.Threading.DispatcherFrame();
            dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
                new Action(() => frame.Continue = false));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }
        catch
        {
            // прогресс — не критично
        }
    }

    private bool _isPipesAvailable;
    public bool IsPipesAvailable
    {
        get => _isPipesAvailable;
        set => SetProperty(ref _isPipesAvailable, value);
    }

    private bool _createTags = true;
    public bool CreateTags
    {
        get => _createTags;
        set => SetProperty(ref _createTags, value);
    }

    private bool _allowDuplicateTags;
    public bool AllowDuplicateTags
    {
        get => _allowDuplicateTags;
        set => SetProperty(ref _allowDuplicateTags, value);
    }

    private bool _solveCollisions = true;
    public bool SolveCollisions
    {
        get => _solveCollisions;
        set => SetProperty(ref _solveCollisions, value);
    }

    private bool _tagVerticalPipes;
    public bool TagVerticalPipes
    {
        get => _tagVerticalPipes;
        set => SetProperty(ref _tagVerticalPipes, value);
    }

    private bool _pipeIsSegment;
    public bool PipeIsSegment
    {
        get => _pipeIsSegment;
        set => SetProperty(ref _pipeIsSegment, value);
    }

    private string _minPipeLengthMm = "1000";
    public string MinPipeLengthMm
    {
        get => _minPipeLengthMm;
        set
        {
            if (SetProperty(ref _minPipeLengthMm, value))
                OnPropertyChanged(nameof(MinPipeLengthMmValue));
        }
    }

    public double MinPipeLengthMmValue
    {
        get => double.TryParse(MinPipeLengthMm, NumberStyles.Any, Loc.Culture, out var v) ? Math.Max(0, v) : 0;
        set => MinPipeLengthMm = Math.Max(0, value).ToString("0.##", Loc.Culture);
    }

    private bool _placeElevationMarks;
    public bool PlaceElevationMarks
    {
        get => _placeElevationMarks;
        set => SetProperty(ref _placeElevationMarks, value);
    }

    private bool _elevationOnEquipment = true;
    public bool ElevationOnEquipment
    {
        get => _elevationOnEquipment;
        set => SetProperty(ref _elevationOnEquipment, value);
    }

    private bool _elevationOnTerminals = true;
    public bool ElevationOnTerminals
    {
        get => _elevationOnTerminals;
        set => SetProperty(ref _elevationOnTerminals, value);
    }

    private bool _elevationOnDucts = true;
    public bool ElevationOnDucts
    {
        get => _elevationOnDucts;
        set => SetProperty(ref _elevationOnDucts, value);
    }

    private bool _elevationOnPipes = true;
    public bool ElevationOnPipes
    {
        get => _elevationOnPipes;
        set => SetProperty(ref _elevationOnPipes, value);
    }

    private TagTypeItem _selectedElevationMarkType;
    public TagTypeItem SelectedElevationMarkType
    {
        get => _selectedElevationMarkType;
        set => SetProperty(ref _selectedElevationMarkType, value);
    }

    /// <summary>Выбирает тип отметки по умолчанию: предпочитает высотные отметки по имени.</summary>
    public void SelectDefaultElevationType(bool prefer3D = false)
    {
        var current = SelectedElevationMarkType;
        var explicitType = current == null ? null : ElevationMarkTypes.FirstOrDefault(t => t.Id == current.Id);
        var threeDimensionalType = prefer3D ? ElevationMarkTypes.FirstOrDefault(t =>
            new[] { "3D", "3Д", "изометр", "схем", "isometric" }.Any(hint => t.Name.IndexOf(hint, StringComparison.OrdinalIgnoreCase) >= 0)) : null;
        SelectedElevationMarkType = explicitType ?? threeDimensionalType ?? ElevationMarkTypes.FirstOrDefault(t =>
            t.Name.IndexOf(Loc.Get("Common_FloorsGen"), StringComparison.OrdinalIgnoreCase) >= 0)
            ?? ElevationMarkTypes.FirstOrDefault();
    }

    public event Action LoadRequested;
    public event Action<TagSolverSettings> SolveRequested;
    public event Action CloseRequested;

    public RelayCommand LoadCommand { get; }
    public RelayCommand SelectAllCommand { get; }
    public RelayCommand SelectNoneCommand { get; }
    public RelayCommand OkCommand { get; }
    public RelayCommand CancelCommand { get; }

    public TagSolverViewModel(bool planOnly = false)
    {
        PlanOnly = planOnly;
        FilteredViews = CollectionViewSource.GetDefaultView(AvailableViews);
        FilteredViews.Filter = MatchesView;
        SelectVisibleViewsCommand = new RelayCommand(_ => { foreach (TagViewRow row in FilteredViews) row.IsSelected = true; });
        ClearViewsCommand = new RelayCommand(_ => { foreach (var row in AvailableViews) row.IsSelected = false; });
        SavePresetCommand = new RelayCommand(_ => SavePreset(), _ => !Busy);
        LoadPresetCommand = new RelayCommand(_ => LoadPreset(), _ => !Busy);
        LoadCommand = new RelayCommand(_ => LoadRequested?.Invoke(), _ => !Busy);
        SelectAllCommand = new RelayCommand(_ => SetAll(true));
        SelectNoneCommand = new RelayCommand(_ => SetAll(false));
        OkCommand = new RelayCommand(_ => { CancellationRequested = false; SolveRequested?.Invoke(CaptureSettings()); },
            _ => !Busy && Categories.Any());
        CancelCommand = new RelayCommand(_ => { if (PlanOnly && Busy) { CancellationRequested = true; Status = Loc.Get("PlanTag_Stopping"); } else CloseRequested?.Invoke(); });
    }

    public void RequestLoad() => LoadRequested?.Invoke();

    /// <summary>Заполняет дерево категорий; применяет настройки прошлого запуска.</summary>
    public void SetCategories(IEnumerable<TagCategoryRow> rows)
    {
        Categories.Clear();
        foreach (var row in rows)
            Categories.Add(row);

        IsPipesAvailable = Categories.Any(r => r.IsPipeOptions);
        ApplySettings(PlanOnly ? _lastPlanSettings : _lastSettings);
        Busy = false;

        var total = Categories.Sum(r => r.IsSelected ? r.Count : 0);
        Status = Categories.Count == 0
            ? Loc.Get("Tag_NoElementsOnView")
            : Loc.Format("Tag_GroupsSummary", Categories.Count, total);
    }

    public void ShowError(string message)
    {
        Busy = false;
        Status = message;
    }

    public void ShowProgress(string message)
    {
        Status = message;
    }

    public void ShowResult(int created, int moved, int elevationCreated, int alreadyTagged, int failedMarks, int failedViews)
    {
        Busy = false;
        if (PlanOnly) _lastPlanSettings = CaptureSettings(); else _lastSettings = CaptureSettings();
        Status = Loc.Format("Tag_CompletedSummary", created, alreadyTagged) +
                 Loc.Format("Tag_FailedMarksSuffix", failedMarks, elevationCreated) +
                 Loc.Format("Tag_MovedRolledBackSuffix", moved, failedViews);
        CloseRequested?.Invoke();
    }

    private TagSolverSettings CaptureSettings()
    {
        var settings = new TagSolverSettings
        {
            LayoutMode = LayoutMode,
            PlanMode = PlanMode,
            AllowCrowded = AllowCrowded,
            AutoSelectValidTagType = AutoSelectValidTagType,
            CreateTags = CreateTags,
            AllowDuplicateTags = !PlanOnly && AllowDuplicateTags,
            SolveCollisions = SolveCollisions,
            TagVerticalPipes = TagVerticalPipes,
            PipeIsSegment = PipeIsSegment,
            MinPipeLengthMm = MinPipeLengthMm,
            PlaceElevationMarks = !PlanOnly && PlaceElevationMarks,
            ElevationOnEquipment = ElevationOnEquipment,
            ElevationOnTerminals = ElevationOnTerminals,
            ElevationOnDucts = ElevationOnDucts,
            ElevationOnPipes = ElevationOnPipes,
            ElevationMarkTypeId = SelectedElevationMarkType?.Id ?? 0,
        };
        foreach (var row in Flatten(Categories))
        {
            settings.Rows.Add(new TagRowState
            {
                Key = row.Key,
                IsSelected = row.IsSelected,
                TagTypeId = row.SelectedTagType?.Id ?? 0,
                TagTypeName = row.SelectedTagType?.Name,
                TagFamilyName = row.SelectedTagType?.FamilyName,
            });
        }
        return settings;
    }

    private void ApplySettings(TagSolverSettings settings)
    {
        if (settings == null)
            return;
        LayoutMode = settings.LayoutMode;
        PlanMode = settings.PlanMode;
        AllowCrowded = settings.AllowCrowded;
        AutoSelectValidTagType = settings.AutoSelectValidTagType;
        CreateTags = settings.CreateTags;
        AllowDuplicateTags = settings.AllowDuplicateTags;
        SolveCollisions = settings.SolveCollisions;
        TagVerticalPipes = settings.TagVerticalPipes;
        PipeIsSegment = settings.PipeIsSegment;
        MinPipeLengthMm = settings.MinPipeLengthMm;
        PlaceElevationMarks = settings.PlaceElevationMarks;
        ElevationOnEquipment = settings.ElevationOnEquipment;
        ElevationOnTerminals = settings.ElevationOnTerminals;
        ElevationOnDucts = settings.ElevationOnDucts;
        ElevationOnPipes = settings.ElevationOnPipes;
        if (settings.ElevationMarkTypeId != 0)
            SelectedElevationMarkType = ElevationMarkTypes.FirstOrDefault(t => t.Id == settings.ElevationMarkTypeId)
                ?? SelectedElevationMarkType;

        var byKey = settings.Rows.ToDictionary(r => r.Key, r => r);
        foreach (var row in Flatten(Categories))
        {
            if (!byKey.TryGetValue(row.Key, out var state))
                continue;
            row.IsSelected = state.IsSelected;
            if (!string.IsNullOrWhiteSpace(state.TagTypeName))
                row.SelectedTagType = row.TagTypes.FirstOrDefault(t => t.Name == state.TagTypeName && (string.IsNullOrWhiteSpace(state.TagFamilyName) || t.FamilyName == state.TagFamilyName)) ?? row.SelectedTagType;
            else if (state.TagTypeId != 0)
                row.SelectedTagType = row.TagTypes.FirstOrDefault(t => t.Id == state.TagTypeId) ?? row.SelectedTagType;
        }
    }

    private static IEnumerable<TagCategoryRow> Flatten(IEnumerable<TagCategoryRow> rows)
    {
        foreach (var row in rows)
        {
            yield return row;
            foreach (var child in Flatten(row.Children))
                yield return child;
        }
    }

    private void SetAll(bool value)
    {
        foreach (var row in Categories)
            row.IsSelected = value;
    }
}
