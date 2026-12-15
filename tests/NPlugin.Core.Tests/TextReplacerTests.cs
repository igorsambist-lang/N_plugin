using NPlugin.Core.Naming;
using Xunit;

namespace NPlugin.Core.Tests;

public class TextReplacerTests
{
    [Fact]
    public void Replace_ЦелоеСлово_НаходитПерекрывающеесяСовпадениеПослеДефиса()
    {
        var result = TextReplacer.Replace("xa-a-a", "a-a", "X", caseSensitive: false, wholeWord: true);
        Assert.Equal("xa-X", result);
    }

    [Fact]
    public void Replace_ЦелоеСлово_ЗаменяетОтдельныеСловаНоНеЧастиСлов()
    {
        Assert.Equal("X и prea", TextReplacer.Replace("a и prea", "a", "X", wholeWord: true));
        Assert.Equal("X-X", TextReplacer.Replace("a-a", "a", "X", wholeWord: true));
    }

    [Fact]
    public void Replace_УчитываетРегистр()
    {
        Assert.Equal("A b", TextReplacer.Replace("A b", "a", "X", caseSensitive: true));
        Assert.Equal("X b", TextReplacer.Replace("A b", "a", "X", caseSensitive: false));
    }
}
