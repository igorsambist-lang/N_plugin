using NPlugin.Core.HeatLoss.Rules;
using Xunit;

namespace NPlugin.Core.Tests.HeatLoss;

public class SpaceBindingRulesTests
{
    private static SpaceRoomPair Pair(string roomNumber, string spaceNumber, string roomName = "Кухня", string spaceName = "Кухня")
    {
        return new SpaceRoomPair { RoomNumber = roomNumber, SpaceNumber = spaceNumber, RoomName = roomName, SpaceName = spaceName };
    }

    [Fact]
    public void СовпадаютНомерИИмя_БезНесоответствия()
    {
        Assert.False(SpaceBindingRules.IsMismatch(Pair("1", "1")));
    }

    [Fact]
    public void РасходитсяНомер_Несоответствие()
    {
        Assert.True(SpaceBindingRules.IsMismatch(Pair("01", "1")));
    }

    [Fact]
    public void РасходитсяИмя_Несоответствие()
    {
        Assert.True(SpaceBindingRules.IsMismatch(Pair("1", "1", roomName: "Кухня", spaceName: "Кухня ")));
    }

    [Fact]
    public void FindMismatches_ВозвращаетТолькоНесоответствующие()
    {
        var mismatches = SpaceBindingRules.FindMismatches(new[]
        {
            Pair("1", "1"),
            Pair("2", "02"),
            Pair("3", "3", roomName: "Санузел", spaceName: "С/у"),
        });

        Assert.Equal(2, mismatches.Count);
        Assert.Equal("2", mismatches[0].RoomNumber);
        Assert.Equal("3", mismatches[1].RoomNumber);
    }

    [Fact]
    public void FindMismatches_ПустойВход_Пусто()
    {
        Assert.Empty(SpaceBindingRules.FindMismatches(new SpaceRoomPair[0]));
    }
}
