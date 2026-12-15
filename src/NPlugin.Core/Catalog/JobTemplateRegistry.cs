using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace NPlugin.Core.Catalog;

public sealed class JobTemplateDefinition
{
    public CatalogJobTemplate Descriptor { get; set; }
    public string ExecutorKey { get; set; } = "";
}

/// <summary>
/// Закрытый allowlist типов удалённых заданий. Манифест описывает только метаданные;
/// исполняемый код выбирается исключительно по ExecutorKey из этого реестра.
/// </summary>
public static class JobTemplateRegistry
{
    public const string ModelExport = "model.export";
    public const string ModelExportJson = "model.export.json";

    private static readonly List<JobTemplateDefinition> Definitions = new List<JobTemplateDefinition>
    {
        new JobTemplateDefinition
        {
            ExecutorKey = "ModelExportExecutor",
            Descriptor = new CatalogJobTemplate
            {
                Id = ModelExport,
                Version = 1,
                Name = "Экспорт модели",
                Description = "Экспорт модели Revit в выбранные форматы (RVT, NWC, IFC) по пресету проекта.",
                TimeoutSeconds = 1800,
                Enabled = true,
                ArgumentsSchema = ParseSchema(@"{
                  ""type"": ""object"",
                  ""additionalProperties"": false,
                  ""required"": [""formats""],
                  ""properties"": {
                    ""formats"": {
                      ""type"": ""array"",
                      ""minItems"": 1,
                      ""maxItems"": 5,
                      ""items"": { ""type"": ""string"", ""enum"": [""RvtDetached"", ""RvtAudit"", ""RvtPackage"", ""NWC"", ""IFC""] }
                    }
                  }
                }"),
            },
        },
        new JobTemplateDefinition
        {
            ExecutorKey = "ModelExportJsonExecutor",
            Descriptor = new CatalogJobTemplate
            {
                Id = ModelExportJson,
                Version = 1,
                Name = "Экспорт модели в JSON",
                Description = "Выгрузка метаданных и параметров модели Revit в JSON по выбранному пресету.",
                TimeoutSeconds = 900,
                Enabled = true,
                ArgumentsSchema = ParseSchema(@"{
                  ""type"": ""object"",
                  ""additionalProperties"": false,
                  ""properties"": {
                    ""include_parameters"": { ""type"": ""boolean"" },
                    ""parameter_names"": {
                      ""type"": ""array"",
                      ""maxItems"": 100,
                      ""items"": { ""type"": ""string"", ""maxLength"": 120 }
                    }
                  }
                }"),
            },
        },
    };

    public static IReadOnlyList<JobTemplateDefinition> All => Definitions;

    public static JobTemplateDefinition Find(string templateId, int version)
    {
        return Definitions.FirstOrDefault(d => d.Descriptor.Id == templateId && d.Descriptor.Version == version);
    }

    public static List<CatalogJobTemplate> BuildManifestDescriptors() =>
        Definitions.Select(d => CloneDescriptor(d.Descriptor)).ToList();

    private static CatalogJobTemplate CloneDescriptor(CatalogJobTemplate source) => new CatalogJobTemplate
    {
        Id = source.Id,
        Version = source.Version,
        Name = source.Name,
        Description = source.Description,
        ArgumentsSchema = source.ArgumentsSchema.Clone(),
        TimeoutSeconds = source.TimeoutSeconds,
        Enabled = source.Enabled,
    };

    private static JsonElement ParseSchema(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}
