using System;
using System.IO;

namespace NPlugin.Core.Tests;

public class ExportFileTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory();

    [Theory]
    [InlineData(".ifc")]
    [InlineData(".nwc")]
    public void Write_ReplacesPreviousExportAfterSuccess(string extension)
    {
        var target = Path.Combine(_directory.FullName, "Model" + extension);
        File.WriteAllText(target, "old");

        ExportFile.Write(_directory.FullName, "Model", extension, stage =>
        {
            File.WriteAllText(Path.Combine(stage, "Model" + extension), "new");
            return true;
        }, "Export failed");

        Assert.Equal("new", File.ReadAllText(target));
        Assert.Empty(_directory.GetDirectories());
    }

    [Theory]
    [InlineData(".nwc")]
    [InlineData(".ifc")]
    public void Write_UsesShortLocalStageForDeepDestination(string extension)
    {
        var directory = _directory.FullName;
        while (directory.Length < 205)
            directory = Path.Combine(directory, "nested-export-folder");

        ExportFile.Write(directory, "Model", extension, stage =>
        {
            Assert.True(Path.Combine(stage, "Model" + extension).Length < 260);
            Assert.False(stage.StartsWith(directory, StringComparison.OrdinalIgnoreCase));
            File.WriteAllText(Path.Combine(stage, "Model" + extension), "export");
            return true;
        }, "Export failed");

        Assert.Equal("export", File.ReadAllText(Path.Combine(directory, "Model" + extension)));
        Assert.Single(Directory.GetFiles(directory));
    }

    [Theory]
    [InlineData("exception")]
    [InlineData("false")]
    [InlineData("missing")]
    public void Write_KeepsPreviousExportOnFailure(string failure)
    {
        var target = Path.Combine(_directory.FullName, "Model.ifc");
        File.WriteAllText(target, "old");

        Assert.Throws<InvalidOperationException>(() =>
            ExportFile.Write(_directory.FullName, "Model", ".ifc", stage =>
            {
                if (failure != "missing")
                    File.WriteAllText(Path.Combine(stage, "Model.ifc"), "incomplete");
                if (failure == "exception")
                    throw new InvalidOperationException("Exporter failed");
                return failure != "false";
            }, "Export failed"));

        Assert.Equal("old", File.ReadAllText(target));
        Assert.Empty(_directory.GetDirectories());
    }

    public void Dispose() => _directory.Delete(true);
}
