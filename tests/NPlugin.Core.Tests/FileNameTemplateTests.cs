using System.Collections.Generic;
using NPlugin.Core;
using Xunit;

namespace NPlugin.Core.Tests;

public class FileNameTemplateTests
{
    [Fact]
    public void Render_ЗаменяетИзвестныеТокены()
    {
        var result = FileNameTemplate.Render("{Номер}_{Имя}",
            new Dictionary<string, string> { ["Номер"] = "101", ["Имя"] = "Квартира" });

        Assert.Equal("101_Квартира", result);
    }

    [Fact]
    public void Render_НеизвестныйТокен_ЗаменяетсяПустойСтрокой()
    {
        var result = FileNameTemplate.Render("A{БезЗначения}B", new Dictionary<string, string>());

        Assert.Equal("AB", result);
    }

    [Fact]
    public void Render_NullСловарь_НеизвестныеТокеныПустые()
    {
        Assert.Equal("x", FileNameTemplate.Render("x{ЧтоУгодно}", null));
    }

    [Fact]
    public void Render_ПустойШаблон_ИспользуетсяИмяПоУмолчанию()
    {
        Assert.Equal("file", FileNameTemplate.Render("", null));
        Assert.Equal("file", FileNameTemplate.Render("   ", null));
    }

    [Fact]
    public void Render_УбираетЗапрещённыеСимволы()
    {
        var result = FileNameTemplate.Render("a/b\\c:d*e?f\"g<h>i|j", new Dictionary<string, string>());

        Assert.Equal("a_b_c_d_e_f_g_h_i_j", result);
    }

    [Fact]
    public void Render_НеЗакрытаяФигурнаяСкобка_ОстаётсяКакЕсть()
    {
        Assert.Equal("a{b", FileNameTemplate.Render("a{b", new Dictionary<string, string>()));
    }

    [Fact]
    public void Sanitize_ПустаяСтрока_ВозвращаетFile()
    {
        Assert.Equal("file", FileNameTemplate.Sanitize(null));
        Assert.Equal("file", FileNameTemplate.Sanitize("   "));
        Assert.Equal("file", FileNameTemplate.Sanitize("___"));
    }

    [Fact]
    public void Sanitize_ОбрезаетДо180Символов()
    {
        var result = FileNameTemplate.Sanitize(new string('a', 200));

        Assert.Equal(180, result.Length);
    }

    [Fact]
    public void Sanitize_УбираетКрайниеПробелыТочкиПодчёркивания()
    {
        Assert.Equal("abc", FileNameTemplate.Sanitize(" ._abc_. "));
    }
}
