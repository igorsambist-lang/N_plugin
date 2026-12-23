using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Rules;
using Xunit;

namespace NPlugin.Core.Tests.HeatLoss;

public class ResultsAggregatorTests
{
    private static ConstructionSegment Segment(string room, string type, Rumb? rumb, double a, double b,
        string level = "Этаж 1", string name = "Кухня", string instanceId = null)
    {
        return new ConstructionSegment
        {
            LevelName = level,
            RoomNumber = room,
            RoomName = name,
            TypeCode = type,
            Orientation = rumb,
            A = a,
            B = b,
            RoomInstanceId = instanceId ?? (level + "|" + room + "|" + name),
        };
    }

    [Fact]
    public void ОдинаковыеКонструкции_ОбъединяютсяВСтрокуСКоличеством()
    {
        var rows = ResultsAggregator.Aggregate(new[]
        {
            Segment("1", "ОК1", Rumb.E, 1.5, 1.5),
            Segment("1", "ОК1", Rumb.E, 1.5, 1.5),
        }).Rows;

        var row = Assert.Single(rows);
        Assert.Equal(2, row.Count);
        Assert.Equal(4.5, row.F, 6);
    }

    [Fact]
    public void РазныеОриентации_РазныеСтроки()
    {
        var rows = ResultsAggregator.Aggregate(new[]
        {
            Segment("1", "НС1", Rumb.N, 3.0, 3.0),
            Segment("1", "НС1", Rumb.E, 3.0, 3.0),
        }).Rows;

        Assert.Equal(2, rows.Count);
        Assert.Equal(new Rumb?[] { Rumb.N, Rumb.E }, rows.Select(r => r.Orientation).ToArray());
    }

    [Fact]
    public void РазныеРазмеры_РазныеСтроки()
    {
        var rows = ResultsAggregator.Aggregate(new[]
        {
            Segment("1", "ОК1", Rumb.E, 1.5, 1.5),
            Segment("1", "ОК1", Rumb.E, 2.0, 1.5),
        }).Rows;

        Assert.Equal(2, rows.Count);
    }

    [Fact]
    public void ОтличиеДоМиллиметра_Объединяется()
    {
        var rows = ResultsAggregator.Aggregate(new[]
        {
            Segment("1", "ОК1", Rumb.E, 1.5000, 1.5),
            Segment("1", "ОК1", Rumb.E, 1.5004, 1.5),
        }).Rows;

        var row = Assert.Single(rows);
        Assert.Equal(2, row.Count);
    }

    [Fact]
    public void Сортировка_ПоЭтажуЗатемПоНомеруПомещенияЧисленно()
    {
        var rows = ResultsAggregator.Aggregate(new[]
        {
            Segment("10", "НС1", Rumb.N, 3.0, 3.0, level: "Этаж 2"),
            Segment("2", "НС1", Rumb.N, 4.0, 3.0, level: "Этаж 1"),
            Segment("10", "НС1", Rumb.N, 5.0, 3.0, level: "Этаж 1"),
        }).Rows;

        Assert.Equal(new[] { "2", "10", "10" }, rows.Select(r => r.RoomNumber).ToArray());
        Assert.Equal(new[] { "Этаж 1", "Этаж 1", "Этаж 2" }, rows.Select(r => r.LevelName).ToArray());
    }

    [Fact]
    public void КонструкцииБезОриентации_RumbNull()
    {
        var rows = ResultsAggregator.Aggregate(new[]
        {
            Segment("1", "ПР1", null, 4.0, 0.2),
        }).Rows;

        var row = Assert.Single(rows);
        Assert.Null(row.Orientation);
        Assert.Equal(0.8, row.F, 6);
    }

    // ---- П2: группировка помещений по хэшу геометрии ----

    [Fact]
    public void ИдентичныеПомещения_ОднаГруппа_КолвоУмножается()
    {
        // Два помещения с одинаковым набором конструкций (разные экземпляры).
        var rows = ResultsAggregator.Aggregate(new[]
        {
            Segment("1", "НС1", Rumb.N, 3.0, 3.0, instanceId: "roomA"),
            Segment("1", "ОК1", Rumb.N, 1.5, 1.5, instanceId: "roomA"),
            Segment("1", "НС1", Rumb.N, 3.0, 3.0, instanceId: "roomB"),
            Segment("1", "ОК1", Rumb.N, 1.5, 1.5, instanceId: "roomB"),
        }).Rows;

        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal(2, r.Count)); // по 1 конструкции × 2 помещения
    }

    [Fact]
    public void НеоднороднаяГруппа_РаздельныеСтроки_Предупреждение()
    {
        // Один номер, разная геометрия — разные строки + предупреждение.
        var result = ResultsAggregator.Aggregate(new[]
        {
            Segment("1", "НС1", Rumb.N, 3.0, 3.0, name: "Кухня", instanceId: "roomA"),
            Segment("1", "НС1", Rumb.N, 5.0, 3.0, name: "Кухня-столовая", instanceId: "roomB"),
        });

        Assert.Equal(2, result.Rows.Count);
        Assert.Single(result.Warnings);
        Assert.Contains("№1", result.Warnings[0]);
    }

    [Fact]
    public void РазныеФактическиеПлощади_СуммируютсяБезЗаменыПервой()
    {
        var first = Segment("1", "НС1", Rumb.N, 2, 5, instanceId: "roomA");
        first.FOverride = 10;
        var second = Segment("1", "НС1", Rumb.N, 2, 5, instanceId: "roomA");
        second.FOverride = 15;

        var display = ResultsAggregator.Aggregate(new[] { first, second }).Rows;
        var physical = ResultsAggregator.PhysicalRows(new[] { first, second });

        Assert.Equal(25, display.Single().F, 8);
        Assert.Equal(25, physical.Sum(row => row.F), 8);
        Assert.Contains(physical, row => row.F == 10);
        Assert.Contains(physical, row => row.F == 15);
        Assert.All(physical, row => Assert.Equal(1, row.Count));
    }

    [Fact]
    public void РазныеТемпературы_НеОбъединяютсяВОднуОтображаемуюГруппу()
    {
        var first = Segment("1", "НС1", Rumb.N, 2, 5, instanceId: "roomA");
        first.RoomTemperature = 20;
        var second = Segment("1", "НС1", Rumb.N, 2, 5, instanceId: "roomB");
        second.RoomTemperature = 10;

        var rows = ResultsAggregator.Aggregate(new[] { first, second }).Rows;

        Assert.Equal(2, rows.Count);
        Assert.Equal(new[] { "roomA", "roomB" }, rows.Select(row => row.RoomInstanceId).ToArray());
    }

    [Fact]
    public void НовыеПоля_ПереносятсяВСтроки()
    {
        var rows = ResultsAggregator.Aggregate(new[]
        {
            new ConstructionSegment
            {
                LevelName = "Этаж 1", RoomNumber = "1", RoomName = "Кухня", TypeCode = "НС1",
                Orientation = Rumb.N, A = 3.0, B = 3.0,
                ConstructionName = "Наружная стена", ClassName = "наружная",
                FamilyType = "(н/м)_СМН_200", SourceElementId = "abc-123", RoomInstanceId = "roomA",
            },
        }).Rows;

        var row = Assert.Single(rows);
        Assert.Equal("Наружная стена", row.ConstructionName);
        Assert.Equal("наружная", row.ClassName);
        Assert.Equal("(н/м)_СМН_200", row.FamilyType);
        Assert.Equal("abc-123", row.SourceElementId);
    }
}
