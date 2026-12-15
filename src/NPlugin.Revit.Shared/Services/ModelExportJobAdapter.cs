using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NPlugin.Core.Exporting;
using NPlugin.UI.ViewModels;

namespace NPlugin.Services;

/// <summary>
/// Преобразование существующих шаблонов экспорта (ModelExportProjectSettings) в явный ExportJobRequest.
/// Шаблоны без TemplateVersion считаются версией 1 — обратная совместимость сохраняется.
/// </summary>
public static class ModelExportJobAdapter
{
    public const int CurrentTemplateVersion = 1;

    public static ExportJobRequest FromProject(ModelExportProjectSettings project, ExportJobSource source, string jobId = null)
    {
        if (project == null)
            throw new ArgumentNullException(nameof(project));

        return new ExportJobRequest
        {
            JobId = string.IsNullOrWhiteSpace(jobId) ? Guid.NewGuid().ToString("N") : jobId,
            TemplateId = project.Id ?? "",
            TemplateVersion = project.TemplateVersion > 0 ? project.TemplateVersion : CurrentTemplateVersion,
            Source = source,
            Preset = new NPlugin.Core.Catalog.ExportPreset
            {
                Id = string.IsNullOrWhiteSpace(project.PresetId) ? "default" : project.PresetId,
                Version = project.PresetVersion > 0 ? project.PresetVersion : 1,
                NameTemplate = project.NameTemplate ?? "",
            },
            OutputDir = project.OutputDir ?? "",
            Models = (project.Models ?? new List<ModelExportModelSettings>())
                .Where(m => m != null)
                .Select(m => new ExportJobModel
                {
                    ModelId = ModelIdentity.HashPath(m.Path),
                    Path = m.Path ?? "",
                    OutputName = m.OutputName ?? "",
                    Formats = new List<string> { string.IsNullOrWhiteSpace(m.Format) ? ModelExportFormats.RvtDetached : m.Format },
                    Views = (m.Views ?? new List<ModelExportViewSettings>())
                        .Select(v => new ExportJobView { ViewName = v.ViewName, OutputName = v.OutputName })
                        .ToList(),
                })
                .ToList(),
        };
    }

    public static ModelExportProjectSettings ToProject(ExportJobRequest request, string name = null)
    {
        var firstModel = request.Models?.FirstOrDefault();
        return new ModelExportProjectSettings
        {
            Id = string.IsNullOrWhiteSpace(request.TemplateId) ? Guid.NewGuid().ToString("N") : request.TemplateId,
            TemplateVersion = request.TemplateVersion > 0 ? request.TemplateVersion : CurrentTemplateVersion,
            Name = name ?? "Шаблон " + (request.TemplateId ?? ""),
            OutputDir = request.OutputDir ?? "",
            Models = (request.Models ?? new List<ExportJobModel>())
                .Select(m => new ModelExportModelSettings
                {
                    Path = m.Path,
                    Format = m.Formats?.FirstOrDefault() ?? ModelExportFormats.RvtDetached,
                    OutputName = string.IsNullOrWhiteSpace(m.OutputName)
                        ? Path.GetFileNameWithoutExtension(m.Path)
                        : m.OutputName,
                })
                .ToList(),
        };
    }
}
