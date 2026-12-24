using System;
using System.IO;

namespace NPlugin.Core.HeatLoss.Settings;

/// <summary>Загрузка/сохранение профиля модуля теплопотерь (JSON в профиле пользователя).</summary>
public static class ProfileStore
{
    public static string DefaultPath => Path.Combine(Paths.BaseDir, "profiles", "heatloss.json");

    /// <summary>Загружает профиль; при отсутствии/повреждении файла — профиль по умолчанию.</summary>
    public static HeatLossProfile Load(string path = null)
    {
        path = path ?? DefaultPath;
        try
        {
            if (!File.Exists(path))
                return new HeatLossProfile();

            var profile = Json.Deserialize<HeatLossProfile>(File.ReadAllText(path));
            if (profile == null)
                return new HeatLossProfile();

            Migrate(profile);
            return profile;
        }
        catch (Exception ex)
        {
            Log.Warn("Не удалось загрузить профиль теплопотерь, используются настройки по умолчанию: " + ex.Message);
            return new HeatLossProfile();
        }
    }

    public static void Save(HeatLossProfile profile, string path = null)
    {
        path = path ?? DefaultPath;
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        File.WriteAllText(path, Json.Serialize(profile));
    }

    private static void Migrate(HeatLossProfile profile)
    {
        // v3: устойчивые связи Room–Space и экземпляр выбранной связи АР.
        profile.SpaceBindings = profile.SpaceBindings ?? new System.Collections.Generic.List<Domain.SpaceBindingRecord>();
        profile.GroundInputs = profile.GroundInputs ?? new System.Collections.Generic.List<Domain.GroundConstructionInput>();
        profile.TypeThermal = profile.TypeThermal ?? new System.Collections.Generic.Dictionary<string, TypeThermalProps>();
        if (profile.Version < HeatLossProfile.CurrentVersion)
            profile.Version = HeatLossProfile.CurrentVersion;
    }
}
