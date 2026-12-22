using NPlugin.Core.Documentation;
using Xunit;

namespace NPlugin.Core.Tests;

public class TagTextValidatorTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData(" ", false)]
    [InlineData("n=", false)]
    [InlineData("Размер: ", false)]
    [InlineData("?", false)]
    [InlineData("—", false)]
    [InlineData("n=2", true)]
    [InlineData("DN25", true)]
    [InlineData("ø160.0 х", false)]
    [InlineData("400×200", true)]
    [InlineData("VEX", true)]
    [InlineData("Марка:\nВ1", true)]
    public void RejectsEmptyLabelsAndPlaceholderText(string value, bool readable) =>
        Assert.Equal(readable, TagTextValidator.IsReadable(value));
}
