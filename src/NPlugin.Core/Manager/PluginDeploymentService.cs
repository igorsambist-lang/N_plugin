using System;
using System.IO;
using System.IO.Compression;

namespace NPlugin.Core.Manager;

/// <summary>
/// Установка, включение, отключение и удаление N Plugin для конкретной версии Revit (per-user, без прав администратора).
/// Отключение переименовывает NPlugin.addin → NPlugin.addin.off, сохраняя файлы для мгновенного включения.
/// </summary>
public static class PluginDeploymentService
{
    public const string AddInId = "3f9c1e52-b7a4-4d2e-9a6c-1e8f3d5b7a20";

    public static void InstallFromDirectory(string revitVersion, string sourceDir, string addinsRoot = null, string pluginRoot = null)
    {
        if (string.IsNullOrWhiteSpace(sourceDir) || !File.Exists(Path.Combine(sourceDir, "NPlugin.dll")))
            throw new InvalidDataException("В источнике установки отсутствует NPlugin.dll: " + sourceDir);

        var targetDir = Paths.PluginDirFor(revitVersion, pluginRoot);
        if (!string.Equals(Path.GetFullPath(sourceDir).TrimEnd('\\'), Path.GetFullPath(targetDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(targetDir);
            foreach (var file in Directory.GetFiles(sourceDir))
            {
                var dest = Path.Combine(targetDir, Path.GetFileName(file));
                File.Copy(file, dest, true);
            }
        }

        if (RevitVersionDetector.Detect(revitVersion, addinsRoot, pluginRoot).State != PluginInstallState.Disabled)
            WriteAddinManifest(revitVersion, addinsRoot, pluginRoot);
    }

    public static void InstallFromZip(string revitVersion, string zipPath, string expectedSha256 = null, string addinsRoot = null, string pluginRoot = null)
    {
        if (!File.Exists(zipPath))
            throw new FileNotFoundException("Пакет плагина не найден: " + zipPath);

        if (!string.IsNullOrEmpty(expectedSha256))
        {
            var actual = Updates.ManifestClient.Sha256File(zipPath);
            if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"SHA256 пакета Revit {revitVersion} не совпал: ожидалось {expectedSha256}, получено {actual}");
        }

        var stageDir = Path.Combine(Path.GetTempPath(), "NPlugin", "manager_stage_" + revitVersion + "_" + Guid.NewGuid().ToString("N"));
        try
        {
            ZipFile.ExtractToDirectory(zipPath, stageDir);
            InstallFromDirectory(revitVersion, stageDir, addinsRoot, pluginRoot);
        }
        finally
        {
            try { if (Directory.Exists(stageDir)) Directory.Delete(stageDir, true); } catch { }
        }
    }

    public static void SetEnabled(string revitVersion, bool enabled, string addinsRoot = null, string pluginRoot = null)
    {
        var addinPath = Paths.AddinManifestPath(revitVersion, addinsRoot);
        var disabledPath = addinPath + ".off";

        if (enabled)
        {
            if (File.Exists(disabledPath) && !File.Exists(addinPath))
            {
                File.Move(disabledPath, addinPath);
                return;
            }

            if (!File.Exists(addinPath))
                WriteAddinManifest(revitVersion, addinsRoot, pluginRoot);
        }
        else
        {
            if (File.Exists(addinPath))
            {
                if (File.Exists(disabledPath))
                    File.Delete(disabledPath);
                File.Move(addinPath, disabledPath);
            }
        }
    }

    public static void Uninstall(string revitVersion, bool removePayload = false, string addinsRoot = null, string pluginRoot = null)
    {
        var addinPath = Paths.AddinManifestPath(revitVersion, addinsRoot);
        if (File.Exists(addinPath))
            File.Delete(addinPath);
        if (File.Exists(addinPath + ".off"))
            File.Delete(addinPath + ".off");

        if (removePayload)
        {
            var dir = Paths.PluginDirFor(revitVersion, pluginRoot);
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
    }

    public static void WriteAddinManifest(string revitVersion, string addinsRoot = null, string pluginRoot = null)
    {
        var manifestPath = Paths.AddinManifestPath(revitVersion, addinsRoot);
        Directory.CreateDirectory(Path.GetDirectoryName(manifestPath));
        var assemblyPath = Path.Combine(Paths.PluginDirFor(revitVersion, pluginRoot), "NPlugin.dll");
        File.WriteAllText(manifestPath,
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
            "<RevitAddIns>\n" +
            "  <AddIn Type=\"Application\">\n" +
            "    <Name>N Plugin</Name>\n" +
            $"    <Assembly>{assemblyPath}</Assembly>\n" +
            $"    <AddInId>{AddInId}</AddInId>\n" +
            "    <FullClassName>NPlugin.Application.NPluginApp</FullClassName>\n" +
            "    <VendorId>NPLG</VendorId>\n" +
            "    <VendorDescription>N Plugin</VendorDescription>\n" +
            "  </AddIn>\n" +
            "</RevitAddIns>\n");
    }
}
