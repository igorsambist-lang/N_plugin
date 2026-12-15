using System;
using System.Collections.Generic;
using System.Linq;

namespace NPlugin.Core.Catalog;

public sealed class ExportPreset
{
    public string Id { get; set; } = "default";
    public int Version { get; set; } = 1;
    public string NameTemplate { get; set; } = "{Организация}_{Проект}_{Стадия}_{Модель}";
}

public sealed class ModelParameterSnapshot
{
    public string ModelGuid { get; set; } = "";
    public string ModelFileName { get; set; } = "";
    public string RevitVersion { get; set; } = "";
    public Dictionary<string, string> Parameters { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Единый источник вычисления display_name проекта из export_preset.name_template
/// и параметров модели. Используется локальным экспортом, удалёнными заданиями и каталогом.
/// </summary>
public static class ProjectDisplayNameService
{
    public static string Resolve(ExportPreset preset, ModelParameterSnapshot model)
    {
        if (model == null)
            throw new ArgumentNullException(nameof(model));

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (model.Parameters != null)
        {
            foreach (var pair in model.Parameters)
                values[pair.Key] = pair.Value ?? "";
        }

        if (!string.IsNullOrWhiteSpace(model.ModelFileName))
            values["Модель"] = System.IO.Path.GetFileNameWithoutExtension(model.ModelFileName);

        var template = preset?.NameTemplate;
        return FileNameTemplate.Render(template, values);
    }
}
