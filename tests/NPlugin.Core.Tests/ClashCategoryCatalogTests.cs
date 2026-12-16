using System;
using System.IO;
using System.Linq;
using NPlugin.Core.Coordination;
using Xunit;

namespace NPlugin.Core.Tests;

public class ClashCategoryCatalogTests
{
    [Fact]
    public void DefaultCatalog_HasStableIdsAndSeparateInsulationGroups()
    {
        var catalog = DefaultClashCatalog.Create();

        Assert.Equal(catalog.Groups.Count, catalog.Groups.Select(group => group.GroupId).Distinct().Count());
        Assert.Contains(catalog.Groups, group => group.GroupId == "ОВ.pipe-insulation" && group.RevitCategories.Contains("OST_PipeInsulations"));
        Assert.Contains(catalog.Groups, group => group.GroupId == "ОВ.duct-insulation" && group.RevitCategories.Contains("OST_DuctInsulations"));
        Assert.DoesNotContain(catalog.Groups.SelectMany(group => group.RevitCategories), category => category == "OST_Busway" || category == "OST_WallOpening");
    }

    [Fact]
    public void CatalogStore_ProjectOverrideAndRestore()
    {
        var root = Path.Combine(Path.GetTempPath(), "NPluginCatalogTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var store = new ClashCatalogStore(Path.Combine(root, "global.json"));
            var project = Path.Combine(root, "project.json");
            var custom = DefaultClashCatalog.Create();
            custom.Version = 2;
            custom.Groups[0].DisplayName = "Проектное название";
            store.SaveProject(project, custom);

            Assert.Equal(2, store.Load(project).Version);
            Assert.Equal(1, store.Load().Version);
            Assert.Equal(1, store.Restore().Version);
        }
        finally { Directory.Delete(root, true); }
    }
}
