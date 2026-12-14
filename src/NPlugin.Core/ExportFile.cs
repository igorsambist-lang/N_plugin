using System;
using System.IO;

namespace NPlugin.Core;

/// <summary>Publishes an export only after the exporter has successfully produced the expected file.</summary>
public static class ExportFile
{
    public static void Write(string directory, string name, string extension, Func<string, bool> export, string failureMessage)
    {
        var stage = Path.Combine(directory, ".nplugin-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            var fileName = name + extension;
            var stagedFile = Path.Combine(stage, fileName);
            if (!export(stage) || !File.Exists(stagedFile))
                throw new InvalidOperationException(failureMessage);

            var target = Path.Combine(directory, fileName);
            if (File.Exists(target))
                File.Replace(stagedFile, target, null);
            else
                File.Move(stagedFile, target);
        }
        finally
        {
            try { Directory.Delete(stage, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
