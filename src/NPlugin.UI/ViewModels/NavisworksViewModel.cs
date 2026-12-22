using System;
using System.Collections.ObjectModel;
using NPlugin.UI.Infrastructure;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.UI.ViewModels;

public class ViewItem
{
    public long Id { get; set; }
    public string Name { get; set; }
    public bool? HideAnnotations { get; set; }
    public bool? HideImports { get; set; }
    public bool? HideLinks { get; set; }
    public bool? FineDetail { get; set; }
    public override string ToString() => Name;
}

public class NavisworksSettings
{
    public long SourceViewId { get; set; }
    public string NewName { get; set; }
    public bool HideAnnotations { get; set; }
    public bool HideImports { get; set; }
    public bool HideLinks { get; set; } = true;
    public bool UpdateExisting { get; set; } = true;
    public bool AttachTemplate { get; set; }
    public bool FineDetail { get; set; }
    public bool ExportNwc { get; set; }
    public string NwcFolder { get; set; }
}

public class NavisworksViewModel : ViewModelBase
{
    public ObservableCollection<ViewItem> Views { get; } = new ObservableCollection<ViewItem>();

    private ViewItem _selectedView;
    public ViewItem SelectedView
    {
        get => _selectedView;
        set
        {
            if (!SetProperty(ref _selectedView, value) || value == null) return;
            if (value.HideAnnotations.HasValue) HideAnnotations = value.HideAnnotations.Value;
            if (value.HideImports.HasValue) HideImports = value.HideImports.Value;
            if (value.HideLinks.HasValue) HideLinks = value.HideLinks.Value;
            if (value.FineDetail.HasValue) FineDetail = value.FineDetail.Value;
        }
    }

    private string _newName = "Navisworks";
    public string NewName
    {
        get => _newName;
        set => SetProperty(ref _newName, value);
    }

    private bool _updateExisting = true;
    public bool UpdateExisting { get => _updateExisting; set => SetProperty(ref _updateExisting, value); }
    private bool _attachTemplate;
    public bool AttachTemplate { get => _attachTemplate; set => SetProperty(ref _attachTemplate, value); }
    private bool _hideLinks = true;
    public bool HideLinks { get => _hideLinks; set => SetProperty(ref _hideLinks, value); }
    private bool _hideAnnotations = true;
    public bool HideAnnotations
    {
        get => _hideAnnotations;
        set => SetProperty(ref _hideAnnotations, value);
    }

    private bool _hideImports = true;
    public bool HideImports
    {
        get => _hideImports;
        set => SetProperty(ref _hideImports, value);
    }

    private bool _fineDetail = true;
    public bool FineDetail
    {
        get => _fineDetail;
        set => SetProperty(ref _fineDetail, value);
    }

    private bool _exportNwc;
    public bool ExportNwc
    {
        get => _exportNwc;
        set => SetProperty(ref _exportNwc, value);
    }

    private string _nwcFolder;
    public string NwcFolder
    {
        get => _nwcFolder;
        set => SetProperty(ref _nwcFolder, value);
    }

    private string _status = Loc.Get("Systems3d_RefreshHint");
    public string Status
    {
        get => _status;
        set => SetProperty(ref _status, value);
    }

    private bool _busy;
    public bool Busy
    {
        get => _busy;
        set => SetProperty(ref _busy, value);
    }

    public event Action ManageTemplatesRequested;
    public event Action RefreshRequested;
    public event Action<NavisworksSettings> CreateRequested;
    public event Action<NavisworksSettings> SaveTemplateRequested;

    public RelayCommand ManageTemplatesCommand { get; }
    public RelayCommand RefreshCommand { get; }
    public RelayCommand CreateCommand { get; }
    public RelayCommand SaveTemplateCommand { get; }

    public NavisworksViewModel()
    {
        ManageTemplatesCommand = new RelayCommand(_ => ManageTemplatesRequested?.Invoke(), _ => !Busy && SelectedView != null);
        RefreshCommand = new RelayCommand(_ => RefreshRequested?.Invoke(), _ => !Busy);
        SaveTemplateCommand = new RelayCommand(_ => SaveTemplateRequested?.Invoke(CaptureSettings()), _ => !Busy && SelectedView != null);
        CreateCommand = new RelayCommand(_ => CreateRequested?.Invoke(CaptureSettings()),
            _ => !Busy && SelectedView != null && !string.IsNullOrWhiteSpace(NewName)
                      && (!ExportNwc || !string.IsNullOrWhiteSpace(NwcFolder)));
    }

    public NavisworksSettings CaptureSettings()
    {
        return new NavisworksSettings
        {
            SourceViewId = SelectedView.Id,
            NewName = (NewName ?? "").Trim(),
            HideAnnotations = HideAnnotations,
            HideImports = HideImports,
            HideLinks = HideLinks,
            UpdateExisting = UpdateExisting,
            AttachTemplate = AttachTemplate,
            FineDetail = FineDetail,
            ExportNwc = ExportNwc,
            NwcFolder = NwcFolder
        };
    }

    public void SetViews(System.Collections.Generic.IEnumerable<ViewItem> views, long defaultId = 0)
    {
        var previous = SelectedView?.Id ?? defaultId;
        Views.Clear();
        foreach (var view in views)
            Views.Add(view);
        SelectedView = System.Linq.Enumerable.FirstOrDefault(Views, view => view.Id == previous)
            ?? System.Linq.Enumerable.FirstOrDefault(Views, view => view.Id == defaultId)
            ?? System.Linq.Enumerable.FirstOrDefault(Views);
        Status = Loc.Format("Navis_ViewsCountHint", Views.Count);
    }
}
