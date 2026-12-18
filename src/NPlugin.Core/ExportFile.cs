using System;
using System.IO;

namespace NPlugin.Core;

/// <summary>Publishes an export only after the exporter has successfully produced the expected file.</summary>
public static class ExportFile
{
    public static void Write(string directory, string name, string extension, Func<string, bool> export, string failureMessage)
    {
        var stage = Path.Combine(Path.GetTempPath(), "np-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        Directory.CreateDirectory(stage);
        string publication = null;
        try
        {
            var fileName = name + extension;
            var stagedFile = Path.Combine(stage, fileName);
            if (!export(stage) || !File.Exists(stagedFile))
                throw new InvalidOperationException(failureMessage + " " + stagedFile);

            var target = Path.Combine(directory, fileName);
            publication = Path.Combine(directory, ".np-" + Guid.NewGuid().ToString("N") + ".tmp");
            File.Copy(stagedFile, publication);
            if (File.Exists(target))
                File.Replace(publication, target, null);
            else
                File.Move(publication, target);
        }
        finally
        {
            if (publication != null)
            {
                try { File.Delete(publication); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            try { Directory.Delete(stage, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
