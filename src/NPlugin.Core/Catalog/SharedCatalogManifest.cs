using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NPlugin.Core.Catalog;

public sealed class CatalogExportPreset
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("version")]
    public int Version { get; set; } = 1;

    [JsonPropertyName("name_template")]
    public string NameTemplate { get; set; } = "";
}

public sealed class CatalogProject
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("display_name")]
    public string DisplayName { get; set; } = "";

    [JsonPropertyName("model_guid")]
    public string ModelGuid { get; set; } = "";

    [JsonPropertyName("revit_version")]
    public string RevitVersion { get; set; } = "";

    [JsonPropertyName("export_preset")]
    public CatalogExportPreset ExportPreset { get; set; } = new CatalogExportPreset();
}

public sealed class CatalogJobTemplate
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("version")]
    public int Version { get; set; } = 1;

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("description")]
    public string Description { get; set; } = "";

    [JsonPropertyName("arguments_schema")]
    public JsonElement ArgumentsSchema { get; set; }

    [JsonPropertyName("timeout_seconds")]
    public int TimeoutSeconds { get; set; } = 600;

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;
}

public sealed class SharedCatalogManifest
{
    [JsonPropertyName("schema_version")]
    public string SchemaVersion { get; set; } = "1.0";

    [JsonPropertyName("device_id")]
    public string DeviceId { get; set; } = "";

    [JsonPropertyName("revision")]
    public long Revision { get; set; } = 1;

    [JsonPropertyName("exported_at")]
    public string ExportedAt { get; set; } = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");

    [JsonPropertyName("plugin_version")]
    public string PluginVersion { get; set; } = "";

    [JsonPropertyName("plugin_build_hash")]
    public string PluginBuildHash { get; set; } = "";

    [JsonPropertyName("projects")]
    public List<CatalogProject> Projects { get; set; } = new List<CatalogProject>();

    [JsonPropertyName("job_templates")]
    public List<CatalogJobTemplate> JobTemplates { get; set; } = new List<CatalogJobTemplate>();

    public SharedCatalogManifest NextRevision(long serverRevision = 0)
    {
        return new SharedCatalogManifest
        {
            SchemaVersion = SchemaVersion,
            DeviceId = DeviceId,
            Revision = Math.Max(Revision, serverRevision) + 1,
            ExportedAt = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
            PluginVersion = PluginVersion,
            PluginBuildHash = PluginBuildHash,
            Projects = Projects.ToList(),
            JobTemplates = JobTemplates.ToList(),
        };
    }
}
