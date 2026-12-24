using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using NPlugin.Core.Clash;
using NPlugin.Core.Coordination;
using NPlugin.UI.Infrastructure;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.UI.ViewModels;

public class CategoryItem
{
    public int Id { get; set; }
    public string Name { get; set; }
    public override string ToString() => Name;
}

public class ClashTestItem
{
    public string SourcePath { get; set; }
    public string TestName { get; set; }
    public int Count { get; set; }
    public string DisplayName => $"{TestName} ({Count}) — {Path.GetFileName(SourcePath)}";
}

public class ClashRow : ViewModelBase
{
    public long AId { get; set; }
    public long BId { get; set; }
    public string AName { get; set; }
    public string BName { get; set; }
    public string ASystem { get; set; }
    public string BSystem { get; set; }
    public string Level { get; set; }
    public string TestName { get; set; }
    public string TestId { get; set; }
    public string ProjectId { get; set; }
    public string RunId { get; set; }
    public string SourceRevision { get; set; }
    public string ResultGuid { get; set; }
    public string Kind { get; set; } = "Hard";
    public string SourcePath { get; set; }
    public string ClashName { get; set; }
    public string ClashStatus { get; set; }
    public string Description { get; set; }
    public string GroupName { get; set; }
    public string AModel { get; set; }
    public string BModel { get; set; }
    public string AUniqueId { get; set; } = "";
    public string BUniqueId { get; set; } = "";
    public string ALinkInstanceId { get; set; } = "";
    public string BLinkInstanceId { get; set; } = "";
    public string AModelId { get; set; } = "";
    public string BModelId { get; set; } = "";
    public string AInstancePath { get; set; } = "";
    public string BInstancePath { get; set; } = "";
    public string ExistingComments { get; set; } = "";
    public double? PointXFeet { get; set; }
    public double? PointYFeet { get; set; }
    public double? PointZFeet { get; set; }

    private string _proposedStatus = "Reviewed";
    public string ProposedStatus { get => _proposedStatus; set => SetProperty(ref _proposedStatus, value); }
    private string _decision = EngineerDecisionReason.NeedsClarification;
    public string Decision { get => _decision; set => SetProperty(ref _decision, value); }
    private string _responseComment = "";
    public string ResponseComment { get => _responseComment; set => SetProperty(ref _responseComment, value); }
    private string _autoCheckResult = "Не проверялось";
    public string AutoCheckResult { get => _autoCheckResult; set => SetProperty(ref _autoCheckResult, value); }
    public string Author { get; set; } = Environment.UserName;
    public DateTime ResponseCreatedAt { get; set; } = DateTime.UtcNow;
    public string ResponseMethod { get; set; } = "manual";
    public string ResponseId { get; set; } = "E" + Guid.NewGuid().ToString("N");

    private bool _checked = true;
    public bool Checked
    {
        get => _checked;
        set => SetProperty(ref _checked, value);
    }
}

public class ClashSettings
{
    public int LeftCategoryId { get; set; }
    public int RightCategoryId { get; set; }
}

public sealed class DecisionItem
{
    public string Code { get; set; }
    public string Name { get; set; }
    public override string ToString() => Name;
}

public class ClashViewModel : ViewModelBase
{
    public ObservableCollection<CategoryItem> LeftCategories { get; } = new ObservableCollection<CategoryItem>();
    public ObservableCollection<CategoryItem> RightCategories { get; } = new ObservableCollection<CategoryItem>();
    public ObservableCollection<ClashTestItem> Reports { get; } = new ObservableCollection<ClashTestItem>();
    public ObservableCollection<ClashRow> Clashes { get; } = new ObservableCollection<ClashRow>();
    public ObservableCollection<ClashRow> FilteredClashes { get; } = new ObservableCollection<ClashRow>();
    public ObservableCollection<string> ProposedStatuses { get; } = new ObservableCollection<string>(new[] { "New", "Active", "Reviewed", "Approved", "Resolved" });
    public ObservableCollection<DecisionItem> Decisions { get; } = new ObservableCollection<DecisionItem>(new[]
    {
        new DecisionItem { Code = EngineerDecisionReason.WorkCompleted, Name = "Отработано" },
        new DecisionItem { Code = EngineerDecisionReason.FalsePositive, Name = "Ложное срабатывание" },
        new DecisionItem { Code = EngineerDecisionReason.AcceptedIntersection, Name = "Допустимое пересечение" },
        new DecisionItem { Code = EngineerDecisionReason.NeedsClarification, Name = "Нужно уточнение" },
    });
    public ObservableCollection<string> StatusFilters { get; } = new ObservableCollection<string>(new[] { "", "New", "Active", "Reviewed", "Approved", "Resolved" });
    private string _statusFilter = "";
    public string StatusFilter { get => _statusFilter; set { if (SetProperty(ref _statusFilter, value)) ApplyFilters(); } }
    private string _textFilter = "";
    public string TextFilter { get => _textFilter; set { if (SetProperty(ref _textFilter, value)) ApplyFilters(); } }

    private CategoryItem _leftCategory;
    public CategoryItem LeftCategory
    {
        get => _leftCategory;
        set => SetProperty(ref _leftCategory, value);
    }

    private CategoryItem _rightCategory;
    public CategoryItem RightCategory
    {
        get => _rightCategory;
        set => SetProperty(ref _rightCategory, value);
    }

    private ClashTestItem _selectedReport;
    public ClashTestItem SelectedReport
    {
        get => _selectedReport;
        set => SetProperty(ref _selectedReport, value);
    }

    private ClashRow _selectedClash;
    public ClashRow SelectedClash
    {
        get => _selectedClash;
        set => SetProperty(ref _selectedClash, value);
    }

    private string _status = Loc.Get("Clash_EmptyHint");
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

    private int _progress;
    public int Progress
    {
        get => _progress;
        set => SetProperty(ref _progress, value);
    }

    public bool CancelRequested { get; private set; }

    public event Action<ClashSettings> RunRequested;
    public event Action<ClashRow> SelectRequested;
    public event Action<ClashRow> ShowViewRequested;
    public event Action<ClashRow> IsolateRequested;
    public event Action<IEnumerable<ClashRow>> ExportExcelRequested;
    public event Action<IEnumerable<ClashRow>> ExportResponsesRequested;
    public event Action<IEnumerable<ClashRow>> ExportTopologyRequested;
    public event Action<ClashRow> AutoCheckRequested;

    public RelayCommand RunCommand { get; }
    public RelayCommand AddReportsCommand { get; }
    public RelayCommand RemoveReportCommand { get; }
    public RelayCommand SelectCommand { get; }
    public RelayCommand ShowViewCommand { get; }
    public RelayCommand IsolateCommand { get; }
    public RelayCommand ExportExcelCommand { get; }
    public RelayCommand ExportResponsesCommand { get; }
    public RelayCommand ExportTopologyCommand { get; }
    public RelayCommand AutoCheckCommand { get; }
    public RelayCommand CancelCommand { get; }

    public ClashViewModel()
    {
        RunCommand = new RelayCommand(_ =>
        {
            CancelRequested = false;
            RunRequested?.Invoke(CaptureSettings());
        }, _ => !Busy && LeftCategory != null && RightCategory != null);
        AddReportsCommand = new RelayCommand(_ => AddReports(), _ => !Busy);
        RemoveReportCommand = new RelayCommand(_ => RemoveSelectedReport(), _ => !Busy && SelectedReport != null);
        SelectCommand = new RelayCommand(_ => SelectRequested?.Invoke(SelectedClash),
            _ => SelectedClash != null && !Busy);
        ShowViewCommand = new RelayCommand(_ => ShowViewRequested?.Invoke(SelectedClash),
            _ => SelectedClash != null && !Busy);
        IsolateCommand = new RelayCommand(_ => IsolateRequested?.Invoke(SelectedClash),
            _ => SelectedClash != null && !Busy);
        ExportExcelCommand = new RelayCommand(_ => ExportExcelRequested?.Invoke(Clashes),
            _ => Clashes.Count > 0 && !Busy);
        ExportResponsesCommand = new RelayCommand(_ => ExportResponses(), _ => Clashes.Count > 0 && !Busy);
        ExportTopologyCommand = new RelayCommand(_ => ExportTopologyRequested?.Invoke(Clashes), _ => Clashes.Count > 0 && !Busy);
        AutoCheckCommand = new RelayCommand(_ => AutoCheckRequested?.Invoke(SelectedClash), _ => SelectedClash != null && !Busy);
        CancelCommand = new RelayCommand(_ => CancelRequested = true, _ => Busy);
    }

    private void ExportResponses()
    {
        var rows = Clashes.Where(row => row.Checked).ToList();
        var invalid = rows.Where(row => EngineerDecisionReason.RequiresComment(row.Decision) && string.IsNullOrWhiteSpace(row.ResponseComment)).ToList();
        if (invalid.Count > 0)
        {
            Status = "Для допустимого и ложного пересечения обязателен комментарий: " + string.Join(", ", invalid.Take(5).Select(row => row.ClashName));
            return;
        }
        ExportResponsesRequested?.Invoke(rows);
    }

    public void ApplyFilters()
    {
        var selected = SelectedClash;
        FilteredClashes.Clear();
        foreach (var row in Clashes)
        {
            if (!string.IsNullOrWhiteSpace(StatusFilter) && !string.Equals(row.ClashStatus, StatusFilter, StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.IsNullOrWhiteSpace(TextFilter))
            {
                var text = string.Join(" ", row.TestName, row.ClashName, row.AName, row.BName, row.AModel, row.BModel, row.AId, row.BId);
                if (text.IndexOf(TextFilter, StringComparison.OrdinalIgnoreCase) < 0) continue;
            }
            FilteredClashes.Add(row);
        }
        SelectedClash = FilteredClashes.Contains(selected) ? selected : FilteredClashes.FirstOrDefault();
    }

    public ClashSettings CaptureSettings()
    {
        return new ClashSettings
        {
            LeftCategoryId = LeftCategory.Id,
            RightCategoryId = RightCategory.Id
        };
    }

    public void SetCategories(IEnumerable<CategoryItem> items)
    {
        LeftCategories.Clear();
        RightCategories.Clear();
        foreach (var item in items)
        {
            LeftCategories.Add(item);
            RightCategories.Add(new CategoryItem { Id = item.Id, Name = item.Name });
        }

        if (LeftCategories.Count > 0) LeftCategory = LeftCategories[0];
        if (RightCategories.Count > 1) RightCategory = RightCategories[1];
    }

    public void AddReports()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = Loc.Get("Dialog_FilterClashXml"),
            Multiselect = true,
            Title = Loc.Get("Clash_AddReportsTitle")
        };
        if (dialog.ShowDialog() != true)
            return;

        var added = 0;
        foreach (var path in dialog.FileNames)
        {
            try
            {
                var report = NavisworksClashReportReader.Load(path);
                foreach (var test in report.Tests)
                {
                    Reports.Add(new ClashTestItem
                    {
                        SourcePath = path,
                        TestName = string.IsNullOrWhiteSpace(test.Name) ? Loc.Get("Clash_Test") : test.Name,
                        Count = test.Results.Count
                    });
                    foreach (var result in test.Results)
                        Clashes.Add(FromNavisworks(report, test, result));
                    added += test.Results.Count;
                }
            }
            catch (Exception ex)
            {
                Status = Loc.Format("Error_ReadingFile", Path.GetFileName(path), ex.Message);
            }
        }

        if (added > 0)
            Status = Loc.Format("Clash_ReportsLoaded", Reports.Count, Clashes.Count);
        ApplyFilters();
        if (SelectedReport == null)
            SelectedReport = Reports.FirstOrDefault();
    }

    private void RemoveSelectedReport()
    {
        var selected = SelectedReport;
        if (selected == null)
            return;

        var sameTest = Reports
            .Where(r => string.Equals(r.SourcePath, selected.SourcePath, StringComparison.OrdinalIgnoreCase)
                        && r.TestName == selected.TestName)
            .Select(r => r.TestName)
            .ToList();
        foreach (var row in Clashes.Where(r => sameTest.Contains(r.TestName)
                     && string.Equals(r.SourcePath, selected.SourcePath, StringComparison.OrdinalIgnoreCase)).ToList())
            Clashes.Remove(row);
        foreach (var report in Reports.Where(r => string.Equals(r.SourcePath, selected.SourcePath, StringComparison.OrdinalIgnoreCase)
                                                  && r.TestName == selected.TestName).ToList())
            Reports.Remove(report);
        SelectedReport = Reports.FirstOrDefault();
        ApplyFilters();
        Status = Loc.Format("Clash_ClashesCount", Clashes.Count);
    }

    private static ClashRow FromNavisworks(NavisworksClashReport report, NavisworksClashTest test, NavisworksClashResult result)
    {
        var a = result.Objects.ElementAtOrDefault(0) ?? new NavisworksClashObject();
        var b = result.Objects.ElementAtOrDefault(1) ?? new NavisworksClashObject();
        return new ClashRow
        {
            TestName = test.Name,
            TestId = string.IsNullOrWhiteSpace(test.TestId) ? test.Name : test.TestId,
            ProjectId = report.ProjectId ?? "",
            RunId = report.RunId ?? "",
            SourceRevision = report.SourceRevision ?? "",
            ResultGuid = result.Guid ?? "",
            Kind = test.Kind ?? "Hard",
            SourcePath = test.SourcePath,
            ClashName = result.Name,
            ClashStatus = result.Status,
            Description = result.Description,
            GroupName = result.GroupName,
            AId = a.ElementId ?? 0,
            BId = b.ElementId ?? 0,
            AName = a.ItemName,
            BName = b.ItemName,
            AModel = a.ModelName,
            BModel = b.ModelName,
            AUniqueId = a.UniqueId ?? "",
            BUniqueId = b.UniqueId ?? "",
            ALinkInstanceId = a.LinkInstanceId ?? "",
            BLinkInstanceId = b.LinkInstanceId ?? "",
            AModelId = a.ModelId ?? "",
            BModelId = b.ModelId ?? "",
            AInstancePath = a.InstancePath ?? "",
            BInstancePath = b.InstancePath ?? "",
            ExistingComments = string.Join("\n", result.Comments.Select(comment => comment.Author + ": " + comment.Body)),
            PointXFeet = result.PointXFeet,
            PointYFeet = result.PointYFeet,
            PointZFeet = result.PointZFeet
        };
    }

    public void SetClashes(IEnumerable<ClashRow> rows)
    {
        Clashes.Clear();
        foreach (var row in rows)
            Clashes.Add(row);
        ApplyFilters();
        Status = Loc.Format("Clash_ClashesCount", Clashes.Count);
    }

    public void ReportProgress(int done, int total, string status)
    {
        Progress = total > 0 ? done * 100 / total : 0;
        Status = status;
    }
}
