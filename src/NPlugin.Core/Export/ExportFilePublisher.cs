using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace NPlugin.Core.Export;

public static class ExportFilePublisher
{
    // Keep the export isolated until Revit has actually produced a non-empty file.
    // Never overwrite or delete files that existed before this export.
    public static string Publish(string targetPath, Func<string, string> export)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(targetPath));
        var baseName = Path.GetFileName(targetPath);
        Directory.CreateDirectory(directory);
        var name = baseName;
        for (var index = 2; Directory.EnumerateFileSystemEntries(directory)
            .Any(path => Path.GetFileName(path).Equals(name, StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileName(path).StartsWith(name + ".", StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileName(path).StartsWith(name + "-", StringComparison.OrdinalIgnoreCase)); index++)
            name = baseName + "_" + index;

        var staging = Path.Combine(directory, ".npl_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        var moved = new List<string>();
        try
        {
            var primary = export(Path.Combine(staging, name));
            if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(primary)), staging, StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(primary) || new FileInfo(primary).Length == 0)
                throw new IOException("Revit не создал непустой файл: " + Path.GetFileName(primary));
            var files = Directory.GetFileSystemEntries(staging);
            foreach (var source in files)
            {
                var target = Path.Combine(directory, Path.GetFileName(source));
                if (File.Exists(target) || Directory.Exists(target))
                    throw new IOException("Файл уже существует: " + target);
            }
            foreach (var source in files)
            {
                var target = Path.Combine(directory, Path.GetFileName(source));
                if (Directory.Exists(source)) Directory.Move(source, target);
                else File.Move(source, target);
                moved.Add(target);
            }
            return Path.Combine(directory, Path.GetFileName(primary));
        }
        catch
        {
            // Roll back only entries published by this invocation.
            foreach (var path in moved)
            {
                try
                {
                    if (Directory.Exists(path)) Directory.Move(path, Path.Combine(staging, Path.GetFileName(path)));
                    else File.Move(path, Path.Combine(staging, Path.GetFileName(path)));
                }
                catch (Exception ex) { NPlugin.Core.Log.Warn("Не удалось отменить публикацию: " + ex.Message); }
            }
            throw;
        }
        finally
        {
            try { Directory.Delete(staging, true); }
            catch (Exception ex) { NPlugin.Core.Log.Warn("Не удалось удалить временную папку: " + ex.Message); }
        }
    }
}
