using NPlugin.Core;
using Xunit;

namespace NPlugin.Core.Tests;

public class JsonTests
{
    private class Dto
    {
        public string Name { get; set; }
        public int Count { get; set; }
        public string Optional { get; set; }
    }

    [Fact]
    public void Serialize_ИспользуетCamelCase()
    {
        var json = Json.Serialize(new Dto { Name = "abc", Count = 3 });

        Assert.Contains("\"name\": \"abc\"", json);
        Assert.Contains("\"count\": 3", json);
    }

    [Fact]
    public void Serialize_NullСвойства_Пропускаются()
    {
        var json = Json.Serialize(new Dto { Name = "abc" });

        Assert.DoesNotContain("optional", json);
    }

    [Fact]
    public void Deserialize_КруговаяСериализация()
    {
        var dto = new Dto { Name = "abc", Count = 3, Optional = "x" };

        var restored = Json.Deserialize<Dto>(Json.Serialize(dto));

        Assert.Equal(dto.Name, restored.Name);
        Assert.Equal(dto.Count, restored.Count);
        Assert.Equal(dto.Optional, restored.Optional);
    }

    [Fact]
    public void Deserialize_РегистрИмёнНеВажен()
    {
        var restored = Json.Deserialize<Dto>("{\"NAME\":\"abc\",\"Count\":3}");

        Assert.Equal("abc", restored.Name);
        Assert.Equal(3, restored.Count);
    }
}
