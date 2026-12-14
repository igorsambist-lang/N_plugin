using System;
using System.IO;

namespace NPlugin.Core;

public enum PluginSection
{
    General,
    Model,
    Calculations
}

public sealed class RibbonSectionConfig
{
    public string Section { get; set; } = nameof(PluginSection.Model);

    public static PluginSection ParseSection(string value)
    {
        return Enum.TryParse<PluginSection>(value, true, out var section) ? section : PluginSection.Model;
    }

    public static RibbonSectionConfig Load(string path)
    {
        try
        {
            if (File.Exists(path))
                return Json.Deserialize<RibbonSectionConfig>(File.ReadAllText(path)) ?? new RibbonSectionConfig();
        }
        catch (Exception)
        {
            // повреждённый конфиг — раздел по умолчанию
        }

        return new RibbonSectionConfig();
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, Json.Serialize(this));
    }
}
