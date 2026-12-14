using System;
using System.IO;
using System.IO.Compression;
using System.Xml.Linq;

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

        var targetDir = Path.GetFullPath(Paths.PluginDirFor(revitVersion, pluginRoot));
        Directory.CreateDirectory(Path.GetDirectoryName(targetDir));
        using (File.Open(targetDir + ".install.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            var writeManifest = RevitVersionDetector.Detect(revitVersion, addinsRoot, pluginRoot).State != PluginInstallState.Disabled;
            if (string.Equals(Path.GetFullPath(sourceDir).TrimEnd(Path.DirectorySeparatorChar), targetDir,
                    StringComparison.OrdinalIgnoreCase))
            {
                if (writeManifest)
                    WriteAddinManifest(revitVersion, addinsRoot, pluginRoot);
                return;
            }

            var suffix = Guid.NewGuid().ToString("N");
            var staged = targetDir + ".stage-" + suffix;
            var backup = targetDir + ".backup-" + suffix;
            var backedUp = false;
            var activated = false;
            try
            {
                CopyDirectory(sourceDir, staged);
                if (Directory.Exists(targetDir))
                {
                    Directory.Move(targetDir, backup);
                    backedUp = true;
                }
                Directory.Move(staged, targetDir);
                activated = true;

                if (writeManifest)
                    WriteAddinManifest(revitVersion, addinsRoot, pluginRoot);
            }
            catch (Exception installError)
            {
                try
                {
                    if (activated)
                        Directory.Move(targetDir, staged);
                    if (backedUp)
                        Directory.Move(backup, targetDir);
                }
                catch (Exception rollbackError)
                {
                    throw new AggregateException("Plugin installation and rollback failed. Backup path: " + backup,
                        installError, rollbackError);
                }
                throw;
            }
            finally
            {
                TryDeleteDirectory(staged);
            }
            TryDeleteDirectory(backup);
        }
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        foreach (var dir in Directory.GetDirectories(source))
            CopyDirectory(dir, Path.Combine(destination, Path.GetFileName(dir)));
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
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
            TryDeleteDirectory(stageDir);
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
        var manifest = new XDocument(new XElement("RevitAddIns",
            new XElement("AddIn", new XAttribute("Type", "Application"),
                new XElement("Name", "N Plugin"),
                new XElement("Assembly", assemblyPath),
                new XElement("AddInId", AddInId),
                new XElement("FullClassName", "NPlugin.Application.NPluginApp"),
                new XElement("VendorId", "NPLG"),
                new XElement("VendorDescription", "N Plugin"))));

        var staged = manifestPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            manifest.Save(staged);
            if (File.Exists(manifestPath))
                File.Replace(staged, manifestPath, null);
            else
                File.Move(staged, manifestPath);
        }
        finally
        {
            try { File.Delete(staged); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
