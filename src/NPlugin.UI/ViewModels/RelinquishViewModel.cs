using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using NPlugin.Core.Localization;
using NPlugin.Core.Worksharing;
using NPlugin.UI.Infrastructure;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.UI.ViewModels;

public enum ReleaseScopeMode
{
    CurrentUserAll,
    SelectedOwner
}

public sealed class WorksharingCategoryOption
{
    public WorksharingItemKind? Kind { get; }
    public string Title { get; }

    public WorksharingCategoryOption(WorksharingItemKind? kind, string title)
    {
        Kind = kind;
        Title = title;
    }

    public override string ToString() => Title;
}

public class RelinquishViewModel : ViewModelBase
{
    private readonly List<WorksharingItemInfo> _allItems = new List<WorksharingItemInfo>();
    private string _modelPathText = "";
    private string _currentUser = "";
    private WorksharingOwnerSummary _selectedOwner;
    private ReleaseScopeMode _scopeMode = ReleaseScopeMode.CurrentUserAll;
    private WorksharingCategoryOption _selectedCategory;
    private string _status = Loc.Get("Relinquish_EmptyHint");
    private string _releaseHint = "";
    private string _selectionSummary = "";
    private bool _busy;
    private bool _isProgressVisible;
    private bool _isIndeterminate;
    private double _progress;
    private string _progressText = "";

    public ObservableCollection<WorksharingOwnerSummary> Owners { get; } = new ObservableCollection<WorksharingOwnerSummary>();
    public ObservableCollection<WorksharingItemInfo> FilteredItems { get; } = new ObservableCollection<WorksharingItemInfo>();
    public ObservableCollection<WorksharingCategoryOption> CategoryOptions { get; } = new ObservableCollection<WorksharingCategoryOption>();

    public string ModelPathText
    {
        get => _modelPathText;
        set
        {
            if (SetProperty(ref _modelPathText, value))
                AnalyzeCommand.RaiseCanExecuteChanged();
        }
    }

    public string CurrentUser
    {
        get => _currentUser;
        private set
        {
            if (SetProperty(ref _currentUser, value))
            {
                OnPropertyChanged(nameof(CurrentUserAllTitle));
                UpdateSelection();
            }
        }
    }

    public string CurrentUserAllTitle => Loc.Format("Relinquish_ScopeCurrent", CurrentUser);
    public string SelectedOwnerTitle => Loc.Get("Relinquish_ScopeSelected");

    public WorksharingOwnerSummary SelectedOwner
    {
        get => _selectedOwner;
        set
        {
            if (SetProperty(ref _selectedOwner, value))
            {
                if (value != null && !value.IsCurrentUser && ScopeMode == ReleaseScopeMode.CurrentUserAll)
                    ScopeMode = ReleaseScopeMode.SelectedOwner;
                UpdateSelection();
            }
        }
    }

    public ReleaseScopeMode ScopeMode
    {
        get => _scopeMode;
        set
        {
            if (SetProperty(ref _scopeMode, value))
            {
                OnPropertyChanged(nameof(IsCurrentUserScope));
                OnPropertyChanged(nameof(IsSelectedOwnerScope));
                UpdateSelection();
            }
        }
    }

    public bool IsCurrentUserScope
    {
        get => ScopeMode == ReleaseScopeMode.CurrentUserAll;
        set { if (value) ScopeMode = ReleaseScopeMode.CurrentUserAll; }
    }

    public bool IsSelectedOwnerScope
    {
        get => ScopeMode == ReleaseScopeMode.SelectedOwner;
        set { if (value) ScopeMode = ReleaseScopeMode.SelectedOwner; }
    }

    public WorksharingCategoryOption SelectedCategory
    {
        get => _selectedCategory;
        set
        {
            if (SetProperty(ref _selectedCategory, value))
                UpdateSelection();
        }
    }

    public string Status
    {
        get => _status;
        set => SetProperty(ref _status, value);
    }

    public string ReleaseHint
    {
        get => _releaseHint;
        private set
        {
            if (SetProperty(ref _releaseHint, value))
                OnPropertyChanged(nameof(HasReleaseHint));
        }
    }

    public bool HasReleaseHint => !string.IsNullOrEmpty(ReleaseHint);

    public string SelectionSummary
    {
        get => _selectionSummary;
        private set => SetProperty(ref _selectionSummary, value);
    }

    public bool Busy
    {
        get => _busy;
        set
        {
            if (SetProperty(ref _busy, value))
            {
                AnalyzeCommand.RaiseCanExecuteChanged();
                ReleaseCommand.RaiseCanExecuteChanged();
                UseActiveCommand.RaiseCanExecuteChanged();
                BrowseCommand.RaiseCanExecuteChanged();
                OnPropertyChanged(nameof(CanRelease));
            }
        }
    }

    public bool IsProgressVisible
    {
        get => _isProgressVisible;
        set => SetProperty(ref _isProgressVisible, value);
    }

    public bool IsIndeterminate
    {
        get => _isIndeterminate;
        set => SetProperty(ref _isIndeterminate, value);
    }

    public double Progress
    {
        get => _progress;
        set => SetProperty(ref _progress, value);
    }

    public string ProgressText
    {
        get => _progressText;
        set => SetProperty(ref _progressText, value);
    }

    public bool CanRelease =>
        !Busy &&
        _allItems.Count > 0 &&
        !string.IsNullOrEmpty(CurrentUser) &&
        string.Equals(TargetOwner, CurrentUser, StringComparison.OrdinalIgnoreCase) &&
        FilteredItems.Count > 0;

    public string TargetOwner => ScopeMode == ReleaseScopeMode.CurrentUserAll ? CurrentUser : SelectedOwner?.Owner;

    public event Action<string> AnalyzeRequested;
    public event Action<string, string, WorksharingItemKind?> ReleaseRequested;
    public event Action UseActiveRequested;

    public RelayCommand BrowseCommand { get; }
    public RelayCommand UseActiveCommand { get; }
    public RelayCommand AnalyzeCommand { get; }
    public RelayCommand ReleaseCommand { get; }

    public RelinquishViewModel()
    {
        CategoryOptions.Add(new WorksharingCategoryOption(null, Loc.Get("Relinquish_CategoryAll")));
        CategoryOptions.Add(new WorksharingCategoryOption(WorksharingItemKind.UserWorkset, Loc.Get("Relinquish_CategoryUserWorksets")));
        CategoryOptions.Add(new WorksharingCategoryOption(WorksharingItemKind.StandardWorkset, Loc.Get("Relinquish_CategoryStandardWorksets")));
        CategoryOptions.Add(new WorksharingCategoryOption(WorksharingItemKind.FamilyWorkset, Loc.Get("Relinquish_CategoryFamilyWorksets")));
        CategoryOptions.Add(new WorksharingCategoryOption(WorksharingItemKind.ViewWorkset, Loc.Get("Relinquish_CategoryViewWorksets")));
        CategoryOptions.Add(new WorksharingCategoryOption(WorksharingItemKind.BorrowedElement, Loc.Get("Relinquish_CategoryElements")));
        _selectedCategory = CategoryOptions[0];

        BrowseCommand = new RelayCommand(_ => BrowseFiles(), _ => !Busy);
        UseActiveCommand = new RelayCommand(_ => UseActiveRequested?.Invoke(), _ => !Busy);
        AnalyzeCommand = new RelayCommand(_ => StartAnalyze(), _ => !Busy && !string.IsNullOrWhiteSpace(ModelPathText));
        ReleaseCommand = new RelayCommand(_ => StartRelease(), _ => CanRelease);

        LocalizationManager.Instance.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(LocalizationManager.CurrentLanguage))
                RefreshLocalizedTexts();
        };
    }

    private void RefreshLocalizedTexts()
    {
        OnPropertyChanged(nameof(CurrentUserAllTitle));
        OnPropertyChanged(nameof(SelectedOwnerTitle));
        UpdateSelection();
    }

    public void SetCurrentUser(string user)
    {
        CurrentUser = user ?? "";
    }

    public void SetAnalysis(IEnumerable<WorksharingItemInfo> items, string currentUser, string analyzedPath)
    {
        _allItems.Clear();
        if (items != null)
            _allItems.AddRange(items);

        CurrentUser = currentUser ?? "";
        Owners.Clear();
        foreach (var summary in WorksharingAnalyzer.Aggregate(_allItems, CurrentUser))
            Owners.Add(summary);

        var currentRow = Owners.FirstOrDefault(o => o.IsCurrentUser);
        _selectedOwner = currentRow ?? Owners.FirstOrDefault();
        OnPropertyChanged(nameof(SelectedOwner));
        if (currentRow != null)
            ScopeMode = ReleaseScopeMode.CurrentUserAll;
        else
            ScopeMode = ReleaseScopeMode.SelectedOwner;

        UpdateSelection();
        Status = Loc.Format("Relinquish_AnalysisSummary", Owners.Count, _allItems.Count);
    }

    public void SetProgress(string text, double percent, bool indeterminate = false)
    {
        IsProgressVisible = true;
        ProgressText = text;
        IsIndeterminate = indeterminate;
        if (!indeterminate)
            Progress = Math.Max(0, Math.Min(100, percent));
    }

    public void FinishProgress(string status)
    {
        Progress = 100;
        IsIndeterminate = false;
        IsProgressVisible = false;
        Status = status;
    }

    private void StartAnalyze()
    {
        if (Busy || string.IsNullOrWhiteSpace(ModelPathText))
            return;

        AnalyzeRequested?.Invoke(ModelPathText.Trim());
    }

    private void StartRelease()
    {
        if (!CanRelease)
            return;

        ReleaseRequested?.Invoke(ModelPathText.Trim(), TargetOwner, SelectedCategory?.Kind);
    }

    private void UpdateSelection()
    {
        var owner = TargetOwner;
        var kind = SelectedCategory?.Kind;
        var filtered = WorksharingAnalyzer.Filter(_allItems, owner, kind);

        FilteredItems.Clear();
        foreach (var item in filtered.Take(500))
            FilteredItems.Add(item);

        var worksets = filtered.Count(f => f.IsWorkset);
        var elements = filtered.Count - worksets;
        SelectionSummary = Loc.Format("Relinquish_SelectionSummary", worksets, elements);

        var isOtherUser = _allItems.Count > 0 &&
                          !string.IsNullOrEmpty(owner) &&
                          !string.IsNullOrEmpty(CurrentUser) &&
                          !string.Equals(owner, CurrentUser, StringComparison.OrdinalIgnoreCase);
        ReleaseHint = isOtherUser ? Loc.Format("Relinquish_OtherUserHint", CurrentUser) : "";

        OnPropertyChanged(nameof(TargetOwner));
        OnPropertyChanged(nameof(CanRelease));
        ReleaseCommand.RaiseCanExecuteChanged();
    }

    private void BrowseFiles()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = Loc.Get("Dialog_FilterRvt"),
            Multiselect = false,
            Title = Loc.Get("Relinquish_PickModelsTitle")
        };
        if (dialog.ShowDialog() == true)
            ModelPathText = dialog.FileName;
    }
}
