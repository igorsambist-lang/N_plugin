using System;
using System.IO;
using System.Linq;
using NPlugin.Core.Exporting;

namespace NPlugin.Core.Remote;

/// <summary>
/// Локальный каталог разрешённых шаблонов, моделей и форматов.
/// Удалённое задание может ссылаться только на опубликованные ID и версию шаблона;
/// пути к файлам и папке вывода определяются исключительно локальной конфигурацией.
/// </summary>
public sealed class RemoteCatalogStore
{
    private readonly string _catalogPath;

    public static RemoteCatalogStore Default { get; } = new RemoteCatalogStore(
        Path.Combine(Paths.BaseDir, "remote", "catalog.json"));

    public RemoteCatalogStore(string catalogPath)
    {
        _catalogPath = catalogPath;
    }

    public RemoteCatalog Load()
    {
        try
        {
            if (!File.Exists(_catalogPath))
                return new RemoteCatalog();
            return Json.Deserialize<RemoteCatalog>(File.ReadAllText(_catalogPath)) ?? new RemoteCatalog();
        }
        catch (Exception ex)
        {
            Log.Warn("Cannot read remote catalog: " + ex.Message);
            return new RemoteCatalog();
        }
    }

    public void Save(RemoteCatalog catalog)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_catalogPath));
        var temp = _catalogPath + ".tmp";
        File.WriteAllText(temp, Json.Serialize(catalog ?? new RemoteCatalog()));
        if (File.Exists(_catalogPath))
            File.Delete(_catalogPath);
        File.Move(temp, _catalogPath);
    }

    public ExportJobRequest BuildJobRequest(RemoteExportJobRequest remote, ExportJobSource source = ExportJobSource.Remote)
    {
        if (remote == null)
            throw new ArgumentNullException(nameof(remote));

        var catalog = Load();
        var template = catalog.Templates.FirstOrDefault(t => t.TemplateId == remote.TemplateId);
        if (template == null)
            throw new RemoteApiException(ExportErrorCode.UnauthorizedModel, "Шаблон не опубликован на этом ПК: " + remote.TemplateId);

        if (remote.TemplateVersion != template.TemplateVersion)
        {
            throw new RemoteApiException(ExportErrorCode.TemplateVersionMismatch,
                $"Версия шаблона устарела: запрошена {remote.TemplateVersion}, актуальная {template.TemplateVersion}.");
        }

        var modelIds = remote.ModelIds ?? template.AllowedModelIds;
        if (modelIds.Count == 0)
            throw new RemoteApiException(ExportErrorCode.UnauthorizedModel, "В задании не выбраны модели.");

        var formats = remote.Formats != null && remote.Formats.Count > 0
            ? remote.Formats
            : template.AllowedFormats;

        var models = modelIds.Select(id =>
        {
            if (!template.AllowedModelIds.Contains(id, StringComparer.OrdinalIgnoreCase))
                throw new RemoteApiException(ExportErrorCode.UnauthorizedModel, "Модель не разрешена в шаблоне: " + id);
            var descriptor = catalog.Models.FirstOrDefault(m => m.ModelId == id);
            if (descriptor == null || string.IsNullOrWhiteSpace(descriptor.Path))
                throw new RemoteApiException(ExportErrorCode.UnauthorizedModel, "Модель не найдена в локальном каталоге: " + id);

            return new ExportJobModel
            {
                ModelId = descriptor.ModelId,
                Path = descriptor.Path,
                OutputName = Path.GetFileNameWithoutExtension(descriptor.Path),
                Formats = formats.ToList(),
            };
        }).ToList();

        foreach (var format in formats)
        {
            if (!template.AllowedFormats.Contains(format, StringComparer.OrdinalIgnoreCase))
                throw new RemoteApiException(ExportErrorCode.InvalidFormat, "Формат не разрешён в шаблоне: " + format);
        }

        return new ExportJobRequest
        {
            JobId = remote.JobId,
            TemplateId = template.TemplateId,
            TemplateVersion = template.TemplateVersion,
            Source = source,
            OutputDir = template.OutputDir,
            Models = models,
        };
    }
}
