using System;
using System.Collections.Generic;
using System.Text.Json;

namespace NPlugin.Core.Calc;

/// <summary>
/// Климат по СП 131.13330.2025 (табл. 5.1 — холодный период, табл. 6.1/16.2 — тёплый период)
/// и нормируемое сопротивление теплопередаче по СП 50.13330.2024 (табл. 3).
/// </summary>
public static class Climate
{
    /// <summary>Запись климатической таблицы (холодный период).</summary>
    public class Record
    {
        public string Region;
        public string City;
        public double T1_98, T1_92, T5_98, T5_92, T094, Tmin, Ampl;
        public double Z0, T0, Z8, T8, Z10, T10;
        public double Rh, Rh15, Prec;
        public string Wdir;
        public double Vmax, Vavg;

        /// <summary>Расчётная температура наружного воздуха для отопления (пятидневка 0,92).</summary>
        public double TOut => T5_92;
        /// <summary>Средняя температура отопительного периода (≤ 8 °C).</summary>
        public double THeat => T8;
        /// <summary>Продолжительность отопительного периода (≤ 8 °C), сут.</summary>
        public double ZHeat => Z8;
        /// <summary>Максимальная из средних скоростей ветра за январь, м/с.</summary>
        public double Wind => Vmax;
    }

    /// <summary>Запись климатической таблицы тёплого периода.</summary>
    public class WarmRecord
    {
        public string Region;
        public string City;
        public double P, T95, T98, Tmax, Tabs, Ampl, Rh, Rh15, Prec, Pday;
        public string Wdir;
        public double Vmin;
        public double? I98, D98;

        public double PPa;      // барометрическое давление, Па
        public double TA;       // параметры А (вентиляция), обеспеченность 0,95
        public double TB;       // параметры Б (кондиционирование), обеспеченность 0,98
        public double DA, IA;   // влагосодержание и энтальпия при tA
        public double? IB;      // энтальпия по табл. 16.2 (если есть) или расчётная
        public double DB;       // влагосодержание при tB
        public string IBSource;
    }

    private static List<Record> _records;
    private static List<WarmRecord> _warm;

    public static IReadOnlyList<Record> List()
    {
        Ensure();
        return _records;
    }

    /// <summary>Точное совпадение по городу (без учёта пробелов и регистра), иначе первый город с совпадающим началом.</summary>
    public static Record Find(string city, string region = null)
    {
        Ensure();
        var c = LowerNoSpaces(city);
        Record best = null;
        foreach (var r in _records)
        {
            var name = LowerNoSpaces(r.City);
            if (name == c && (region == null || string.Equals(r.Region, region, StringComparison.OrdinalIgnoreCase)))
                return r;
            if (best == null && name.StartsWith(c, StringComparison.Ordinal)) best = r;
        }
        return best;
    }

    /// <summary>Поиск городов: точное совпадение → начало названия → начало слова → вхождение → регион.</summary>
    public static List<Record> Search(string text, int limit = 30)
    {
        Ensure();
        var t = LowerE(text);
        var hits = new List<KeyValuePair<int, int>>();
        if (string.IsNullOrEmpty(t)) return new List<Record>();
        for (var i = 0; i < _records.Count; i++)
        {
            var c = LowerE(_records[i].City);
            var r = LowerE(_records[i].Region);
            var rank = -1;
            var p = c.IndexOf(t, StringComparison.Ordinal);
            if (c == t) rank = 0;
            else if (p == 0) rank = 1;
            else if (p > 0 && " -.(﻿".IndexOf(c[p - 1]) >= 0) rank = 2;
            else if (p > 0) rank = 3;
            else if (r.IndexOf(t, StringComparison.Ordinal) >= 0) rank = 4;
            if (rank >= 0) hits.Add(new KeyValuePair<int, int>(rank * 100000 + i, i));
        }
        hits.Sort((a, b) => a.Key.CompareTo(b.Key));
        var outp = new List<Record>();
        for (var i = 0; i < hits.Count && outp.Count < limit; i++)
            outp.Add(_records[hits[i].Value]);
        return outp;
    }

    /// <summary>ГСОП по СП 50.13330, ф. (5.2): (tв − tот)·zот.</summary>
    public static double Gsop(double tIn, double tHeat, double zHeat) => (tIn - tHeat) * zHeat;

    public enum BuildingGroup { Res, Edu, Pub, Ind }

    public enum EnclosureKind { Wall, Roof, Attic, Window, Skylight }

    /* Базовые значения требуемого сопротивления теплопередаче, СП 50.13330.2024 табл. 3 */
    private static readonly double[] GsopAxis = { 1000, 2000, 4000, 6000, 8000, 10000, 12000 };

    private class T3Row
    {
        public double[] Wall, Roof, Attic, Window, Skylight;
        public Dictionary<string, double> A = new Dictionary<string, double>();
        public Dictionary<string, double> B = new Dictionary<string, double>();
    }

    private static readonly Dictionary<BuildingGroup, T3Row> T3 = new Dictionary<BuildingGroup, T3Row>
    {
        [BuildingGroup.Res] = new T3Row
        {
            Wall = new[] { 1.75, 2.1, 2.8, 3.5, 4.2, 4.9, 5.6 },
            Roof = new[] { 2.7, 3.2, 4.2, 5.2, 6.2, 7.2, 8.2 },
            Attic = new[] { 2.35, 2.8, 3.7, 4.6, 5.5, 6.4, 7.3 },
            Window = new[] { 0.49, 0.49, 0.63, 0.73, 0.75, 0.77, 0.8 },
            Skylight = new[] { 0.28, 0.3, 0.35, 0.4, 0.45, 0.5, 0.55 },
            A = { ["wall"] = 0.00035, ["roof"] = 0.0005, ["attic"] = 0.00045, ["skylight"] = 0.000025 },
            B = { ["wall"] = 1.4, ["roof"] = 2.2, ["attic"] = 1.9, ["skylight"] = 0.25 }
        },
        [BuildingGroup.Edu] = new T3Row
        {
            Wall = new[] { 1.75, 2.1, 2.8, 3.5, 4.2, 4.9, 5.6 },
            Roof = new[] { 2.7, 3.2, 4.2, 5.2, 6.2, 7.2, 8.2 },
            Attic = new[] { 2.35, 2.8, 3.7, 4.6, 5.5, 6.4, 7.3 },
            Window = new[] { 0.3, 0.3, 0.45, 0.6, 0.7, 0.75, 0.8 },
            Skylight = new[] { 0.28, 0.3, 0.35, 0.4, 0.45, 0.5, 0.55 },
            A = { ["wall"] = 0.00035, ["roof"] = 0.0005, ["attic"] = 0.00045, ["skylight"] = 0.000025 },
            B = { ["wall"] = 1.4, ["roof"] = 2.2, ["attic"] = 1.9, ["skylight"] = 0.25 }
        },
        [BuildingGroup.Pub] = new T3Row
        {
            Wall = new[] { 1.5, 1.8, 2.4, 3.0, 3.6, 4.2, 4.8 },
            Roof = new[] { 1.5, 2, 2.8, 3.4, 3.9, 4.4, 4.8 },
            Attic = new[] { 1.2, 1.6, 2.2, 2.7, 3.1, 3.5, 3.8 },
            Window = new[] { 0.49, 0.49, 0.63, 0.73, 0.75, 0.77, 0.8 },
            Skylight = new[] { 0.28, 0.3, 0.35, 0.4, 0.45, 0.5, 0.55 },
            A = { ["wall"] = 0.0003, ["skylight"] = 0.000025 },
            B = { ["wall"] = 1.2, ["skylight"] = 0.25 }
        },
        [BuildingGroup.Ind] = new T3Row
        {
            Wall = new[] { 1.2, 1.4, 1.8, 2.2, 2.6, 3.0, 3.4 },
            Roof = new[] { 1.5, 2, 2.8, 3.4, 3.9, 4.4, 4.8 },
            Attic = new[] { 1.2, 1.6, 2.2, 2.7, 3.1, 3.5, 3.8 },
            Window = new[] { 0.23, 0.25, 0.3, 0.35, 0.4, 0.45, 0.5 },
            Skylight = new[] { 0.18, 0.2, 0.25, 0.3, 0.35, 0.4, 0.45 },
            A = { ["wall"] = 0.0002, ["window"] = 0.000025, ["skylight"] = 0.000025 },
            B = { ["wall"] = 1.0, ["window"] = 0.2, ["skylight"] = 0.15 }
        }
    };

    /// <summary>Требуемое сопротивление теплопередаче Rтр, (м²·°C)/Вт (СП 50.13330.2024, табл. 3 и прим. 1).</summary>
    public static double RReq(BuildingGroup group, EnclosureKind kind, double gsop)
    {
        var g = T3.TryGetValue(group, out var row) ? row : T3[BuildingGroup.Res];
        var kindKey = kind.ToString().ToLowerInvariant();
        if (g.A.TryGetValue(kindKey, out var a) && g.B.TryGetValue(kindKey, out var b))
            return a * gsop + b;
        var ys = kind == EnclosureKind.Wall ? g.Wall
            : kind == EnclosureKind.Roof ? g.Roof
            : kind == EnclosureKind.Attic ? g.Attic
            : kind == EnclosureKind.Window ? g.Window
            : g.Skylight;
        if (kind == EnclosureKind.Window && gsop > 12000) gsop = 12000;
        if (gsop > 12000)
            return ys[6] + (ys[6] - ys[5]) * (gsop - 12000) / 2000.0;
        return OvMath.Interp(GsopAxis, ys, gsop);
    }

    /// <summary>Коэффициент nt по ф. (5.3) СП 50 для помещений с иной температурой.</summary>
    public static double Nt(double tInRoom, double tHeatRoom, double tIn, double tHeat)
        => (tInRoom - tHeatRoom) / (tIn - tHeat);

    /* ---- тёплый период ---- */

    private static readonly Dictionary<string, string> WarmAlias = new Dictionary<string, string>
    {
        ["алейск"] = "алейская",
        ["лопатка,мыс"] = "мыслопатка",
        ["семлячик"] = "семячик",
        ["кемь"] = "кемьпорт",
        ["джаорэ"] = "джаоре"
    };

    /// <summary>Климат тёплого периода: параметры А/Б с энтальпиями (табл. 6.1 и 16.2 СП 131.13330.2025).</summary>
    public static WarmRecord Warm(string city, string region = null)
    {
        EnsureWarm();
        var c = Norm(city);
        if (WarmAlias.TryGetValue(c, out var alias)) c = alias;
        if (string.IsNullOrEmpty(c)) return null;
        WarmRecord best = null;
        foreach (var r in _warm)
        {
            var n = Norm(r.City);
            if (n == c && (region == null || Norm(r.Region) == Norm(region))) { best = r; break; }
            if (best == null && n == c) best = r;
        }
        if (best == null)
            foreach (var r in _warm)
                if (Norm(r.City).StartsWith(c, StringComparison.Ordinal)) { best = r; break; }
        if (best == null) return null;
        var o = best;
        var p = o.P != 0 ? o.P * 100 : 101300;
        o.PPa = p;
        o.TA = o.T95;
        o.TB = o.T98;
        o.DA = Psychrometrics.D(o.T95, o.Rh15, p);
        o.IA = Psychrometrics.I(o.T95, o.DA);
        var dB = Psychrometrics.D(o.T98, o.Rh15, p);
        ComputeWarm(o, dB);
        return o;
    }

    private static void ComputeWarm(WarmRecord o, double dB)
    {
        o.IB = o.I98 ?? Psychrometrics.I(o.T98, dB);
        o.DB = o.D98 ?? dB;
        o.IBSource = o.I98 != null
            ? "СП 131.13330.2025, табл. 16.2"
            : "расчёт по t0,98 и φ в 15 ч (табл. 6.1)";
    }

    /* ---- загрузка таблиц ---- */

    private static void Ensure()
    {
        if (_records != null) return;
        lock (typeof(Climate))
        {
            if (_records != null) return;
            var list = new List<Record>();
            foreach (var row in CalcData.Climate.RootElement.EnumerateArray())
            {
                var e = row;
                list.Add(new Record
                {
                    Region = e[0].GetString(),
                    City = e[1].GetString(),
                    T1_98 = N(e, 2), T1_92 = N(e, 3),
                    T5_98 = N(e, 4), T5_92 = N(e, 5),
                    T094 = N(e, 6), Tmin = N(e, 7), Ampl = N(e, 8),
                    Z0 = N(e, 9), T0 = N(e, 10),
                    Z8 = N(e, 11), T8 = N(e, 12),
                    Z10 = N(e, 13), T10 = N(e, 14),
                    Rh = N(e, 15), Rh15 = N(e, 16), Prec = N(e, 17),
                    Wdir = e[18].ValueKind == JsonValueKind.String ? e[18].GetString() : string.Empty,
                    Vmax = N(e, 19), Vavg = N(e, 20)
                });
            }
            _records = list;
        }
    }

    private static double N(JsonElement row, int index)
        => index < row.GetArrayLength() && row[index].ValueKind == JsonValueKind.Number ? row[index].GetDouble() : 0;

    private static void EnsureWarm()
    {
        if (_warm != null) return;
        lock (typeof(Climate))
        {
            if (_warm != null) return;
            var list = new List<WarmRecord>();
            foreach (var row in CalcData.Warm.RootElement.EnumerateArray())
            {
                var e = row;
                list.Add(new WarmRecord
                {
                    Region = e[0].GetString(),
                    City = e[1].GetString(),
                    P = W(e, 2),
                    T95 = W(e, 3),
                    T98 = W(e, 4),
                    Tmax = W(e, 5),
                    Tabs = W(e, 6),
                    Ampl = W(e, 7),
                    Rh = W(e, 8),
                    Rh15 = W(e, 9),
                    Prec = W(e, 10),
                    Pday = W(e, 11),
                    Wdir = e[12].ValueKind == JsonValueKind.String ? e[12].GetString() : string.Empty,
                    Vmin = W(e, 13),
                    I98 = e[14].ValueKind == JsonValueKind.Null ? (double?)null : e[14].GetDouble(),
                    D98 = e[15].ValueKind == JsonValueKind.Null ? (double?)null : e[15].GetDouble()
                });
            }
            _warm = list;
        }
    }

    private static double W(JsonElement row, int index)
        => index < row.GetArrayLength() && row[index].ValueKind == JsonValueKind.Number ? row[index].GetDouble() : 0;

    private static string LowerE(string s)
        => (s ?? string.Empty).ToLowerInvariant().Replace('ё', 'е');

    private static string LowerNoSpaces(string s)
        => LowerE(s).Replace(" ", string.Empty);

    private static string Norm(string s)
        => LowerE(s).Replace(" ", string.Empty).Replace("-", string.Empty);
}
