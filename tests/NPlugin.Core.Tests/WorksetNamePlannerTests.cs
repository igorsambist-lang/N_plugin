using NPlugin.Core.Worksharing;
using Xunit;

namespace NPlugin.Core.Tests;

public class WorksetNamePlannerTests
{
    [Fact]
    public void ParseLines_УбираетПустыеСтрокиПробелыИДубли()
    {
        var names = WorksetNamePlanner.ParseLines("00_Общие\r\n\r\n  1_Рабочий набор  \n00_общие\n99_Связь");
        Assert.Equal(new[] { "00_Общие", "1_Рабочий набор", "99_Связь" }, names);
    }

    [Fact]
    public void BuildAutoNames_БезСвязей_СоздаетТриБазовыхНабора()
    {
        var names = WorksetNamePlanner.BuildAutoNames(null, "00_Общие слои и сетки", "1_Рабочий набор", "99_Связь");
        Assert.Equal(new[] { "00_Общие слои и сетки", "1_Рабочий набор", "99_Связь" }, names);
    }

    [Fact]
    public void BuildAutoNames_СоСвязями_Создает99ДляКаждойСвязиБезДублейИРасширения()
    {
        var links = new[] { "АР_Корпус1.rvt", "КР_Корпус1", "ар_корпус1", "ОВ_Корпус:1" };
        var names = WorksetNamePlanner.BuildAutoNames(links, "00_Общие", "1_Основной", "99_Связь");

        Assert.Equal(5, names.Count);
        Assert.Equal("99_АР_Корпус1", names[2]);
        Assert.Equal("99_КР_Корпус1", names[3]);
        Assert.Equal("99_ОВ_Корпус_1", names[4]);
        Assert.DoesNotContain("99_Связь", names);
    }

    [Theory]
    [InlineData("AR.1", "AR.2")]
    [InlineData("AR.1.rvt", "AR.2.RVT")]
    public void BuildAutoNames_PreservesDottedLinkNames(string first, string second)
    {
        var names = WorksetNamePlanner.BuildAutoNames(new[] { first, second }, "Common", "Main", "Link");
        Assert.Equal(new[] { "Common", "Main", "99_AR.1", "99_AR.2" }, names);
    }

    [Fact]
    public void Merge_СохраняетПорядокИНеДублируетИмена()
    {
        var merged = WorksetNamePlanner.Merge(new[] { "A", "B" }, new[] { "b", "C", " ", "A" });
        Assert.Equal(new[] { "A", "B", "C" }, merged);
    }

    [Theory]
    [InlineData("Нормальное имя", false)]
    [InlineData("Плохое: имя", true)]
    [InlineData("Связь|Тест", true)]
    [InlineData("", true)]
    public void ContainsInvalidChars_ПроверяетДопустимостьИмени(string name, bool expected)
    {
        Assert.Equal(expected, WorksetNamePlanner.ContainsInvalidChars(name));
    }
}
