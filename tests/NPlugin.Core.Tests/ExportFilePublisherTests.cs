using System;
using System.IO;
using NPlugin.Core.Export;
using Xunit;

namespace NPlugin.Core.Tests;

public class ExportFilePublisherTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "NPluginPrint_" + Guid.NewGuid().ToString("N"));

    public ExportFilePublisherTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void DuplicateNamePreservesPreviousFileAndPublishesNewFile()
    {
        var previous = Path.Combine(_root, "sheet.pdf");
        File.WriteAllText(previous, "previous");
        var result = ExportFilePublisher.Publish(Path.Combine(_root, "sheet"), staged =>
        {
            var file = staged + ".pdf";
            File.WriteAllText(file, "new");
            return file;
        });
        Assert.Equal("previous", File.ReadAllText(previous));
        Assert.Equal("sheet_2.pdf", Path.GetFileName(result));
        Assert.Equal("new", File.ReadAllText(result));
        Assert.Empty(Directory.GetDirectories(_root));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingOrEmptyFileFailsWithoutReplacingPreviousFile(bool createEmpty)
    {
        var previous = Path.Combine(_root, "sheet.pdf");
        File.WriteAllText(previous, "previous");
        Assert.Throws<IOException>(() => ExportFilePublisher.Publish(Path.Combine(_root, "sheet"), staged =>
        {
            var file = staged + ".pdf";
            if (createEmpty) File.WriteAllBytes(file, Array.Empty<byte>());
            return file;
        }));
        Assert.Equal("previous", File.ReadAllText(previous));
        Assert.Single(Directory.GetFiles(_root));
        Assert.Empty(Directory.GetDirectories(_root));
    }

    [Fact]
    public void DependentFilesArePublishedTogether()
    {
        var result = ExportFilePublisher.Publish(Path.Combine(_root, "sheet"), staged =>
        {
            File.WriteAllText(staged + ".dwg", "drawing");
            File.WriteAllText(staged + "-xref.dwg", "reference");
            return staged + ".dwg";
        });
        Assert.True(File.Exists(result));
        Assert.True(File.Exists(Path.Combine(_root, "sheet-xref.dwg")));
        Assert.Empty(Directory.GetDirectories(_root));
    }
}
