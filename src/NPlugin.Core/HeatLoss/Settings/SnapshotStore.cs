using System.Collections.Generic;
using System.IO;
using NPlugin.Core.HeatLoss.Domain;

namespace NPlugin.Core.HeatLoss.Settings;

/// <summary>
/// Сохранение/загрузка последнего результата расчёта («Сохранить и закрыть» — расчёт восстанавливается при повторном открытии).
/// </summary>
public static class SnapshotStore
{
    public static string DefaultPath => Path.Combine(Paths.BaseDir, "profiles", "lastresult.json");

    public static void Save(AnalysisSnapshot snapshot, string path = null)
    {
        path = path ?? DefaultPath;
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        File.WriteAllText(path, Json.Serialize(snapshot));
    }

    /// <summary>Загружает сохранённый снапшот; при отсутствии/повреждении — null.</summary>
    public static AnalysisSnapshot Load(string path = null)
    {
        path = path ?? DefaultPath;
        try
        {
            if (!File.Exists(path))
                return null;
            return Json.Deserialize<AnalysisSnapshot>(File.ReadAllText(path));
        }
        catch
        {
            return null;
        }
    }
}
