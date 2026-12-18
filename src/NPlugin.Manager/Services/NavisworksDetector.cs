using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace NPlugin.Manager.Services;

public sealed class NavisworksInstallation
{
    public string Version { get; set; } = "";
    public string InstallPath { get; set; } = "";
    public string RoamerPath { get; set; } = "";
    public string Build { get; set; } = "";
    public string Bitness { get; set; } = "";
    public string Product { get; set; } = "Manage";
    public bool CanRunClashDetective => Product == "Manage";
    public string LicenseState { get; set; } = "Проверяется при запуске";
    public bool AdapterAvailable { get; set; }
    public string AdapterPath { get; set; } = "";
    public string DisplayName => $"Navisworks Manage {Version} · {Bitness} · {Build}";

    public override string ToString() => DisplayName;
}

public sealed class NavisworksDetector
{
    public List<NavisworksInstallation> DetectManage()
    {
        var result = new List<NavisworksInstallation>();
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        foreach (var year in new[] { "2022", "2023", "2024", "2025", "2026" })
        {
            var directory = Path.Combine(programFiles, "Autodesk", "Navisworks Manage " + year);
            var roamer = Path.Combine(directory, "Roamer.exe");
            if (!File.Exists(roamer)) continue;
            var runner = FindRunner(year);
            result.Add(new NavisworksInstallation
            {
                Version = year,
                InstallPath = directory,
                RoamerPath = roamer,
                Build = FileVersionInfo.GetVersionInfo(roamer).ProductVersion ?? "",
                Bitness = ReadBitness(roamer),
                AdapterAvailable = File.Exists(runner),
                AdapterPath = runner ?? "",
            });
        }
        return result;
    }

    public static bool HasExporterPackage(string revitVersion)
    {
        if (string.IsNullOrWhiteSpace(revitVersion)) return false;
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Autodesk", "Navisworks Exporters " + revitVersion);
        return Directory.Exists(directory);
    }

    public static string FindRunner(string year)
    {
        var configured = Environment.GetEnvironmentVariable("NPLUGIN_NAVISWORKS_RUNNER");
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return configured;
        var candidates = new List<string>
        {
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "navisworks", year, "NPlugin.Navisworks.Runner.exe"),
            Path.Combine(NPlugin.Core.Paths.ManagerDir, "navisworks", year, "NPlugin.Navisworks.Runner.exe"),
            Path.Combine(NPlugin.Core.Paths.BaseDir, "navisworks", year, "NPlugin.Navisworks.Runner.exe"),
        };
        var directory = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (directory != null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "NPlugin.sln")))
            {
                candidates.Add(Path.Combine(directory.FullName, "src", "NPlugin.Navisworks.Runner", "bin", "Debug", "net48", "NPlugin.Navisworks.Runner.exe"));
                candidates.Add(Path.Combine(directory.FullName, "src", "NPlugin.Navisworks.Runner", "bin", "Release", "net48", "NPlugin.Navisworks.Runner.exe"));
                break;
            }
            directory = directory.Parent;
        }
        return candidates.FirstOrDefault(File.Exists);
    }

    private static string ReadBitness(string path)
    {
        try
        {
            using (var stream = File.OpenRead(path))
            using (var reader = new BinaryReader(stream))
            {
                stream.Position = 0x3c;
                var offset = reader.ReadInt32();
                stream.Position = offset + 4;
                var machine = reader.ReadUInt16();
                if (machine == 0x8664) return "x64";
                if (machine == 0xaa64) return "ARM64";
                if (machine == 0x14c) return "x86";
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return "неизвестно";
    }
}
