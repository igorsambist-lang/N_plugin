using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace NPlugin.Core.Manager;

public enum PluginInstallState
{
    NotInstalled,
    Active,
    Disabled
}

public sealed class RevitVersionStatus
{
    public string Year { get; set; }
    public string InstallPath { get; set; }
    public bool IsRevitInstalled { get; set; }
    public bool IsPluginDeployed { get; set; }
    public PluginInstallState State { get; set; }
}

/// <summary>Обнаруживает установленные на ПК версии Revit и состояние плагина для каждой из них.</summary>
public static class RevitVersionDetector
{
    public static readonly string[] SupportedYears = { "2022", "2023", "2024", "2025", "2026" };

    public static List<RevitVersionStatus> DetectAll(string addinsRoot = null, string pluginRoot = null)
    {
        var result = new List<RevitVersionStatus>();
        foreach (var year in SupportedYears)
            result.Add(Detect(year, addinsRoot, pluginRoot));
        return result;
    }

    public static RevitVersionStatus Detect(string year, string addinsRoot = null, string pluginRoot = null)
    {
        var installPath = FindRevitInstallPath(year);
        var addinPath = Paths.AddinManifestPath(year, addinsRoot);
        var disabledPath = addinPath + ".off";
        var deployed = File.Exists(Path.Combine(Paths.PluginDirFor(year, pluginRoot), "NPlugin.dll"));

        var state = PluginInstallState.NotInstalled;
        if (File.Exists(addinPath))
            state = PluginInstallState.Active;
        else if (File.Exists(disabledPath))
            state = PluginInstallState.Disabled;

        return new RevitVersionStatus
        {
            Year = year,
            InstallPath = installPath,
            IsRevitInstalled = installPath != null || Directory.Exists(Path.GetDirectoryName(addinPath)),
            IsPluginDeployed = deployed || state != PluginInstallState.NotInstalled,
            State = state,
        };
    }

    public static string FindRevitInstallPath(string year)
    {
        var candidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Autodesk", "Revit " + year),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Autodesk", "Revit " + year),
        };

        foreach (var dir in candidates)
        {
            if (File.Exists(Path.Combine(dir, "Revit.exe")) || File.Exists(Path.Combine(dir, "RevitAPI.dll")))
                return dir;
        }

        return null;
    }

    public static bool IsRevitRunning()
    {
        try
        {
            return System.Diagnostics.Process.GetProcessesByName("Revit").Any(p => !p.HasExited);
        }
        catch
        {
            return false;
        }
    }
}
