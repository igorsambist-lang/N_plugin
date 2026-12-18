using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using NPlugin.Core;
using NPlugin.Core.Exporting;
using NPlugin.UI.Infrastructure;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.UI.ViewModels;

public static class ModelExportFormats
{
    public const string RvtDetached = "RvtDetached";
    public const string RvtCentral = "RvtCentral";
    public const string RvtAudit = "RvtAudit";
    public const string RvtCleanup = "RvtCleanup";
    public const string RvtPackage = "RvtPackage";
    public const string Nwc = "NWC";
    public const string Ifc = "IFC";
}

public class ExportFormatItem
{
    public string Code { get; set; }
    public string Name { get; set; }
    public override string ToString() => Name;
}

public class ModelExportViewRow : ViewModelBase
{
    private bool _isExport = true;
    public bool IsExport { get => _isExport; set => SetProperty(ref _isExport, value); }
    private string _viewName;
    public string ViewName
    {
        get => _viewName;
        set => SetProperty(ref _viewName, value);
    }

    private string _outputName;
    public string OutputName
    {
        get => _outputName;
        set => SetProperty(ref _outputName, value);
    }
}

public class ModelRow : ViewModelBase
{
    public string Path { get; set; }
    public ModelExportProject Project { get; set; }
    private bool _isExpanded;
    public bool IsExpanded { get => _isExpanded; set => SetProperty(ref _isExpanded, value); }
    public ExportOptionsSettings ExportOverrides { get; set; }
    public string NwcOutputDir { get; set; } = "";
    public string IfcOutputDir { get; set; } = "";
    public string RvtOutputFile { get; set; } = "";
    private bool _isExport = true;
    public bool IsExport { get => _isExport; set => SetProperty(ref _isExport, value); }
    private bool _toRvt = true;
    public bool ToRvt { get => _toRvt; set => SetProperty(ref _toRvt, value); }
    private bool _toNwc;
    public bool ToNwc { get => _toNwc; set => SetProperty(ref _toNwc, value); }
    private bool _toIfc;
    public bool ToIfc { get => _toIfc; set => SetProperty(ref _toIfc, value); }
    public string FileName => System.IO.Path.GetFileName(Path);
    public ObservableCollection<ModelExportViewRow> Views { get; } = new ObservableCollection<ModelExportViewRow>();
    public ObservableCollection<string> AvailableViews { get; } = new ObservableCollection<string>();

    private string _format = ModelExportFormats.RvtDetached;
    public string Format
    {
        get => _format;
        set
        {
            if (!SetProperty(ref _format, value)) return;
            ToRvt = value != ModelExportFormats.Nwc && value != ModelExportFormats.Ifc;
            ToNwc = value == ModelExportFormats.Nwc;
            ToIfc = value == ModelExportFormats.Ifc;
        }
    }

    private string _outputName;
    public string OutputName
    {
        get => _outputName;
        set => SetProperty(ref _outputName, value);
    }

    private string _status = Loc.Get("Status_InQueue");
    public string Status
    {
        get => _status;
        set => SetProperty(ref _status, value);
    }

    private ModelExportViewRow _selectedView;
    public ModelExportViewRow SelectedView
    {
        get => _selectedView;
        set => SetProperty(ref _selectedView, value);
    }

    private string _selectedAvailableView;
    public string SelectedAvailableView
    {
        get => _selectedAvailableView;
        set => SetProperty(ref _selectedAvailableView, value);
    }
}

public class ModelExportProject : ViewModelBase
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    private bool _isExpanded;
    public bool IsExpanded { get => _isExpanded; set => SetProperty(ref _isExpanded, value); }
    public string RevitVersion { get; set; } = "";
    public ExportOptionsSettings ExportOptions { get; set; } = new ExportOptionsSettings();
    public ObservableCollection<ModelRow> Models { get; } = new ObservableCollection<ModelRow>();

    private string _name;
    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    private string _outputDir;
    public string OutputDir
    {
        get => _outputDir;
        set => SetProperty(ref _outputDir, value);
    }

    private ModelRow _selectedModel;
    public ModelRow SelectedModel
    {
        get => _selectedModel;
        set => SetProperty(ref _selectedModel, value);
    }

    private bool _isScheduled;
    public bool IsScheduled
    {
        get => _isScheduled;
        set => SetProperty(ref _isScheduled, value);
    }

    private DateTime? _scheduleDate = DateTime.Today.AddDays(1);
    public DateTime? ScheduleDate
    {
        get => _scheduleDate;
        set => SetProperty(ref _scheduleDate, value);
    }

    private string _scheduleTime = "03:00";
    public string ScheduleTime
    {
        get => _scheduleTime;
        set => SetProperty(ref _scheduleTime, value);
    }

    private string _status;
    public string Status
    {
        get => _status;
        set => SetProperty(ref _status, value);
    }
}

public class ModelExportSettings
{
    public List<ModelExportProjectSettings> Projects { get; set; } = new List<ModelExportProjectSettings>();
}

public class ExportSummaryRow
{
    public string Model { get; set; }
    public string Format { get; set; }
    public string Outcome { get; set; }
    public string Reason { get; set; }
}

public class ModelExportProjectSettings
{
    public string Id { get; set; }
    public bool IsExpanded { get; set; }
    public ExportOptionsSettings ExportOptions { get; set; } = new ExportOptionsSettings();
    public int TemplateVersion { get; set; } = 1;
    public string PresetId { get; set; } = "default";
    public int PresetVersion { get; set; } = 1;
    public string NameTemplate { get; set; } = "";
    public string Name { get; set; }
    public string OutputDir { get; set; }
    public bool IsScheduled { get; set; }
    public DateTime ScheduledAt { get; set; }
    public DateTime? LastStartedAt { get; set; }
    public string LastStatus { get; set; }
    public string RevitVersion { get; set; }
    public List<ModelExportModelSettings> Models { get; set; } = new List<ModelExportModelSettings>();
}

public class ModelExportModelSettings
{
    public string Path { get; set; }
    public ExportOptionsSettings ExportOverrides { get; set; }
    public bool IsExport { get; set; } = true;
    public bool IsExpanded { get; set; }
    public string Format { get; set; }
    public List<string> Formats { get; set; } = new List<string>();
    public string OutputName { get; set; }
    public string NwcOutputDir { get; set; } = "";
    public string IfcOutputDir { get; set; } = "";
    public string RvtOutputFile { get; set; } = "";
    public List<ModelExportViewSettings> Views { get; set; } = new List<ModelExportViewSettings>();
}

public class ModelExportViewSettings
{
    public bool IsExport { get; set; } = true;
    public string ViewName { get; set; }
    public string OutputName { get; set; }
}

public class ModelExportViewModel : ViewModelBase
{
    private readonly Services.ModelExportTemplateStore _templateStore = Services.ModelExportTemplateStore.Default;
    public List<string> RevitServerHosts { get; set; } = new List<string>();
    public string RevitVersion { get; set; } = "";
    public ObservableCollection<ExportFormatItem> Formats { get; } = new ObservableCollection<ExportFormatItem>(
        new[]
        {
            new ExportFormatItem { Code = ModelExportFormats.RvtDetached, Name = Loc.Get("ExportFmt_RvtDetached") },
            new ExportFormatItem { Code = ModelExportFormats.RvtCentral, Name = Loc.Get("ExportFmt_RvtCentral") },
            new ExportFormatItem { Code = ModelExportFormats.RvtAudit, Name = Loc.Get("ExportFmt_RvtAudit") },
            new ExportFormatItem { Code = ModelExportFormats.RvtCleanup, Name = Loc.Get("ExportFmt_RvtCleanup") },
            new ExportFormatItem { Code = ModelExportFormats.RvtPackage, Name = Loc.Get("ExportFmt_RvtPackage") },
            new ExportFormatItem { Code = ModelExportFormats.Nwc, Name = "NWC — Navisworks" },
            new ExportFormatItem { Code = ModelExportFormats.Ifc, Name = "IFC" }
        });

    public ObservableCollection<ModelExportProject> Projects { get; } = new ObservableCollection<ModelExportProject>();

    private ModelExportProject _selectedProject;
    public ModelExportProject SelectedProject
    {
        get => _selectedProject;
        set => SetProperty(ref _selectedProject, value);
    }

    private string _status = Loc.Get("Export_SetupProjectHint");
    public string Status
    {
        get => _status;
        set => SetProperty(ref _status, value);
    }

    private bool _busy;
    public bool Busy
    {
        get => _busy;
        set
        {
            if (SetProperty(ref _busy, value))
            {
                CancelCommand.RaiseCanExecuteChanged();
                ExportCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public ObservableCollection<ExportSummaryRow> SummaryItems { get; } = new ObservableCollection<ExportSummaryRow>();

    public event Action<ModelExportSettings> ExportRequested;
    public event Action<ModelRow> LoadViewsRequested;
    public event Action CancelRequested;

    public RelayCommand AddProjectCommand { get; }
    public RelayCommand RemoveProjectCommand { get; }
    public RelayCommand AddCommand { get; }
    public RelayCommand AddPathCommand { get; }
    public RelayCommand RemoveCommand { get; }
    public RelayCommand AddViewCommand { get; }
    public RelayCommand RemoveViewCommand { get; }
    public RelayCommand LoadViewsCommand { get; }
    public RelayCommand ImportSettingsCommand { get; }
    public RelayCommand ExportSettingsCommand { get; }
    public RelayCommand SaveTemplatesCommand { get; }
    public RelayCommand ExportCommand { get; }
    public RelayCommand CancelCommand { get; }

    public ModelExportViewModel()
    {
        AddProjectCommand = new RelayCommand(_ => AddProject(), _ => !Busy);
        RemoveProjectCommand = new RelayCommand(_ => RemoveSelectedProject(), _ => !Busy && SelectedProject != null);
        AddCommand = new RelayCommand(_ => AddFiles(), _ => !Busy && SelectedProject != null);
        AddPathCommand = new RelayCommand(_ => AddPath(), _ => !Busy && SelectedProject != null);
        RemoveCommand = new RelayCommand(_ => RemoveSelectedModel(),
            _ => !Busy && SelectedProject?.SelectedModel != null);
        AddViewCommand = new RelayCommand(_ => AddView(), _ => !Busy && SelectedProject?.SelectedModel != null);
        RemoveViewCommand = new RelayCommand(_ => RemoveSelectedView(),
            _ => !Busy && SelectedProject?.SelectedModel?.SelectedView != null);
        LoadViewsCommand = new RelayCommand(_ => LoadViewsRequested?.Invoke(SelectedProject?.SelectedModel),
            _ => !Busy && SelectedProject?.SelectedModel != null);
        ImportSettingsCommand = new RelayCommand(_ => ImportSettings(), _ => !Busy);
        ExportSettingsCommand = new RelayCommand(_ => ExportSettings(), _ => !Busy && Projects.Count > 0);
        SaveTemplatesCommand = new RelayCommand(_ => SaveTemplates(), _ => !Busy);
        ExportCommand = new RelayCommand(_ => ExportRequested?.Invoke(CaptureSettings()), _ => CanExport());
        CancelCommand = new RelayCommand(_ => CancelRequested?.Invoke(), _ => Busy);
        var stored = _templateStore.Load();
        if (stored.Projects.Count > 0) LoadSettings(stored);
        else AddProject();
    }

    public void LoadSettings(ModelExportSettings settings)
    {
        Projects.Clear();
        foreach (var project in settings?.Projects ?? new List<ModelExportProjectSettings>()) AddProject(FromSettings(project));
        if (Projects.Count > 0) { SelectedProject = Projects[0]; Projects[0].IsExpanded = true; }
    }

    public void SaveTemplates()
    {
        _templateStore.Save(CaptureSettings());
        Status = "Объекты и модели сохранены в общий шаблон N Plugin.";
    }

    public void AddProject(ModelExportProject project = null)
    {
        if (project == null)
        {
            project = new ModelExportProject
            {
                Name = Loc.Get("Common_ProjectPrefix") + (Projects.Count + 1),
                IsExpanded = true,
                OutputDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    "NPlugin", "Exports")
            };
        }
        Projects.Add(project);
        SelectedProject = project;
    }

    public void DeleteProject(ModelExportProject project)
    {
        if (project == null) return;
        Projects.Remove(project);
        SelectedProject = Projects.FirstOrDefault();
        _templateStore.Save(CaptureSettings());
        Status = "Объект удалён из общего списка.";
    }

    private void RemoveSelectedProject()
    {
        if (SelectedProject == null)
            return;
        var index = Projects.IndexOf(SelectedProject);
        Projects.Remove(SelectedProject);
        SelectedProject = Projects.ElementAtOrDefault(Math.Min(index, Projects.Count - 1));
    }

    private void AddFiles()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = AllowNwcSources ? "Модели Revit и Navisworks (*.rvt;*.nwc)|*.rvt;*.nwc" : Loc.Get("Dialog_FilterRvt"),
            Multiselect = true,
            Title = Loc.Get("Export_PickModelsTitle")
        };
        if (dialog.ShowDialog() != true || SelectedProject == null)
            return;

        foreach (var file in dialog.FileNames)
        {
            if (SelectedProject.Models.Any(m => string.Equals(m.Path, file, StringComparison.OrdinalIgnoreCase)))
                continue;
            SelectedProject.Models.Add(new ModelRow
            {
                Project = SelectedProject,
                Path = file,
                OutputName = System.IO.Path.GetFileNameWithoutExtension(file)
            });
        }

        SelectedProject.SelectedModel = SelectedProject.SelectedModel ?? SelectedProject.Models.FirstOrDefault();
        Status = Loc.Format("Export_ModelsInProject", SelectedProject.Models.Count);
    }

    private void AddPath()
    {
        if (SelectedProject == null)
            return;
        var dialog = new Views.RevitServerBrowserWindow(RevitServerHosts,
            string.IsNullOrWhiteSpace(SelectedProject.RevitVersion) ? RevitVersion : SelectedProject.RevitVersion);
        if (dialog.ShowDialog() != true) return;
        foreach (var path in dialog.SelectedPaths)
        {
            if (SelectedProject.Models.Any(model => string.Equals(model.Path, path, StringComparison.OrdinalIgnoreCase))) continue;
            var model = new ModelRow
            {
                Project = SelectedProject,
                Path = path,
                OutputName = System.IO.Path.GetFileNameWithoutExtension(path),
            };
            SelectedProject.Models.Add(model);
            SelectedProject.SelectedModel = model;
        }
        Status = "Модели Revit Server добавлены в объект.";
    }

    private void RemoveSelectedModel()
    {
        if (SelectedProject?.SelectedModel != null)
            SelectedProject.Models.Remove(SelectedProject.SelectedModel);
    }

    private void AddView()
    {
        var model = SelectedProject?.SelectedModel;
        if (model == null)
            return;
        var viewName = model.SelectedAvailableView;
        if (string.IsNullOrWhiteSpace(viewName))
            viewName = "Navisworks";
        var row = new ModelExportViewRow { ViewName = viewName, OutputName = viewName };
        model.Views.Add(row);
        model.SelectedView = row;
    }

    private void RemoveSelectedView()
    {
        var model = SelectedProject?.SelectedModel;
        if (model?.SelectedView != null)
            model.Views.Remove(model.SelectedView);
    }

    public bool AllowNwcSources { get; set; }
    public IReadOnlyList<string> InstalledRevitYears { get; } = NPlugin.Core.Manager.RevitVersionDetector.SupportedYears
        .Where(year => NPlugin.Core.Manager.RevitVersionDetector.FindRevitInstallPath(year) != null).ToList();

    private bool CanExport()
    {
        if (Busy)
            return false;
        var configured = Projects.Where(p => p.Models.Any(model => model.IsExport)).ToList();
        return configured.Count > 0 && configured.All(p => !string.IsNullOrWhiteSpace(p.OutputDir)
            && (!p.IsScheduled || p.ScheduleDate.HasValue
            && TimeSpan.TryParseExact(p.ScheduleTime, "hh\\:mm", CultureInfo.InvariantCulture, out _)));
    }

    private static List<string> CaptureFormats(ModelRow model)
    {
        var formats = new List<string>();
        if (model.ToRvt) formats.Add(model.Format == ModelExportFormats.Nwc || model.Format == ModelExportFormats.Ifc ? ModelExportFormats.RvtDetached : model.Format);
        if (model.ToNwc) formats.Add(ModelExportFormats.Nwc);
        if (model.ToIfc) formats.Add(ModelExportFormats.Ifc);
        if (formats.Count == 0) formats.Add(model.Format);
        return formats.Distinct().ToList();
    }

    public ModelExportSettings CaptureSettings()
    {
        return new ModelExportSettings
        {
            Projects = Projects.Select(p => new ModelExportProjectSettings
            {
                Id = p.Id,
                IsExpanded = p.IsExpanded,
                RevitVersion = p.RevitVersion ?? "",
                ExportOptions = p.ExportOptions?.Clone() ?? new ExportOptionsSettings(),
                Name = p.Name,
                OutputDir = p.OutputDir,
                IsScheduled = p.IsScheduled,
                ScheduledAt = p.IsScheduled ? p.ScheduleDate.Value.Date +
                    TimeSpan.ParseExact(p.ScheduleTime, "hh\\:mm", CultureInfo.InvariantCulture) : DateTime.MinValue,
                Models = p.Models.Select(m => new ModelExportModelSettings
                {
                    Path = m.Path,
                    ExportOverrides = m.ExportOverrides?.Clone(),
                    IsExport = m.IsExport,
                    IsExpanded = m.IsExpanded,
                    NwcOutputDir = m.NwcOutputDir ?? "",
                    IfcOutputDir = m.IfcOutputDir ?? "",
                    RvtOutputFile = m.RvtOutputFile ?? "",
                    Format = m.Format,
                    Formats = CaptureFormats(m),
                    OutputName = m.OutputName,
                    Views = m.Views.Select(v => new ModelExportViewSettings
                    {
                        IsExport = v.IsExport,
                        ViewName = v.ViewName,
                        OutputName = v.OutputName
                    }).ToList()
                }).ToList()
            }).ToList()
        };
    }

    public ModelRow FindRow(string path)
    {
        return Projects.SelectMany(p => p.Models)
            .FirstOrDefault(m => string.Equals(m.Path, path, StringComparison.OrdinalIgnoreCase));
    }

    public void UpdateModelStatus(string projectId, string path, string status)
    {
        var model = Projects.FirstOrDefault(p => p.Id == projectId)?.Models
            .FirstOrDefault(m => string.Equals(m.Path, path, StringComparison.OrdinalIgnoreCase));
        if (model != null)
            model.Status = status;
    }

    public void SetSummary(IEnumerable<ExportSummaryRow> rows)
    {
        SummaryItems.Clear();
        foreach (var row in rows ?? Enumerable.Empty<ExportSummaryRow>())
            SummaryItems.Add(row);
    }

    public void SetAvailableViews(ModelRow model, IEnumerable<string> views)
    {
        if (model == null)
            return;
        model.AvailableViews.Clear();
        foreach (var view in views ?? Enumerable.Empty<string>())
            model.AvailableViews.Add(view);
        model.SelectedAvailableView = model.AvailableViews.FirstOrDefault();
    }

    private void ExportSettings()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "Future BIM JSON (*.json)|*.json|N Plugin JSON (*.json)|*.json",
            FilterIndex = 1,
            FileName = "Шаблоны Future.json",
            Title = Loc.Get("Export_SaveSettingsTitle")
        };
        if (dialog.ShowDialog() != true)
            return;
        try
        {
            if (dialog.FilterIndex == 1) Services.FutureModelExportExporter.Write(dialog.FileName, CaptureSettings());
            else File.WriteAllText(dialog.FileName, Json.Serialize(CaptureSettings()));
            Status = Loc.Get("Export_SettingsSaved") + dialog.FileName;
        }
        catch (Exception ex)
        {
            Status = Loc.Get("Error_SavingSettings") + ex.Message;
        }
    }

    private void ImportSettings()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = Loc.Get("Dialog_FilterExportJson"),
            Title = Loc.Get("Export_LoadSettingsTitle")
        };
        if (dialog.ShowDialog() != true)
            return;
        try
        {
            var settings = Services.ModelExportTemplateStore.ReadImport(dialog.FileName);
            _templateStore.Merge(settings);
            LoadSettings(_templateStore.Load());
            if (Projects.Count == 0)
                AddProject();
            Status = Loc.Get("Export_SettingsLoaded") + dialog.FileName;
        }
        catch (Exception ex)
        {
            Status = Loc.Get("Error_LoadingSettings") + ex.Message;
            if (Projects.Count == 0)
                AddProject();
        }
    }

    private static ModelExportProject FromSettings(ModelExportProjectSettings settings)
    {
        var project = new ModelExportProject
        {
            Id = string.IsNullOrWhiteSpace(settings.Id) ? Guid.NewGuid().ToString("N") : settings.Id,
            IsExpanded = settings.IsExpanded,
            RevitVersion = settings.RevitVersion ?? "",
            ExportOptions = settings.ExportOptions?.Clone() ?? new ExportOptionsSettings(),
            Name = string.IsNullOrWhiteSpace(settings.Name) ? Loc.Get("Common_Project") : settings.Name,
            OutputDir = settings.OutputDir,
            IsScheduled = settings.IsScheduled,
            ScheduleDate = settings.ScheduledAt == DateTime.MinValue ? DateTime.Today.AddDays(1) : settings.ScheduledAt.Date,
            ScheduleTime = settings.ScheduledAt == DateTime.MinValue ? "03:00" : settings.ScheduledAt.ToString("HH:mm"),
            Status = settings.LastStatus
        };
        foreach (var modelSettings in settings.Models ?? new List<ModelExportModelSettings>())
        {
            var model = new ModelRow
            {
                Project = project,
                Path = modelSettings.Path,
                ExportOverrides = modelSettings.ExportOverrides?.Clone(),
                IsExport = modelSettings.IsExport,
                IsExpanded = modelSettings.IsExpanded,
                NwcOutputDir = modelSettings.NwcOutputDir ?? "",
                IfcOutputDir = modelSettings.IfcOutputDir ?? "",
                RvtOutputFile = modelSettings.RvtOutputFile ?? "",
                Format = string.IsNullOrWhiteSpace(modelSettings.Format) ? ModelExportFormats.RvtDetached : modelSettings.Format,
                OutputName = string.IsNullOrWhiteSpace(modelSettings.OutputName)
                    ? System.IO.Path.GetFileNameWithoutExtension(modelSettings.Path)
                    : modelSettings.OutputName,
                Status = Loc.Get("Status_InQueue")
            };
            foreach (var view in modelSettings.Views ?? new List<ModelExportViewSettings>())
                model.Views.Add(new ModelExportViewRow { IsExport = view.IsExport, ViewName = view.ViewName, OutputName = view.OutputName });
            var formats = modelSettings.Formats != null && modelSettings.Formats.Count > 0
                ? modelSettings.Formats
                : new List<string> { model.Format };
            model.ToRvt = formats.Any(format => format != ModelExportFormats.Nwc && format != ModelExportFormats.Ifc);
            model.ToNwc = formats.Contains(ModelExportFormats.Nwc);
            model.ToIfc = formats.Contains(ModelExportFormats.Ifc);
            project.Models.Add(model);
        }
        project.SelectedModel = project.Models.FirstOrDefault();
        return project;
    }
}
