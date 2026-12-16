using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NPlugin.Core;
using NPlugin.Core.Exporting;
using NPlugin.UI.ViewModels;

namespace NPlugin.UI.Services;

public sealed class ModelExportTemplateStore
{
    private readonly string _path;
    public static ModelExportTemplateStore Default { get; } = new ModelExportTemplateStore(Paths.ModelExportTemplatesPath);
    public ModelExportTemplateStore(string path) { _path = path ?? throw new ArgumentNullException(nameof(path)); }

    public ModelExportSettings Load()
    {
        if (!File.Exists(_path)) return new ModelExportSettings();
        var settings = Json.Deserialize<ModelExportSettings>(File.ReadAllText(_path)) ?? new ModelExportSettings();
        if (settings.Projects == null) settings.Projects = new List<ModelExportProjectSettings>();
        return settings;
    }

    public void Save(ModelExportSettings settings)
    {
        if (settings?.Projects == null) throw new InvalidDataException("Список объектов пуст.");
        Directory.CreateDirectory(Path.GetDirectoryName(_path));
        var temporary = _path + ".tmp";
        File.WriteAllText(temporary, Json.Serialize(settings));
        if (File.Exists(_path)) File.Replace(temporary, _path, null);
        else File.Move(temporary, _path);
    }

    public void Merge(ModelExportSettings imported)
    {
        var settings = Load();
        foreach (var project in imported?.Projects ?? new List<ModelExportProjectSettings>())
        {
            if (string.IsNullOrWhiteSpace(project.Id)) project.Id = Guid.NewGuid().ToString("N");
            var index = settings.Projects.FindIndex(item => item.Id == project.Id);
            if (index >= 0) settings.Projects[index] = project;
            else settings.Projects.Add(project);
        }
        Save(settings);
    }

    public bool Remove(string projectId)
    {
        var settings = Load();
        var removed = settings.Projects.RemoveAll(project => project.Id == projectId) > 0;
        if (removed) Save(settings);
        return removed;
    }

    public static ModelExportSettings ReadImport(string path)
    {
        var json = File.ReadAllText(path);
        if (FutureExportTemplateReader.IsFutureFile(json)) return FutureModelExportImporter.Read(path);
        var settings = Json.Deserialize<ModelExportSettings>(json);
        if (settings?.Projects == null) throw new InvalidDataException("JSON не является шаблоном N Plugin или Future BIM.");
        return settings;
    }
}
