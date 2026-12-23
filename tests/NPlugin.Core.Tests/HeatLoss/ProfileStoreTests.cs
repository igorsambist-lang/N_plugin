using System;
using System.IO;
using System.Linq;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Rules;
using NPlugin.Core.HeatLoss.Settings;
using Xunit;

namespace NPlugin.Core.Tests.HeatLoss;

public class ProfileStoreTests : IDisposable
{
    private readonly string _path;

    public ProfileStoreTests()
    {
        _path = Path.Combine(Path.GetTempPath(), "nplugin_profile_tests_" + Guid.NewGuid().ToString("N") + ".json");
    }

    public void Dispose()
    {
        try
        {
            File.Delete(_path);
        }
        catch
        {
            // временные файлы не критичны
        }
    }

    [Fact]
    public void Load_ОтсутствующийФайл_ПрофильПоУмолчанию()
    {
        var profile = ProfileStore.Load(_path);

        Assert.Equal(5.0, profile.DeltaThreshold);
        Assert.Equal(DimensionMode.BySpace, profile.Dimensions);
        Assert.True(profile.Journal.AutoOpen);
        Assert.False(profile.SpacesBound);
    }

    [Fact]
    public void Load_ПовреждённыйФайл_ПрофильПоУмолчанию()
    {
        File.WriteAllText(_path, "not-json{{");

        var profile = ProfileStore.Load(_path);

        Assert.Equal(5.0, profile.DeltaThreshold);
    }

    [Fact]
    public void SaveLoad_КруговаяСохраняетНастройки()
    {
        var profile = new HeatLossProfile
        {
            DeltaThreshold = 7.0,
            Dimensions = DimensionMode.AxisToSimilar,
            North = NorthMode.ProjectNorth,
            GroundEdition = Sp50Edition.Old,
            GroundLevelOffset = -1.5,
            SpacesBound = true,
            ModelPath = "C:\\models\\ar.rvt",
        };
        profile.ModelLinkInstanceId = "link-unique-id";
        profile.SpaceBindings.Add(new SpaceBindingRecord
        {
            RoomKey = "room-key",
            SpaceKey = "space-key",
            RoomId = "room-id",
            SpaceId = "space-id",
            IsManual = true,
            ConfirmedBy = "engineer",
        });
        profile.Mapping.TemperatureParam = "Custom_Temp";
        profile.Sectors.SetBase(15.0);
        profile.ConstructionTypes.Add(new ConstructionTypeDef { Code = "НС2", Name = "Стены (наружные)", Kind = ConstructionKind.Wall, Approved = false });

        ProfileStore.Save(profile, _path);
        var loaded = ProfileStore.Load(_path);

        Assert.Equal(7.0, loaded.DeltaThreshold);
        Assert.Equal(DimensionMode.AxisToSimilar, loaded.Dimensions);
        Assert.Equal(NorthMode.ProjectNorth, loaded.North);
        Assert.Equal(Sp50Edition.Old, loaded.GroundEdition);
        Assert.Equal(-1.5, loaded.GroundLevelOffset);
        Assert.True(loaded.SpacesBound);
        Assert.Equal("C:\\models\\ar.rvt", loaded.ModelPath);
        Assert.Equal("link-unique-id", loaded.ModelLinkInstanceId);
        Assert.Equal("space-id", loaded.SpaceBindings.Single().SpaceId);
        Assert.True(loaded.SpaceBindings.Single().IsManual);
        Assert.Equal("engineer", loaded.SpaceBindings.Single().ConfirmedBy);
        Assert.Equal("Custom_Temp", loaded.Mapping.TemperatureParam);
        Assert.Equal(15.0, loaded.Sectors.BaseAzimuth, 6);
        Assert.Equal(37.5, loaded.Sectors.Sectors[1].Start, 6);
        Assert.Contains(loaded.ConstructionTypes, t => t.Code == "НС2" && !t.Approved);
    }

    [Fact]
    public void ЭталонныйПеречень_18ТиповСЗонамиГрунта()
    {
        var defaults = ConstructionTypeCatalog.Defaults();

        Assert.Equal(18, defaults.Count);
        Assert.Contains(defaults, t => t.Code == "НС1" && t.Kind == ConstructionKind.Wall && t.Approved);
        Assert.Contains(defaults, t => t.Code == "ПЛ" && t.Kind == ConstructionKind.GroundFloor);
        Assert.Contains(defaults, t => t.Code == "ПЛ4");
        Assert.Contains(defaults, t => t.Code == "НСГ");
        Assert.Contains(defaults, t => t.Code == "НСГ4");
    }

    [Fact]
    public void ResetToDefaults_СбрасываетВсеРазделы()
    {
        var profile = new HeatLossProfile { DeltaThreshold = 9.0, ModelPath = "x", ModelLinkInstanceId = "link", SpacesBound = true };
        profile.SpaceBindings.Add(new SpaceBindingRecord { RoomKey = "r", SpaceKey = "s", IsManual = true });
        profile.Sectors.SetSectorStart(Rumb.E, 5.0);

        profile.ResetToDefaults();

        Assert.Equal(5.0, profile.DeltaThreshold);
        Assert.Null(profile.ModelPath);
        Assert.Null(profile.ModelLinkInstanceId);
        Assert.Empty(profile.SpaceBindings);
        Assert.False(profile.SpacesBound);
        Assert.Equal(0.0, profile.Sectors.BaseAzimuth, 6);
        Assert.All(profile.Sectors.Sectors, s => Assert.False(s.IsManual));
    }
}
