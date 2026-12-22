using NPlugin.Core;
using Xunit;

namespace NPlugin.Core.Tests;

public class VersioningTests
{
    [Theory]
    [InlineData("1.2.3", "1.2.3")]
    [InlineData("v1.2.3.4", "1.2.3.4")]
    [InlineData("V2.0", "2.0")]
    [InlineData(" 1.2 ", "1.2")]
    public void TryParse_ВалидныеВерсии(string input, string expected)
    {
        Assert.True(Versioning.TryParse(input, out var version));
        Assert.Equal(new System.Version(expected), version);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("1.2.3.4.5")]
    public void TryParse_НевалидныеВерсии(string input)
    {
        Assert.False(Versioning.TryParse(input, out _));
    }

    [Theory]
    [InlineData("2.0", "1.9", 1)]
    [InlineData("1.0.0", "1.0.0", 0)]
    [InlineData("1.2", "1.10", -1)]
    [InlineData("bad", "1.0", -1)]
    [InlineData("1.0", "bad", 1)]
    [InlineData(null, null, 0)]
    public void Compare_УчитываетПорядокИНевалидность(string a, string b, int expectedSign)
    {
        Assert.Equal(expectedSign, System.Math.Sign(Versioning.Compare(a, b)));
    }

    [Theory]
    [InlineData("1.2.1", "1.2.0", true)]
    [InlineData("1.2.0", "1.2.0", false)]
    [InlineData("1.1.9", "1.2.0", false)]
    [InlineData("1.0.0", null, true)]
    public void IsNewer_СервернаяНовееЛокальной(string server, string local, bool expected)
    {
        Assert.Equal(expected, Versioning.IsNewer(server, local));
    }

    [Fact]
    public void LocalVersion_КруговаяЗаписьЧтение()
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "nplugin_localversion_" + System.Guid.NewGuid().ToString("N") + ".json");
        try
        {
            LocalVersion.Write(path, "3.4.5");
            Assert.Equal("3.4.5", LocalVersion.Read(path));
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }

    [Fact]
    public void LocalVersion_ОтсутствующийФайл_ВозвращаетNull()
    {
        Assert.Null(LocalVersion.Read(System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "nplugin_missing_" + System.Guid.NewGuid().ToString("N") + ".json")));
    }
    [Theory]
    [InlineData("1.0.0.0", "0.18.15", "0.18.15")]
    [InlineData("0.18.16.0", "0.18.15", "0.18.16")]
    [InlineData("1.0.0.0", null, null)]
    [InlineData("1.0.0.0", "invalid", null)]
    public void DisplayVersion_UsesLoadedBuildOrLegacyInstallation(string assembly, string installed, string expected)
    {
        Assert.Equal(expected, Versioning.DisplayVersion(new System.Version(assembly), installed));
    }
    [Theory]
    [InlineData("https://example.com/nplugin", UpdaterConfig.DefaultServerUrl)]
    [InlineData("https://example.com/nplugin/", UpdaterConfig.DefaultServerUrl)]
    [InlineData("https://updates.example.org/custom", "https://updates.example.org/custom")]
    public void UpdaterConfig_MigratesLegacyDefaultAndPreservesCustomServer(string input, string expected)
    {
        var path = System.IO.Path.GetTempFileName();
        try
        {
            new UpdaterConfig { ServerUrl = input }.Save(path);
            Assert.Equal(expected, UpdaterConfig.Load(path).ServerUrl);
        }
        finally { System.IO.File.Delete(path); }
    }
}
