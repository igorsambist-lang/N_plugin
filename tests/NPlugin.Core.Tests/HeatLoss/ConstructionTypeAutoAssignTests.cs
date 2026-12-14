using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.HeatLoss.Domain;
using Xunit;

namespace NPlugin.Core.Tests.HeatLoss;

public class ConstructionTypeAutoAssignTests
{
    private static UsedTypeInfo Used(string familyType, ConstructionKind kind)
    {
        return new UsedTypeInfo { FamilyType = familyType, Kind = kind, CategoryId = -2000011 };
    }

    [Fact]
    public void ПустойВход_ПустойРезультат()
    {
        Assert.Empty(ConstructionTypeAutoAssign.AutoAssign(new List<ConstructionTypeDef>(), new UsedTypeInfo[0]));
    }

    [Fact]
    public void НумерацияВРамкахКатегории_СЕдиницы()
    {
        var result = ConstructionTypeAutoAssign.AutoAssign(
            new List<ConstructionTypeDef>(),
            new[] { Used("Кирпич 250", ConstructionKind.Wall), Used("Газобетон 300", ConstructionKind.Wall) });

        Assert.Equal(new[] { "НС1", "НС2" }, result.Select(r => r.Code).ToArray());
        Assert.All(result, r => Assert.True(r.Approved));
        Assert.Equal("Кирпич 250", result[0].Name);
    }

    [Fact]
    public void РазныеКатегории_СвоиАббревиатуры()
    {
        var result = ConstructionTypeAutoAssign.AutoAssign(
            new List<ConstructionTypeDef>(),
            new[]
            {
                Used("Стена 1", ConstructionKind.Wall),
                Used("Плита перекрытия", ConstructionKind.Floor),
                Used("Окно ПВХ", ConstructionKind.Window),
                Used("Фонарь 1", ConstructionKind.Skylight),
            });

        Assert.Equal(new[] { "НС1", "ПР1", "ОК1", "ФО1" }, result.Select(r => r.Code).ToArray());
    }

    [Fact]
    public void СуществующиеТипыСовпали_КодыСохраняютсяИНумерацияПродолжается()
    {
        var existing = new List<ConstructionTypeDef>
        {
            new ConstructionTypeDef { Code = "НС1", Name = "Кирпич 250", Kind = ConstructionKind.Wall, FamilyType = "Кирпич 250", Approved = true },
        };

        var result = ConstructionTypeAutoAssign.AutoAssign(
            existing,
            new[] { Used("Кирпич 250", ConstructionKind.Wall), Used("Газобетон 300", ConstructionKind.Wall) });

        Assert.Equal("НС1", result[0].Code);
        Assert.Equal("НС2", result[1].Code);
    }

    [Fact]
    public void Автопродолжение_ПослеСохранённыхКодов()
    {
        var existing = new List<ConstructionTypeDef>
        {
            new ConstructionTypeDef { Code = "НС7", Name = "Старый", Kind = ConstructionKind.Wall, FamilyType = "Старый", Approved = true },
        };

        var result = ConstructionTypeAutoAssign.AutoAssign(
            existing, new[] { Used("Новый тип", ConstructionKind.Wall) });

        Assert.Equal("НС8", result[0].Code);
    }

    [Theory]
    [InlineData(ConstructionKind.Wall, "НС")]
    [InlineData(ConstructionKind.Roof, "ПТ")]
    [InlineData(ConstructionKind.Floor, "ПР")]
    [InlineData(ConstructionKind.InteriorWall, "ВС")]
    [InlineData(ConstructionKind.Window, "ОК")]
    [InlineData(ConstructionKind.Skylight, "ФО")]
    [InlineData(ConstructionKind.Door, "ДН")]
    [InlineData(ConstructionKind.Gate, "ВР")]
    [InlineData(ConstructionKind.GroundFloor, "ПЛ")]
    [InlineData(ConstructionKind.GroundWall, "НСГ")]
    public void PrefixFor_АббревиатурыКатегорий(ConstructionKind kind, string expected)
    {
        Assert.Equal(expected, ConstructionTypeCatalog.PrefixFor(kind));
    }

    [Fact]
    public void KnownCategories_ИменаПоId()
    {
        Assert.Equal("Стены", KnownCategories.NameOf(-2000011));
        Assert.Equal("по типу семейства", KnownCategories.NameOf(null));
        Assert.Equal("Категория -1", KnownCategories.NameOf(-1));
    }
}
