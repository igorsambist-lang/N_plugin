using System;
using System.IO;

namespace NPlugin.Core;

/// <summary>Конфигурация десктоп-апдейтера.</summary>
public class UpdaterConfig
{
    /// <summary>Базовый URL сервера обновлений (без слэша в конце).</summary>
    public const string DefaultServerUrl = NPlugin.Core.Manager.GitHubReleaseService.RepoUrl + "/releases/latest/download";
    public string ServerUrl { get; set; } = DefaultServerUrl;

    public bool AutoCheck { get; set; } = true;

    /// <summary>Интервал автопроверки, минуты.</summary>
    public int CheckIntervalMinutes { get; set; } = 60;

    public static UpdaterConfig Load(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var config = Json.Deserialize<UpdaterConfig>(File.ReadAllText(path)) ?? new UpdaterConfig();
                if (string.IsNullOrWhiteSpace(config.ServerUrl) || string.Equals(config.ServerUrl.TrimEnd('/'), "https://example.com/nplugin", StringComparison.OrdinalIgnoreCase))
                    config.ServerUrl = DefaultServerUrl;
                return config;
            }
        }
        catch (Exception)
        {
            // повреждённый конфиг — пересоздаём
        }

        return new UpdaterConfig();
    }

    public void Save(string path)
    {
        File.WriteAllText(path, Json.Serialize(this));
    }
}
