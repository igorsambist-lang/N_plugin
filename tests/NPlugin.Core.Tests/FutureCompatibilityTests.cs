using System;
using System.IO;
using System.Linq;
using NPlugin.Core.Exporting;
using Xunit;

namespace NPlugin.Core.Tests;

public class FutureCompatibilityTests
{
    [Fact]
    public void FutureReader_ReadsProjectsModelsViewsAndOptionsWithoutCredentialsField()
    {
        var path = Path.Combine(Path.GetTempPath(), "Future_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, "{\"UserData\":\"ignored\",\"ExportDatas\":[{\"Name\":\"P01\",\"JobId\":\"job1\",\"Version\":2024,\"ToRvt\":true,\"ToNwc\":true,\"ExportNwcOptions\":{\"DivideFileIntoLevels\":true,\"FindMissingMaterials\":true,\"ExportLinks\":false,\"Coordinates\":1},\"Models\":[{\"IsExport\":true,\"Path\":\"RSN://server/folder/model.rvt\",\"SaveNwcFolder\":\"//server/output\",\"Views\":[{\"ViewName\":\"Navisworks\",\"NwcFileName\":\"model_shared\",\"Export\":true}]}],\"TimeSettings\":{\"DelayExport\":false}}]}");

            var file = FutureExportTemplateReader.Read(path);
            var project = file.ExportDatas.Single();

            Assert.Equal("P01", project.Name);
            Assert.Equal(2024, project.Version);
            Assert.True(project.ExportNwcOptions.DivideFileIntoLevels);
            Assert.Equal("RSN://server/folder/model.rvt", project.Models.Single().Path);
            Assert.Equal("model_shared", project.Models.Single().Views.Single().NwcFileName);
            Assert.DoesNotContain("UserData", Json.Serialize(file));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public void RevitServerContents_ReadsStringAndObjectFolders()
    {
        const string json = "{\"Path\":\"folder\",\"Folders\":[\"A\",{\"Name\":\"B\"}],\"Models\":[{\"Name\":\"model.rvt\",\"ModelSize\":123}]}";

        var content = RevitServerContentReader.Read(json);

        Assert.Equal(new[] { "A", "B" }, content.Folders);
        Assert.Equal("model.rvt", content.Models.Single().Name);
        Assert.Equal(123, content.Models.Single().ModelSize);
    }
}
