using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NPlugin.Core;
using NPlugin.Core.Coordination;
using NPlugin.Core.Exporting;
using NPlugin.Core.Remote;
using NPlugin.UI.ViewModels;
using NPlugin.UI.Services;

namespace NPlugin.Manager.Services;

public sealed class ExportTemplateDescriptor
{
    public string Id { get; set; } = "";
    public int Version { get; set; } = 1;
    public string Name { get; set; } = "";
    public string RevitVersion { get; set; } = "";
    public string OutputDir { get; set; } = "";
    public List<CoordinationModel> Models { get; set; } = new List<CoordinationModel>();
    public ModelExportProjectSettings LocalProject { get; set; }
    public override string ToString() => Name + " · v" + Version;
}

public sealed class DesktopExportTemplateProvider
{
    private readonly RemoteCatalogStore _catalogStore;
    private readonly ModelExportTemplateStore _templateStore;

    public DesktopExportTemplateProvider(RemoteCatalogStore catalogStore = null, ModelExportTemplateStore templateStore = null)
    {
        _catalogStore = catalogStore ?? RemoteCatalogStore.Default;
        _templateStore = templateStore ?? ModelExportTemplateStore.Default;
    }

    public List<ExportTemplateDescriptor> GetTemplates()
    {
        var result = new List<ExportTemplateDescriptor>();
        var catalog = _catalogStore.Load();
        foreach (var template in catalog.Templates.Where(template => template.AllowedFormats.Contains(ModelExportFormats.Nwc)))
        {
            var models = catalog.Models.Where(model => template.AllowedModelIds.Contains(model.ModelId)).Select(model => new CoordinationModel
            {
                ModelId = model.ModelId,
                RepresentationId = model.ModelId,
                DisplayName = string.IsNullOrWhiteSpace(model.DisplayName) ? Path.GetFileNameWithoutExtension(model.Path) : model.DisplayName,
                SourcePath = model.Path,
                RevitVersion = template.RevitVersion,
                SectionCode = SectionFromName(string.IsNullOrWhiteSpace(model.DisplayName) ? Path.GetFileNameWithoutExtension(model.Path) : model.DisplayName),
            }).ToList();
            result.Add(new ExportTemplateDescriptor
            {
                Id = template.TemplateId,
                Version = template.TemplateVersion,
                Name = template.Name,
                RevitVersion = template.RevitVersion,
                OutputDir = template.OutputDir,
                Models = models,
            });
        }

        var localProjects = _templateStore.Load().Projects.Concat(LoadScheduledProjects())
            .GroupBy(project => project.Id, StringComparer.OrdinalIgnoreCase).Select(group => group.First());
        foreach (var project in localProjects)
        {
            if (result.Any(template => template.Id == project.Id)) continue;
            var descriptor = new ExportTemplateDescriptor
            {
                Id = project.Id,
                Version = Math.Max(1, project.TemplateVersion),
                Name = project.Name,
                RevitVersion = project.RevitVersion,
                OutputDir = project.OutputDir,
                LocalProject = project,
            };
            foreach (var model in project.Models ?? new List<ModelExportModelSettings>())
            {
                var views = model.Views == null || model.Views.Count == 0
                    ? new List<ModelExportViewSettings> { new ModelExportViewSettings() }
                    : model.Views;
                foreach (var view in views)
                {
                    var modelId = ModelIdentity.HashPath(model.Path);
                    var representation = modelId + ":" + (view.OutputName ?? view.ViewName ?? "default");
                    descriptor.Models.Add(new CoordinationModel
                    {
                        ModelId = modelId,
                        RepresentationId = representation,
                        DisplayName = Path.GetFileNameWithoutExtension(model.Path),
                        ExportOutputName = string.IsNullOrWhiteSpace(view.OutputName) ? model.OutputName : view.OutputName,
                        NwcPath = string.Equals(Path.GetExtension(model.Path), ".nwc", StringComparison.OrdinalIgnoreCase) ? model.Path : "",
                        SourcePath = model.Path,
                        ViewName = view.ViewName ?? "",
                        ViewId = view.ViewName ?? "",
                        RevitVersion = project.RevitVersion,
                        SectionCode = SectionFromName(string.IsNullOrWhiteSpace(model.OutputName)
                            ? Path.GetFileNameWithoutExtension(model.Path) : model.OutputName),
                    });
                }
            }
            result.Add(descriptor);
        }
        return result;
    }

    public ExportJobRequest BuildRequest(CoordinationTask task, string runId, string outputDirectory, string ownerToken)
    {
        var template = GetTemplates().FirstOrDefault(item => item.Id == task.ExportTemplateId && item.Version == task.ExportTemplateVersion);
        if (template == null) throw new InvalidDataException("Шаблон экспорта не найден или изменилась версия.");
        var selected = task.Models.Where(model => model.Selected).ToList();
        var selectedModelIds = new HashSet<string>(selected.Select(model => model.ModelId), StringComparer.OrdinalIgnoreCase);
        ExportJobRequest request;
        if (template.LocalProject != null)
        {
            var project = template.LocalProject;
            request = new ExportJobRequest
            {
                JobId = runId + ":export",
                TemplateId = template.Id,
                TemplateVersion = template.Version,
                Source = ExportJobSource.Loopback,
                OutputDir = outputDirectory,
                Preset = new NPlugin.Core.Catalog.ExportPreset { Id = project.PresetId, Version = project.PresetVersion, NameTemplate = project.NameTemplate },
                Models = (project.Models ?? new List<ModelExportModelSettings>()).Where(model => selectedModelIds.Contains(ModelIdentity.HashPath(model.Path)))
                    .Select(model => new ExportJobModel
                    {
                        ModelId = ModelIdentity.HashPath(model.Path),
                        Path = model.Path,
                        OutputName = model.OutputName,
                        Formats = new List<string> { ModelExportFormats.Nwc },
                        Options = model.ExportOverrides?.Clone() ?? project.ExportOptions?.Clone() ?? new ExportOptionsSettings(),
                        Views = (model.Views ?? new List<ModelExportViewSettings>()).Where(view => selected.Any(item => item.ModelId == ModelIdentity.HashPath(model.Path) &&
                            item.RepresentationId.EndsWith(":" + (view.OutputName ?? view.ViewName ?? "default"), StringComparison.Ordinal)))
                            .Select(view => new ExportJobView { ViewName = view.ViewName, OutputName = view.OutputName }).ToList(),
                    }).ToList(),
            };
        }
        else
        {
            request = _catalogStore.BuildJobRequest(new RemoteExportJobRequest
            {
                JobId = runId + ":export",
                TemplateId = template.Id,
                TemplateVersion = template.Version,
                ModelIds = selectedModelIds.ToList(),
                Formats = new List<string> { ModelExportFormats.Nwc },
            }, ExportJobSource.Loopback);
            request.OutputDir = outputDirectory;
            foreach (var model in request.Models) model.Formats = new List<string> { ModelExportFormats.Nwc };
        }
        request.HeavyWorkOwnerToken = ownerToken ?? "";
        return request;
    }

    internal static void RefreshLocalModelNames(CoordinationTask task, ExportTemplateDescriptor template)
    {
        if (template?.LocalProject == null) return;
        foreach (var model in task.Models)
        {
            var source = template.Models.FirstOrDefault(item => item.RepresentationId == model.RepresentationId);
            if (source != null)
            {
                model.DisplayName = source.DisplayName;
                model.ExportOutputName = source.ExportOutputName;
            }
            else if (!string.IsNullOrWhiteSpace(model.SourcePath))
                model.DisplayName = Path.GetFileNameWithoutExtension(model.SourcePath);
        }
        if (task.MatrixMode == MatrixMode.ModelOrSection)
            ClashMatrixGenerator.RefreshModelSideNames(task,
                ClashMatrixGenerator.CreateDefaultRows(task.Models, task.Rows.Any(row => row.IsSectionMerge)));
    }

    private static List<ModelExportProjectSettings> LoadScheduledProjects()
    {
        try
        {
            if (!File.Exists(Paths.ModelExportJobsPath)) return new List<ModelExportProjectSettings>();
            return Json.Deserialize<List<ModelExportProjectSettings>>(File.ReadAllText(Paths.ModelExportJobsPath)) ?? new List<ModelExportProjectSettings>();
        }
        catch (Exception ex)
        {
            Log.Warn("Cannot read export templates for coordination: " + ex.Message);
            return new List<ModelExportProjectSettings>();
        }
    }

    private static readonly HashSet<string> KnownSections = new HashSet<string>(
        DefaultClashCatalog.Create().Groups.SelectMany(group => group.Sections)
            .Where(code => code.Length <= 6 && code.All(char.IsLetterOrDigit)), StringComparer.OrdinalIgnoreCase);

    internal static IReadOnlyList<string> SectionCodes { get; } = KnownSections.OrderBy(code => code).ToList();

    internal static string SectionFromName(string name)
    {
        var parts = System.Text.RegularExpressions.Regex.Split(name ?? "", @"[^\p{L}\p{N}]+");
        var matches = parts.Where(KnownSections.Contains).Select(part => part.ToUpperInvariant()).Distinct().ToList();
        return matches.Count == 1 ? matches[0] : "";
    }
}
