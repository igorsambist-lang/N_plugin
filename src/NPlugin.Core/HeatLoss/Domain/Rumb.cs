using System;

namespace NPlugin.Core.HeatLoss.Domain;

/// <summary>Румбы: 8 сторон света, по часовой стрелке от севера (С, СВ, В, ЮВ, Ю, ЮЗ, З, СЗ).</summary>
public enum Rumb
{
    N = 0,
    NE = 1,
    E = 2,
    SE = 3,
    S = 4,
    SW = 5,
    W = 6,
    NW = 7,
}

public static class RumbExtensions
{
    /// <summary>Русская аббревиатура румба (вывод в таблицу результатов).</summary>
    public static string ToRussian(this Rumb rumb)
    {
        switch (rumb)
        {
            case Rumb.N: return "С";
            case Rumb.NE: return "СВ";
            case Rumb.E: return "В";
            case Rumb.SE: return "ЮВ";
            case Rumb.S: return "Ю";
            case Rumb.SW: return "ЮЗ";
            case Rumb.W: return "З";
            case Rumb.NW: return "СЗ";
            default: throw new ArgumentOutOfRangeException(nameof(rumb));
        }
    }
}
