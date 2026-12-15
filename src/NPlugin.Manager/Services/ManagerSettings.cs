using System;
using System.IO;
using System.Text.Json;
using NPlugin.Core;

namespace NPlugin.Manager.Services;

/// <summary>Настройки менеджера: по умолчанию автозапуск включён при первом запуске.</summary>
public sealed class ManagerSettings
{
    public bool AutostartPreferenceSaved { get; set; }
    public string ApiBaseUrl { get; set; } = "";

    public static string SettingsPath => Path.Combine(Paths.BaseDir, "manager-settings.json");

    public static ManagerSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                return JsonSerializer.Deserialize<ManagerSettings>(File.ReadAllText(SettingsPath))
                       ?? new ManagerSettings();
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Cannot read manager settings: " + ex.Message);
        }

        return new ManagerSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Paths.BaseDir);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            Log.Warn("Cannot save manager settings: " + ex.Message);
        }
    }
}
