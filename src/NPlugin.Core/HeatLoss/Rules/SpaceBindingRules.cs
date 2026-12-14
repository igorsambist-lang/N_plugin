using System.Collections.Generic;

namespace NPlugin.Core.HeatLoss.Rules;

/// <summary>Пара «помещение ↔ пространство» для проверки привязки номера/имени (ТЗ п. 3.2.5–3.2.6).</summary>
public class SpaceRoomPair
{
    public string RoomId { get; set; }
    public string SpaceId { get; set; }
    public string RoomNumber { get; set; }
    public string RoomName { get; set; }
    public string SpaceNumber { get; set; }
    public string SpaceName { get; set; }
}

public static class SpaceBindingRules
{
    /// <summary>Расхождение по номеру и/или имени (ТЗ п. 3.2.6).</summary>
    public static bool IsMismatch(SpaceRoomPair pair)
    {
        return pair.SpaceNumber != pair.RoomNumber || pair.SpaceName != pair.RoomName;
    }

    /// <summary>Все пары с несоответствием; диалог открывается только при наличии (ТЗ п. 3.2.5).</summary>
    public static List<SpaceRoomPair> FindMismatches(IEnumerable<SpaceRoomPair> pairs)
    {
        var result = new List<SpaceRoomPair>();
        foreach (var pair in pairs)
        {
            if (IsMismatch(pair))
                result.Add(pair);
        }

        return result;
    }
}
