using System;
using System.Linq;
using NPlugin.Core;
using NPlugin.Core.Documentation;
using Xunit;

namespace NPlugin.Core.Tests;

public sealed class SmartDimensionSettingsTests
{
    [Theory]
    [InlineData(49.999, false)]
    [InlineData(50, true)]
    [InlineData(50.001, true)]
    [InlineData(5000, true)]
    [InlineData(5000.001, false)]
    public void DefaultDistanceIsInclusive(double distance, bool allowed)
    {
        var settings = SmartDimensionSettings.CreateDefault();
        Assert.Equal(allowed, settings.AcceptDistance(distance, settings.Categories.First()));
    }

    [Fact]
    public void CategoryCanOverrideThresholdAndRadius()
    {
        var settings = SmartDimensionSettings.CreateDefault();
        var rule = settings.Categories.First();
        rule.MinimumDistanceMm = 100;
        rule.SearchRadiusMm = 1000;
        Assert.False(settings.AcceptDistance(50, rule));
        Assert.True(settings.AcceptDistance(100, rule));
        Assert.False(settings.AcceptDistance(1001, rule));
        settings.EnableMinimumDistance = false;
        Assert.True(settings.AcceptDistance(30, rule));
        Assert.False(settings.AcceptDistance(0, rule));
    }

    [Fact]
    public void SettingsPersistNativeReferenceChoices()
    {
        var settings = SmartDimensionSettings.CreateDefault();
        settings.WallAnchor = WallAnchor.FarFace;
        Assert.False(settings.StrictDenseText);
        settings.StrictDenseText = true;
        var rule = settings.Categories.First();
        rule.Anchor = DimensionAnchor.NearEdge;
        rule.MinimumDistanceMm = 65;
        var restored = Json.Deserialize<SmartDimensionSettings>(Json.Serialize(settings));
        restored.Validate();
        Assert.Equal(WallAnchor.FarFace, restored.WallAnchor);
        Assert.True(restored.StrictDenseText);
        Assert.Equal(DimensionAnchor.NearEdge, restored.Categories[0].Anchor);
        Assert.Equal(65, restored.Categories[0].MinimumDistanceMm);
        Assert.False(restored.Categories.Single(category => category.Category == DimensionTargetKind.Fitting).Enabled);
        Assert.Equal(2, restored.Categories.Single(category => category.Category == DimensionTargetKind.Equipment).Directions);
    }

    [Fact]
    public void InvalidSettingsCannotBeExecuted()
    {
        var settings = SmartDimensionSettings.CreateDefault();
        settings.MinimumDistanceMm = -1;
        Assert.Throws<ArgumentOutOfRangeException>(settings.Validate);
        settings.MinimumDistanceMm = 50;
        settings.Categories[0].Directions = 3;
        Assert.Throws<ArgumentOutOfRangeException>(settings.Validate);
    }
}
