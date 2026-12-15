using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace NPlugin.Core.Catalog;

public static class JobRequestValidator
{
    private static readonly HashSet<string> AllowedJobFields = new HashSet<string>(StringComparer.Ordinal)
    {
        "job_id", "idempotency_key", "device_id", "catalog_revision", "project_id",
        "model_guid", "template_id", "template_version", "arguments", "retry_of", "expires_at",
    };

    public static bool Validate(
        string requestJson,
        SharedCatalogManifest catalog,
        out ValidatedJob job,
        out ErrorEnvelope error)
    {
        job = null;
        error = null;

        if (catalog == null)
        {
            error = ErrorEnvelope.Of(JobErrorCodes.ValidationFailed, "Каталог устройства не инициализирован.");
            return false;
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(requestJson ?? "");
        }
        catch (JsonException ex)
        {
            error = ErrorEnvelope.Of(JobErrorCodes.ValidationFailed, "Некорректный JSON задания: " + ex.Message);
            return false;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = ErrorEnvelope.Of(JobErrorCodes.ValidationFailed, "Задание должно быть JSON-объектом.");
                return false;
            }

            foreach (var prop in root.EnumerateObject())
            {
                if (!AllowedJobFields.Contains(prop.Name))
                {
                    error = ErrorEnvelope.Of(JobErrorCodes.ValidationFailed,
                        "Поле не разрешено в задании: " + prop.Name);
                    return false;
                }
            }

            var deviceId = GetString(root, "device_id");
            if (!string.Equals(deviceId, catalog.DeviceId, StringComparison.Ordinal))
            {
                error = ErrorEnvelope.Of(JobErrorCodes.DeviceMismatch, "device_id не соответствует привязанному устройству.");
                return false;
            }

            var revision = GetInt64(root, "catalog_revision");
            if (revision != catalog.Revision)
            {
                error = ErrorEnvelope.Of(JobErrorCodes.CatalogRevisionMismatch,
                    $"Устаревшая revision каталога: {revision}, актуальная {catalog.Revision}.", retryable: true);
                return false;
            }

            var templateId = GetString(root, "template_id");
            var templateVersion = (int)GetInt64(root, "template_version");
            var definition = JobTemplateRegistry.Find(templateId, templateVersion);
            if (definition == null || !definition.Descriptor.Enabled)
            {
                error = ErrorEnvelope.Of(JobErrorCodes.UnknownTemplate, "Неизвестный или отключённый тип задания: " + templateId);
                return false;
            }

            var projectId = GetString(root, "project_id");
            var modelGuid = GetString(root, "model_guid");
            var project = catalog.Projects.FirstOrDefault(p => p.Id == projectId);
            if (project == null)
            {
                error = ErrorEnvelope.Of(JobErrorCodes.ProjectNotFound, "Проект не найден в каталоге: " + projectId);
                return false;
            }

            if (!string.Equals(project.ModelGuid, modelGuid, StringComparison.OrdinalIgnoreCase))
            {
                error = ErrorEnvelope.Of(JobErrorCodes.ValidationFailed, "model_guid не совпадает с проектом каталога.");
                return false;
            }

            var arguments = root.TryGetProperty("arguments", out var argsEl) ? argsEl : default;
            if (arguments.ValueKind == JsonValueKind.Undefined)
                arguments = JsonDocument.Parse("{}").RootElement;

            var schemaError = ValidateAgainstSchema(arguments, definition.Descriptor.ArgumentsSchema, "arguments");
            if (schemaError != null)
            {
                error = ErrorEnvelope.Of(JobErrorCodes.ValidationFailed, schemaError);
                return false;
            }

            job = new ValidatedJob
            {
                JobId = GetString(root, "job_id"),
                IdempotencyKey = GetString(root, "idempotency_key"),
                DeviceId = deviceId,
                CatalogRevision = revision,
                ProjectId = projectId,
                ModelGuid = modelGuid,
                TemplateId = templateId,
                TemplateVersion = templateVersion,
                ArgumentsJson = arguments.GetRawText(),
                RetryOf = GetString(root, "retry_of"),
            };

            if (string.IsNullOrWhiteSpace(job.JobId))
            {
                error = ErrorEnvelope.Of(JobErrorCodes.ValidationFailed, "Поле job_id обязательно.");
                job = null;
                return false;
            }

            return true;
        }
    }

    public static string ValidateAgainstSchema(JsonElement value, JsonElement schema, string path)
    {
        if (schema.ValueKind != JsonValueKind.Object)
            return null;

        if (schema.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String)
        {
            var expected = typeEl.GetString();
            if (!MatchesType(value, expected))
                return $"{path}: ожидался тип {expected}.";
        }

        if (schema.TryGetProperty("enum", out var enumEl) && enumEl.ValueKind == JsonValueKind.Array)
        {
            var raw = value.GetRawText();
            if (!enumEl.EnumerateArray().Any(e => e.GetRawText() == raw))
                return $"{path}: значение не входит в допустимый список.";
        }

        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                if (schema.TryGetProperty("required", out var reqEl) && reqEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var req in reqEl.EnumerateArray())
                    {
                        var reqName = req.GetString();
                        if (!value.TryGetProperty(reqName, out _))
                            return $"{path}.{reqName}: обязательное поле отсутствует.";
                    }
                }

                var allowAdditional = !schema.TryGetProperty("additionalProperties", out var addEl) ||
                                      addEl.ValueKind != JsonValueKind.False;
                foreach (var prop in value.EnumerateObject())
                {
                    if (schema.TryGetProperty("properties", out var propsEl) &&
                        propsEl.ValueKind == JsonValueKind.Object &&
                        propsEl.TryGetProperty(prop.Name, out var propSchema))
                    {
                        var nested = ValidateAgainstSchema(prop.Value, propSchema, path + "." + prop.Name);
                        if (nested != null)
                            return nested;
                    }
                    else if (!allowAdditional)
                    {
                        return $"{path}.{prop.Name}: дополнительное поле не разрешено.";
                    }
                    else if (LooksLikePath(prop.Value))
                    {
                        return $"{path}.{prop.Name}: пути и команды не допускаются.";
                    }
                }
                break;

            case JsonValueKind.Array:
                var items = value.EnumerateArray().ToList();
                if (schema.TryGetProperty("minItems", out var minEl) && items.Count < minEl.GetInt32())
                    return $"{path}: минимум элементов {minEl.GetInt32()}.";
                if (schema.TryGetProperty("maxItems", out var maxEl) && items.Count > maxEl.GetInt32())
                    return $"{path}: максимум элементов {maxEl.GetInt32()}.";
                if (schema.TryGetProperty("items", out var itemSchema))
                {
                    for (var i = 0; i < items.Count; i++)
                    {
                        var nested = ValidateAgainstSchema(items[i], itemSchema, $"{path}[{i}]");
                        if (nested != null)
                            return nested;
                    }
                }
                break;

            case JsonValueKind.String:
                var text = value.GetString() ?? "";
                if (schema.TryGetProperty("maxLength", out var lenEl) && text.Length > lenEl.GetInt32())
                    return $"{path}: превышена максимальная длина {lenEl.GetInt32()}.";
                if (LooksLikePath(value))
                    return $"{path}: пути и исполняемые файлы не допускаются.";
                break;

            case JsonValueKind.Number:
                if (schema.TryGetProperty("minimum", out var minNum) && value.GetDouble() < minNum.GetDouble())
                    return $"{path}: значение меньше минимального.";
                if (schema.TryGetProperty("maximum", out var maxNum) && value.GetDouble() > maxNum.GetDouble())
                    return $"{path}: значение больше максимального.";
                break;
        }

        return null;
    }

    private static bool MatchesType(JsonElement value, string expected)
    {
        switch (expected)
        {
            case "object": return value.ValueKind == JsonValueKind.Object;
            case "array": return value.ValueKind == JsonValueKind.Array;
            case "string": return value.ValueKind == JsonValueKind.String;
            case "boolean": return value.ValueKind == JsonValueKind.True || value.ValueKind == JsonValueKind.False;
            case "integer": return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _);
            case "number": return value.ValueKind == JsonValueKind.Number;
            default: return true;
        }
    }

    private static bool LooksLikePath(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String)
            return false;
        var s = value.GetString() ?? "";
        return s.IndexOf(":\\", StringComparison.Ordinal) >= 0 ||
               s.IndexOf("\\\\", StringComparison.Ordinal) >= 0 ||
               s.IndexOf("../", StringComparison.Ordinal) >= 0 ||
               s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
               s.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) ||
               s.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) ||
               s.EndsWith(".rvt", StringComparison.OrdinalIgnoreCase);
    }

    private static string GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String ? prop.GetString() ?? "" : "";

    private static long GetInt64(JsonElement element, string name) =>
        element.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt64(out var v) ? v : 0;
}
