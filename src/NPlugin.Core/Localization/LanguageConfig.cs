using System;
using System.IO;

namespace NPlugin.Core.Localization;

public sealed class LanguageConfig
{
    /// <summary>"auto" — язык Revit; иначе код ru/en/es/fr/ar.</summary>
    public string Language { get; set; } = "auto";

    public static LanguageConfig Load(string path)
    {
        try
        {
            if (File.Exists(path))
                return Json.Deserialize<LanguageConfig>(File.ReadAllText(path)) ?? new LanguageConfig();
        }
        catch (Exception)
        {
            // повреждённый конфиг — используем язык Revit
        }

        return new LanguageConfig();
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, Json.Serialize(this));
    }
}
