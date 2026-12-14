using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;
using NPlugin.Core.Manager;
using NPlugin.Core.Updates;
using Xunit;

namespace NPlugin.Core.Tests;

public class PluginDeploymentTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "nplugin_mgr_tests_" + Guid.NewGuid().ToString("N"));
    private string AddinsRoot => Path.Combine(_root, "Addins");
    private string PluginRoot => Path.Combine(_root, "plugin");
    private string SourceDir => Path.Combine(_root, "source");

    public PluginDeploymentTests()
    {
        Directory.CreateDirectory(SourceDir);
        File.WriteAllText(Path.Combine(SourceDir, "NPlugin.dll"), "fake-dll-payload");
        File.WriteAllText(Path.Combine(SourceDir, "NPlugin.Core.dll"), "fake-core-payload");
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public void Detect_БезМанифеста_ПлагинНеУстановлен()
    {
        var status = RevitVersionDetector.Detect("2024", AddinsRoot, PluginRoot);

        Assert.Equal("2024", status.Year);
        Assert.False(status.IsPluginDeployed);
        Assert.Equal(PluginInstallState.NotInstalled, status.State);
    }

    [Fact]
    public void InstallFromDirectory_СоздаетМанифестИФайлы_СтатусАктивен()
    {
        PluginDeploymentService.InstallFromDirectory("2024", SourceDir, AddinsRoot, PluginRoot);

        var status = RevitVersionDetector.Detect("2024", AddinsRoot, PluginRoot);
        Assert.True(status.IsPluginDeployed);
        Assert.Equal(PluginInstallState.Active, status.State);
        Assert.True(File.Exists(Path.Combine(PluginRoot, "2024", "NPlugin.dll")));
        Assert.True(File.Exists(Path.Combine(PluginRoot, "2024", "NPlugin.Core.dll")));

        var manifestPath = Path.Combine(AddinsRoot, "2024", "NPlugin.addin");
        Assert.True(File.Exists(manifestPath));
        var doc = XDocument.Load(manifestPath);
        Assert.Equal(PluginDeploymentService.AddInId, doc.Descendants("AddInId").Single().Value);
        Assert.Equal(Path.Combine(PluginRoot, "2024", "NPlugin.dll"), doc.Descendants("Assembly").Single().Value);
        Assert.Equal("NPlugin.Application.NPluginApp", doc.Descendants("FullClassName").Single().Value);
    }

    [Fact]
    public void SetEnabled_ОтключениеИВключение_ПереключаетМанифестИСохраняетФайлы()
    {
        PluginDeploymentService.InstallFromDirectory("2025", SourceDir, AddinsRoot, PluginRoot);
        var addinPath = Path.Combine(AddinsRoot, "2025", "NPlugin.addin");

        PluginDeploymentService.SetEnabled("2025", false, AddinsRoot, PluginRoot);
        Assert.False(File.Exists(addinPath));
        Assert.True(File.Exists(addinPath + ".off"));
        Assert.Equal(PluginInstallState.Disabled, RevitVersionDetector.Detect("2025", AddinsRoot, PluginRoot).State);

        PluginDeploymentService.SetEnabled("2025", true, AddinsRoot, PluginRoot);
        Assert.True(File.Exists(addinPath));
        Assert.False(File.Exists(addinPath + ".off"));
        Assert.Equal(PluginInstallState.Active, RevitVersionDetector.Detect("2025", AddinsRoot, PluginRoot).State);
        Assert.True(File.Exists(Path.Combine(PluginRoot, "2025", "NPlugin.dll")));
    }

    [Fact]
    public void InstallFromZip_СВернымХешем_УстанавливаетИСохраняетОтключенноеСостояние()
    {
        var zipPath = CreatePackageZip();
        var sha = ManifestClient.Sha256File(zipPath);

        PluginDeploymentService.InstallFromZip("2024", zipPath, sha, AddinsRoot, PluginRoot);
        PluginDeploymentService.SetEnabled("2024", false, AddinsRoot, PluginRoot);

        File.WriteAllText(Path.Combine(SourceDir, "NPlugin.dll"), "updated-dll-payload");
        var zipPath2 = CreatePackageZip();
        PluginDeploymentService.InstallFromZip("2024", zipPath2, ManifestClient.Sha256File(zipPath2), AddinsRoot, PluginRoot);

        var status = RevitVersionDetector.Detect("2024", AddinsRoot, PluginRoot);
        Assert.Equal(PluginInstallState.Disabled, status.State);
        Assert.Equal("updated-dll-payload", File.ReadAllText(Path.Combine(PluginRoot, "2024", "NPlugin.dll")));
    }

    [Fact]
    public void InstallFromZip_СНевернымХешем_ОтклоняетПакет()
    {
        var zipPath = CreatePackageZip();

        Assert.Throws<InvalidDataException>(() =>
            PluginDeploymentService.InstallFromZip("2024", zipPath, new string('0', 64), AddinsRoot, PluginRoot));
        Assert.False(File.Exists(Path.Combine(PluginRoot, "2024", "NPlugin.dll")));
    }

    [Fact]
    public void Uninstall_УдаляетМанифестИПриФлагеФайлыПлагина()
    {
        PluginDeploymentService.InstallFromDirectory("2023", SourceDir, AddinsRoot, PluginRoot);
        PluginDeploymentService.Uninstall("2023", removePayload: false, addinsRoot: AddinsRoot, pluginRoot: PluginRoot);

        Assert.Equal(PluginInstallState.NotInstalled, RevitVersionDetector.Detect("2023", AddinsRoot, PluginRoot).State);
        Assert.True(File.Exists(Path.Combine(PluginRoot, "2023", "NPlugin.dll")));

        PluginDeploymentService.Uninstall("2023", removePayload: true, addinsRoot: AddinsRoot, pluginRoot: PluginRoot);
        Assert.False(Directory.Exists(Path.Combine(PluginRoot, "2023")));
    }

    [Theory]
    [InlineData("A&B")]
    [InlineData("Проект")]
    public void WriteAddinManifest_RoundTripsAssemblyPath(string folder)
    {
        var pluginRoot = Path.Combine(_root, folder);
        PluginDeploymentService.WriteAddinManifest("2024", AddinsRoot, pluginRoot);

        var doc = XDocument.Load(Paths.AddinManifestPath("2024", AddinsRoot));
        Assert.Equal(Path.Combine(pluginRoot, "2024", "NPlugin.dll"), doc.Descendants("Assembly").Single().Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void InstallFromDirectory_RollsBackWhenManifestCannotBeWritten(bool existing)
    {
        var targetDir = Paths.PluginDirFor("2024", PluginRoot);
        var manifestPath = Paths.AddinManifestPath("2024", AddinsRoot);
        if (existing)
        {
            Directory.CreateDirectory(targetDir);
            File.WriteAllText(Path.Combine(targetDir, "NPlugin.dll"), "previous-version");
        }

        // A directory at the manifest path causes the publish step to fail after swapping the payload.
        Directory.CreateDirectory(manifestPath);
        var error = Record.Exception(() =>
            PluginDeploymentService.InstallFromDirectory("2024", SourceDir, AddinsRoot, PluginRoot));
        Assert.True(error is IOException || error is UnauthorizedAccessException, error?.ToString());

        if (existing)
            Assert.Equal("previous-version", File.ReadAllText(Path.Combine(targetDir, "NPlugin.dll")));
        else
            Assert.False(Directory.Exists(targetDir));

        Assert.False(File.Exists(Path.Combine(targetDir, "NPlugin.Core.dll")));
        Assert.DoesNotContain(Directory.GetDirectories(PluginRoot),
            directory => Path.GetFileName(directory).StartsWith("2024.", StringComparison.Ordinal));
    }

    private string CreatePackageZip()
    {
        var zipPath = Path.Combine(_root, "NPlugin-0.14.1-revit2024.zip");
        if (File.Exists(zipPath))
            File.Delete(zipPath);
        ZipFile.CreateFromDirectory(SourceDir, zipPath);
        return zipPath;
    }
}
