using NPlugin.Core.HeatLoss.Domain;
using Xunit;

namespace NPlugin.Core.Tests.HeatLoss;

public class SpatialLevelMatcherTests
{
    private static readonly SpatialLevelOption[] Levels =
    {
        new SpatialLevelOption { Id = "a", Name = "Этаж 1", ElevationM = 0 },
        new SpatialLevelOption { Id = "b", Name = "Чистый пол 1", ElevationM = 0.001 },
        new SpatialLevelOption { Id = "c", Name = "Этаж 2", ElevationM = 3.2 },
    };

    [Fact]
    public void ВыбираетОднозначныйУровеньИлиОдноимённыйНаСовпадающейОтметке()
    {
        Assert.Equal("a", SpatialLevelMatcher.Resolve("Этаж 1", 0, Levels)?.Id);
        Assert.Equal("c", SpatialLevelMatcher.Resolve("Other", 3.202, Levels)?.Id);
        Assert.Null(SpatialLevelMatcher.Resolve("Другой", 0, Levels));
        Assert.Null(SpatialLevelMatcher.Resolve("Этаж 2", 3.4, Levels));
    }

    [Fact]
    public void ПодтверждениеДействуетТолькоДляТехЖеОтметок()
    {
        var mapping = new SpatialLevelMapping { HostLevelId = "c", SourceElevationM = 3.4, HostElevationM = 3.2 };
        Assert.Equal("c", SpatialLevelMatcher.Resolve("АР 2", 3.4, Levels, mapping)?.Id);
        Assert.Null(SpatialLevelMatcher.Resolve("АР 2", 3.5, Levels, mapping));
        mapping.HostElevationM = 3.1;
        Assert.Null(SpatialLevelMatcher.Resolve("АР 2", 3.4, Levels, mapping));
    }
}
