using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.Worksharing;
using Xunit;

namespace NPlugin.Core.Tests;

public class WorksharingAnalyzerTests
{
    private static List<WorksharingItemInfo> SampleItems() => new List<WorksharingItemInfo>
    {
        new WorksharingItemInfo { Kind = WorksharingItemKind.UserWorkset, WorksetName = "АР_Стены", Owner = "Ivanov" },
        new WorksharingItemInfo { Kind = WorksharingItemKind.UserWorkset, WorksetName = "АР_Перекрытия", Owner = "Ivanov" },
        new WorksharingItemInfo { Kind = WorksharingItemKind.StandardWorkset, WorksetName = "Настройки проекта", Owner = "ivanov" },
        new WorksharingItemInfo { Kind = WorksharingItemKind.FamilyWorkset, WorksetName = "Семейства", Owner = "Petrov" },
        new WorksharingItemInfo { Kind = WorksharingItemKind.ViewWorkset, WorksetName = "Виды", Owner = "Petrov" },
        new WorksharingItemInfo { Kind = WorksharingItemKind.BorrowedElement, WorksetName = "АР_Стены", ElementName = "Тип: Стена 200", Owner = "Ivanov" },
        new WorksharingItemInfo { Kind = WorksharingItemKind.BorrowedElement, WorksetName = "Виды", ElementName = "Вид: План 1", Owner = "Sidorov" },
        new WorksharingItemInfo { Kind = WorksharingItemKind.BorrowedElement, WorksetName = "Виды", ElementName = "Вид: План 2", Owner = "Sidorov" },
    };

    [Fact]
    public void Aggregate_ГруппируетПоПользователюБезУчетаРегистра_ИСчитаетКатегории()
    {
        var result = WorksharingAnalyzer.Aggregate(SampleItems(), "Ivanov");

        Assert.Equal(3, result.Count);
        var ivanov = result[0];
        Assert.Equal("Ivanov", ivanov.Owner);
        Assert.True(ivanov.IsCurrentUser);
        Assert.Equal(2, ivanov.UserWorksets);
        Assert.Equal(1, ivanov.StandardWorksets);
        Assert.Equal(3, ivanov.TotalWorksets);
        Assert.Equal(1, ivanov.BorrowedElements);
        Assert.Equal(4, ivanov.TotalCount);

        var petrov = result.First(r => r.Owner == "Petrov");
        Assert.False(petrov.IsCurrentUser);
        Assert.Equal(1, petrov.FamilyWorksets);
        Assert.Equal(1, petrov.ViewWorksets);
        Assert.Equal(0, petrov.BorrowedElements);
        Assert.Equal(2, petrov.TotalCount);

        var sidorov = result.First(r => r.Owner == "Sidorov");
        Assert.Equal(0, sidorov.TotalWorksets);
        Assert.Equal(2, sidorov.BorrowedElements);
        Assert.Equal(2, sidorov.TotalCount);
    }

    [Fact]
    public void Aggregate_ПустойИлиНекорректныйВладелец_Игнорируется()
    {
        var items = new List<WorksharingItemInfo>
        {
            new WorksharingItemInfo { Kind = WorksharingItemKind.UserWorkset, Owner = "" },
            new WorksharingItemInfo { Kind = WorksharingItemKind.UserWorkset, Owner = "  " },
            null,
        };

        Assert.Empty(WorksharingAnalyzer.Aggregate(items, "Ivanov"));
        Assert.Empty(WorksharingAnalyzer.Aggregate(null, "Ivanov"));
    }

    [Fact]
    public void Filter_ПоПользователюИКатегории_ВозвращаетТолькоНужныеЭлементы()
    {
        var items = SampleItems();

        var allMine = WorksharingAnalyzer.Filter(items, "ivanov", null);
        Assert.Equal(4, allMine.Count);

        var onlyUserWorksets = WorksharingAnalyzer.Filter(items, "Ivanov", WorksharingItemKind.UserWorkset);
        Assert.Equal(2, onlyUserWorksets.Count);
        Assert.All(onlyUserWorksets, i => Assert.True(i.IsWorkset));

        var onlyElements = WorksharingAnalyzer.Filter(items, "Sidorov", WorksharingItemKind.BorrowedElement);
        Assert.Equal(2, onlyElements.Count);
        Assert.All(onlyElements, i => Assert.False(i.IsWorkset));
    }

    [Fact]
    public void DisplayName_ДляНабораИЭлемента_ФормируетЧитаемуюПодпись()
    {
        var ws = new WorksharingItemInfo { Kind = WorksharingItemKind.ViewWorkset, WorksetName = "Виды" };
        Assert.Equal("Виды", ws.DisplayName);

        var el = new WorksharingItemInfo { Kind = WorksharingItemKind.BorrowedElement, WorksetName = "Виды", ElementName = "Вид: План 1" };
        Assert.Contains("Вид: План 1", el.DisplayName);
        Assert.Contains("Виды", el.DisplayName);
    }
}
