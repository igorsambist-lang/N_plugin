using System;
using System.Collections.Generic;
using System.IO;
using Autodesk.Revit.DB;
using NPlugin.Core;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Services;

public static class ModelExportPackage
{
    public class Summary
    {
        public int Links { get; set; }
        public int Missing { get; set; }
        public List<string> Files { get; } = new List<string>();
    }

    public static Summary Export(string sourcePath, string outputDir, string outputName)
    {
        if (!File.Exists(sourcePath))
            throw new FileNotFoundException(Loc.Get("Export_PackageLocalOnly"), sourcePath);

        var modelName = FileNameTemplate.Sanitize(string.IsNullOrWhiteSpace(outputName)
            ? Path.GetFileNameWithoutExtension(sourcePath)
            : outputName);
        var packageDir = Path.Combine(outputDir, modelName);
        var linksDir = Path.Combine(packageDir, "_links");
        Directory.CreateDirectory(packageDir);
        Directory.CreateDirectory(linksDir);

        var summary = new Summary();
        var copied = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rootDestination = Path.Combine(packageDir, Path.GetFileName(sourcePath));
        destinations.Add(rootDestination);
        CopyModel(sourcePath, rootDestination, linksDir, copied, destinations, summary);
        return summary;
    }

    private static void CopyModel(string source, string destination, string linksDir,
        IDictionary<string, string> copied, ISet<string> destinations, Summary summary)
    {
        var fullSource = Path.GetFullPath(source);
        if (copied.TryGetValue(fullSource, out var existing))
            return;

        File.Copy(fullSource, destination, true);
        copied[fullSource] = destination;
        summary.Files.Add(destination);
        var data = TransmissionData.ReadTransmissionData(ToModelPath(fullSource));
        if (data == null)
            return;

        using (data)
        {
            foreach (var referenceId in data.GetAllExternalFileReferenceIds())
            {
                try
                {
                    var reference = data.GetLastSavedReferenceData(referenceId) ?? data.GetDesiredReferenceData(referenceId);
                    if (reference == null)
                    {
                        summary.Missing++;
                        continue;
                    }

                    var linkPath = ModelPathUtils.ConvertModelPathToUserVisiblePath(reference.GetAbsolutePath());
                    if (string.IsNullOrWhiteSpace(linkPath) || !File.Exists(linkPath))
                    {
                        summary.Missing++;
                        continue;
                    }

                    var linkSource = Path.GetFullPath(linkPath);
                    if (!copied.TryGetValue(linkSource, out var linkDestination))
                    {
                        linkDestination = UniqueDestination(linksDir, Path.GetFileName(linkSource), destinations);
                        if (reference.ExternalFileReferenceType == ExternalFileReferenceType.RevitLink)
                        {
                            CopyModel(linkSource, linkDestination, linksDir, copied, destinations, summary);
                        }
                        else
                        {
                            File.Copy(linkSource, linkDestination, true);
                            copied[linkSource] = linkDestination;
                            summary.Files.Add(linkDestination);
                        }
                    }

                    var relativePath = RelativePath(Path.GetDirectoryName(destination), linkDestination);
                    data.SetDesiredReferenceData(referenceId, ToModelPath(relativePath), PathType.Relative, true);
                    summary.Links++;
                }
                catch (Exception ex)
                {
                    summary.Missing++;
                    Log.Warn(Loc.Get("Export_CannotCopyLink") + source + ": " + ex.Message);
                }
            }

            data.IsTransmitted = true;
            TransmissionData.WriteTransmissionData(ToModelPath(destination), data);
        }
    }

    private static string UniqueDestination(string directory, string fileName, ISet<string> destinations)
    {
        var name = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        var candidate = Path.Combine(directory, fileName);
        var index = 2;
        while (!destinations.Add(candidate))
            candidate = Path.Combine(directory, name + "_" + index++ + extension);
        return candidate;
    }

    private static string RelativePath(string baseDirectory, string destination)
    {
        var baseUri = new Uri(baseDirectory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar);
        var targetUri = new Uri(destination);
        return Uri.UnescapeDataString(baseUri.MakeRelativeUri(targetUri).OriginalString)
            .Replace('/', Path.DirectorySeparatorChar);
    }

    private static ModelPath ToModelPath(string path)
    {
        return ModelPathUtils.ConvertUserVisiblePathToModelPath(path);
    }
}
