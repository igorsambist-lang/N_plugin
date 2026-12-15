using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace NPlugin.Core.Catalog;

public static class SharedCatalogBuilder
{
    public static SharedCatalogManifest Build(
        string deviceId,
        long revision,
        string pluginVersion,
        string pluginBuildHash,
        IEnumerable<CatalogProject> projects)
    {
        return new SharedCatalogManifest
        {
            SchemaVersion = "1.0",
            DeviceId = deviceId ?? "",
            Revision = Math.Max(1, revision),
            ExportedAt = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
            PluginVersion = pluginVersion ?? "",
            PluginBuildHash = pluginBuildHash ?? "",
            Projects = (projects ?? Enumerable.Empty<CatalogProject>()).ToList(),
            JobTemplates = JobTemplateRegistry.BuildManifestDescriptors(),
        };
    }

    public static bool Validate(SharedCatalogManifest manifest, string expectedDeviceId, out ErrorEnvelope error)
    {
        error = null;
        if (manifest == null)
        {
            error = ErrorEnvelope.Of(JobErrorCodes.ValidationFailed, "Манифест пуст.");
            return false;
        }

        if (manifest.SchemaVersion != "1.0")
        {
            error = ErrorEnvelope.Of(JobErrorCodes.UnsupportedSchemaVersion, "Поддерживается schema_version 1.0.");
            return false;
        }

        if (string.IsNullOrWhiteSpace(manifest.DeviceId) ||
            (!string.IsNullOrEmpty(expectedDeviceId) && manifest.DeviceId != expectedDeviceId))
        {
            error = ErrorEnvelope.Of(JobErrorCodes.DeviceMismatch, "device_id манифеста не совпадает с привязанным устройством.");
            return false;
        }

        if (manifest.Revision < 1)
        {
            error = ErrorEnvelope.Of(JobErrorCodes.ValidationFailed, "revision должен быть >= 1.");
            return false;
        }

        if (manifest.Projects == null || manifest.Projects.GroupBy(p => p.Id).Any(g => g.Count() > 1))
        {
            error = ErrorEnvelope.Of(JobErrorCodes.ValidationFailed, "ID проектов должны быть уникальными.");
            return false;
        }

        foreach (var project in manifest.Projects)
        {
            if (string.IsNullOrWhiteSpace(project.Id) ||
                string.IsNullOrWhiteSpace(project.DisplayName) ||
                string.IsNullOrWhiteSpace(project.ModelGuid) ||
                string.IsNullOrWhiteSpace(project.RevitVersion) ||
                project.ExportPreset == null ||
                string.IsNullOrWhiteSpace(project.ExportPreset.Id) ||
                string.IsNullOrWhiteSpace(project.ExportPreset.NameTemplate))
            {
                error = ErrorEnvelope.Of(JobErrorCodes.ValidationFailed, "Неполные обязательные поля проекта.");
                return false;
            }
        }

        var json = Json.SerializeCompact(manifest);
        foreach (var forbidden in new[] { ":\\\\", ":\\/", "Bearer ", "password", "access_token", "refresh_token", "session_cookie" })
        {
            if (json.IndexOf(forbidden, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                error = ErrorEnvelope.Of(JobErrorCodes.ValidationFailed, "Манифест содержит запрещённые данные (пути или секреты).");
                return false;
            }
        }

        return true;
    }
}
