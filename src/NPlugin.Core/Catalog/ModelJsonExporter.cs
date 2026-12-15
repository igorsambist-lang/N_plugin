using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace NPlugin.Core.Catalog;

public sealed class ModelJsonExportDocument
{
    [JsonPropertyName("schema_version")]
    public string SchemaVersion { get; set; } = "1.0";

    [JsonPropertyName("project_id")]
    public string ProjectId { get; set; } = "";

    [JsonPropertyName("display_name")]
    public string DisplayName { get; set; } = "";

    [JsonPropertyName("model_guid")]
    public string ModelGuid { get; set; } = "";

    [JsonPropertyName("revit_version")]
    public string RevitVersion { get; set; } = "";

    [JsonPropertyName("export_preset")]
    public CatalogExportPreset ExportPreset { get; set; } = new CatalogExportPreset();

    [JsonPropertyName("parameters")]
    public Dictionary<string, string> Parameters { get; set; } = new Dictionary<string, string>();

    [JsonPropertyName("exported_at")]
    public string ExportedAt { get; set; } = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
}

public static class ModelJsonExporter
{
    public static ModelJsonExportDocument Build(
        string projectId,
        ExportPreset preset,
        ModelParameterSnapshot model,
        bool includeParameters,
        IEnumerable<string> parameterNames = null)
    {
        var displayName = ProjectDisplayNameService.Resolve(preset, model);
        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (includeParameters && model.Parameters != null)
        {
            var filter = parameterNames?.Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
            foreach (var pair in model.Parameters)
            {
                if (filter != null && filter.Count > 0 && !filter.Contains(pair.Key, StringComparer.OrdinalIgnoreCase))
                    continue;
                parameters[pair.Key] = SanitizeValue(pair.Value);
            }
        }

        return new ModelJsonExportDocument
        {
            ProjectId = projectId,
            DisplayName = displayName,
            ModelGuid = model.ModelGuid,
            RevitVersion = model.RevitVersion,
            ExportPreset = new CatalogExportPreset
            {
                Id = preset.Id,
                Version = preset.Version,
                NameTemplate = preset.NameTemplate,
            },
            Parameters = parameters,
        };
    }

    private static string SanitizeValue(string value)
    {
        if (string.IsNullOrEmpty(value))
            return "";

        var normalized = value.Replace('/', '\\');
        var colonIdx = normalized.IndexOf(":\\", StringComparison.Ordinal);
        if (colonIdx >= 0)
            return "<path>";
        if (normalized.StartsWith("\\\\", StringComparison.Ordinal))
            return "<path>";
        return value;
    }
}
