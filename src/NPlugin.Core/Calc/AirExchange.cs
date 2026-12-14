using System;
using System.Collections.Generic;

namespace NPlugin.Core.Calc;

/// <summary>
/// Воздухообмен помещений: нормы СП 54/СП 60 и типовая таблица, баланс по группе (этаж/секция/квартира),
/// проверка квартир (не менее 0,35 1/ч и 3 м³/ч на 1 м² жилой площади).
/// </summary>
public static class AirExchange
{
    public static double RoundUp(double x, double step = 5) => x > 0 ? Math.Ceiling(x / step - 1e-9) * step : 0;

    public class RoomInput
    {
        public string Id;
        public string Name;
        public double Area;
        public double Height = 3;
        public double? Volume;
        public double? People;
        public double? Fixtures;
        public string RuleId;
        public double? Sup;            // ручные значения имеют приоритет
        public double? Exh;
        public string Stove;           // 'gas' | 'el'
        public string Group;
        public string SysSup;
        public string SysExh;
    }

    public class RoomResult
    {
        public string Id;
        public string Name;
        public double Area;
        public double Volume;
        public double People;
        public string Rule;
        public string Src;
        public string Note;
        public double Sup;
        public double Exh;
        public bool Balance;
        public string Group;
        public string SysSup;
        public string SysExh;
    }

    public class AirExOptions
    {
        public List<DesignNorms.AirRule> Rules;
        public double RoundStep = 5;
        public double? AreaPerPerson;
        public double? PerPerson;
    }

    /// <summary>Расчёт воздухообмена одного помещения по правилу из справочника.</summary>
    public static RoomResult Room(RoomInput room, AirExOptions opt = null)
    {
        opt = opt ?? new AirExOptions();
        var rules = opt.Rules ?? DesignNorms.AirRules;
        DesignNorms.AirRule rule = null;
        if (!string.IsNullOrEmpty(room.RuleId))
            foreach (var r in rules) if (r.Id == room.RuleId) rule = r;
        if (rule == null) rule = DesignNorms.FindRule(room.Name, rules);
        if (rule != null && rule.Id == "kitchen" && room.Stove == "gas")
            foreach (var r in rules) if (r.Id == "kitchen_gas") rule = r;

        var A = room.Area;
        var hh = room.Height == 0 ? 3 : room.Height;
        var V = room.Volume ?? (A * hh);
        var sup = 0.0;
        var exh = 0.0;
        var note = string.Empty;
        var step = opt.RoundStep == 0 ? 5 : opt.RoundStep;
        var people = 0.0;
        if (rule != null)
        {
            switch (rule.Type)
            {
                case "flow":
                    sup = rule.Sup ?? 0;
                    exh = rule.Exh ?? 0;
                    note = (rule.Exh ?? rule.Sup) + " м3/ч";
                    break;
                case "fixture":
                    var nf = room.Fixtures ?? 1;
                    if (nf == 0) nf = 1;
                    sup = (rule.Sup ?? 0) * nf;
                    exh = (rule.Exh ?? 0) * nf;
                    note = (rule.Exh ?? rule.Sup) + " м3/ч на прибор";
                    break;
                case "ach":
                    sup = (rule.Sup ?? 0) * V;
                    exh = (rule.Exh ?? 0) * V;
                    note = (rule.Sup ?? 0) + "/" + (rule.Exh ?? 0) + " 1/ч";
                    break;
                case "person":
                    people = room.People ?? Math.Max(1, Math.Round(A / (opt.AreaPerPerson ?? rule.AreaPerPerson ?? 6)));
                    var m = opt.PerPerson ?? rule.PerPerson ?? 0;
                    sup = people * m;
                    exh = sup;
                    note = m + " м3/ч на 1 чел.";
                    break;
                case "area":
                    sup = (rule.Sup ?? 0) * A;
                    exh = 0;
                    note = (rule.Sup ?? 0) + " м3/ч на 1 м2";
                    break;
                case "balance":
                    note = "По балансу";
                    break;
            }
        }
        sup = RoundUp(sup, step);
        exh = RoundUp(exh, step);
        if (room.Sup != null) sup = room.Sup.Value;
        if (room.Exh != null) exh = room.Exh.Value;
        return new RoomResult
        {
            Id = room.Id, Name = room.Name, Area = A, Volume = V, People = people,
            Rule = rule?.Id ?? string.Empty,
            Src = rule?.Src ?? "Правило не найдено — задайте вручную",
            Note = note, Sup = sup, Exh = exh,
            Balance = rule != null && rule.Type == "balance",
            Group = room.Group, SysSup = room.SysSup, SysExh = room.SysExh
        };
    }

    /// <summary>Расчёт списка помещений с распределением «по балансу» внутри групп.</summary>
    public static (List<RoomResult> Rooms, List<GroupSummary> Groups) Rooms(List<RoomInput> rooms, AirExOptions opt = null)
    {
        opt = opt ?? new AirExOptions();
        var outp = new List<RoomResult>();
        var groups = new Dictionary<string, GroupAcc>();
        foreach (var room in rooms)
        {
            var r = Room(room, opt);
            outp.Add(r);
            var key = r.Group ?? string.Empty;
            if (!groups.TryGetValue(key, out var g))
                groups[key] = g = new GroupAcc();
            if (r.Balance) { g.Bal.Add(r); g.BalArea += r.Area == 0 ? 1 : r.Area; }
            else { g.Sup += r.Sup; g.Exh += r.Exh; }
        }
        var summary = new List<GroupSummary>();
        foreach (var kv in groups)
        {
            var g = kv.Value;
            var deficit = g.Exh - g.Sup;
            var step = opt.RoundStep == 0 ? 5 : opt.RoundStep;
            foreach (var bal in g.Bal)
            {
                var share = (bal.Area == 0 ? 1 : bal.Area) / g.BalArea;
                if (deficit > 0) { bal.Sup = RoundUp(deficit * share, step); bal.Exh = 0; }
                else if (deficit < 0) { bal.Exh = RoundUp(-deficit * share, step); bal.Sup = 0; }
            }
            var s = 0.0; var e = 0.0;
            foreach (var r in outp)
                if ((r.Group ?? string.Empty) == kv.Key) { s += r.Sup; e += r.Exh; }
            summary.Add(new GroupSummary { Group = kv.Key, Sup = s, Exh = e, Diff = s - e });
        }
        return (outp, summary);
    }

    private class GroupAcc
    {
        public double Sup;
        public double Exh;
        public double BalArea;
        public List<RoomResult> Bal = new List<RoomResult>();
    }

    public class GroupSummary
    {
        public string Group;
        public double Sup, Exh, Diff;
    }

    /// <summary>Проверка квартиры: не менее 0,35 1/ч от объёма и не менее 3 м³/ч на 1 м² жилой площади.</summary>
    public class ApartmentResult
    {
        public double ByExhaust, ByAch, ByNorm, Need, Required;
        public bool Ok;
    }

    public static ApartmentResult Apartment(double volume, double livingArea, double totalArea, double people, double exhaust)
    {
        var byAch = 0.35 * volume;
        var byNorm = people > 0 && totalArea / people > 20 ? 30 * people : 3 * livingArea;
        var need = Math.Max(byAch, byNorm);
        return new ApartmentResult
        {
            ByExhaust = exhaust, ByAch = byAch, ByNorm = byNorm, Need = need,
            Ok = exhaust >= need - 1e-6,
            Required = Math.Max(need, exhaust)
        };
    }

    /// <summary>Ассимиляция избытков явной теплоты: L = 3,6·Q/(1,2·(tух − tпр)), Q — Вт.</summary>
    public static double ByHeat(double q, double tOut, double tIn)
    {
        var d = tOut - tIn;
        return d > 0 ? 3.6 * q / (1.2 * d) : 0;
    }

    /// <summary>По массе вредных веществ: L = M/(qух − qпр), M — мг/ч, q — мг/м³.</summary>
    public static double ByHarm(double m, double qOut, double qIn)
    {
        var d = qOut - qIn;
        return d > 0 ? m / d : 0;
    }
}
