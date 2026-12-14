using System;
using System.Collections.Generic;
using System.Text.Json;

namespace NPlugin.Core.Calc;

/// <summary>
/// Подбор отопительных приборов: тепловой поток q = q70·(ΔT/70)^n, показатель n — по каталожным q70 и q50
/// (n = ln(q70/q50)/ln(1,4)). Температурный напор — среднеарифметический (EN 442) или среднелогарифмический.
/// </summary>
public static class Radiators
{
    public class Catalog
    {
        public string Key, Brand, Series, Connection, Src;
        public string NamePattern;   // шаблон наименования: "{brand} {series} тип {type} {h}×{L}"
        public List<Row> Rows = new List<Row>();
    }

    public class Row
    {
        public string Type;
        public double H, L;      // высота и длина, мм
        public double Q70, Q60, Q50;
        public double? N;        // заданный показатель степени
        public double? Mass;
        public int Sections;
    }

    /// <summary>Зарегистрированные каталоги (ключ — 'prado', 'rifar', пользовательские).</summary>
    public static readonly Dictionary<string, Catalog> Catalogs = new Dictionary<string, Catalog>();

    static Radiators()
    {
        LoadPrado();
        RifarCatalog();
    }

    /// <summary>Каталог стальных панельных радиаторов Prado Classic (q70/q60/q50, теплоотдача при ΔT = 70/60/50 °C).</summary>
    public static Catalog AddPradoCatalog(double[][] data, string src)
    {
        if (Catalogs.TryGetValue("prado", out var existing)) return existing;
        var rows = new List<Row>();
        foreach (var d in data)
            rows.Add(new Row { Type = d[0].ToString(), H = d[1], L = d[2], Q70 = d[3], Q60 = d[4], Q50 = d[5] });
        var cat = new Catalog
        {
            Key = "prado", Brand = "Prado", Series = "Classic", Connection = "боковое", Src = src,
            NamePattern = "Радиатор стальной панельный Prado Classic тип {type} {h}×{L}", Rows = rows
        };
        Catalogs["prado"] = cat;
        return cat;
    }

    private static void LoadPrado()
    {
        var data = new List<double[]>();
        foreach (var row in CalcData.RadiatorsPrado.RootElement.EnumerateArray())
        {
            var arr = new double[row.GetArrayLength()];
            for (var i = 0; i < arr.Length; i++)
            {
                var el = row[i];
                arr[i] = el.ValueKind == JsonValueKind.String ? double.Parse(el.GetString()) : el.GetDouble();
            }
            data.Add(arr);
        }
        AddPradoCatalog(data.ToArray(), "https://select.ru (официальный дистрибьютор Prado)");
    }

    /// <summary>Секционные биметаллические радиаторы Rifar Base: q70 на секцию, n = 1,3, ширина секции 80 мм.</summary>
    public static Catalog RifarCatalog()
    {
        if (Catalogs.TryGetValue("rifar", out var existing)) return existing;
        var rows = new List<Row>();
        var m = new[] { new[] { 500.0, 197.0 }, new[] { 350.0, 139.0 }, new[] { 200.0, 100.0 } };
        foreach (var mm in m)
            for (var n = 4; n <= 14; n++)
                rows.Add(new Row { Type = "Base " + (int)mm[0], H = mm[0], L = n * 80, Q70 = mm[1] * n, N = 1.3, Sections = n });
        var cat = new Catalog
        {
            Key = "rifar", Brand = "Rifar", Series = "Base", Connection = "боковое",
            Src = "https://rifar.ru/upload/iblock/6ab/21n1j24oqvix15ac6wo98p0ya3zxb0kx/Pasport_BASE-19.08.2025.pdf",
            NamePattern = "Радиатор биметаллический Rifar Base {h}, {sections} секц.", Rows = rows
        };
        Catalogs["rifar"] = cat;
        return cat;
    }

    public static Catalog AddCatalog(string key, Catalog cat)
    {
        cat.Key = key;
        Catalogs[key] = cat;
        return cat;
    }

    public static string NameOf(Catalog cat, Row r)
    {
        if (cat.NamePattern == null) return cat.Brand + " " + r.Type + " " + r.H + "×" + r.L;
        return cat.NamePattern
            .Replace("{brand}", cat.Brand ?? string.Empty)
            .Replace("{series}", cat.Series ?? string.Empty)
            .Replace("{type}", r.Type)
            .Replace("{h}", ((int)r.H).ToString())
            .Replace("{L}", ((int)r.L).ToString())
            .Replace("{sections}", r.Sections.ToString());
    }

    public static double Exponent(Row row)
    {
        if (row.N != null) return row.N.Value;
        if (row.Q70 > 0 && row.Q50 > 0) return Math.Log(row.Q70 / row.Q50) / Math.Log(70.0 / 50);
        return 1.3;
    }

    /// <summary>Температурный напор: method 'log' — среднелогарифмический, иначе среднеарифметический.</summary>
    public static double DeltaT(double tS, double tR, double tIn, string method = null)
    {
        if (method == "log")
        {
            var a = tS - tIn;
            var b = tR - tIn;
            if (a <= 0 || b <= 0) return 0;
            if (Math.Abs(a - b) < 1e-9) return a;
            return (a - b) / Math.Log(a / b);
        }
        return (tS + tR) / 2 - tIn;
    }

    /// <summary>Тепловой поток прибора при напоре dT, Вт; k — общий поправочный коэффициент.</summary>
    public static double Power(Row row, double dT, double k = 1)
    {
        if (dT <= 0) return 0;
        return row.Q70 * Math.Pow(dT / 70, Exponent(row)) * k;
    }

    public class SelectResult
    {
        public bool Ok;
        public int Units;
        public double Need, DT, P1, P, Reserve;
        public string Type, Name, Brand, Catalog, Note;
        public double H, L, Q70, N;
    }

    /// <summary>Подбор прибора: Q — требуемая мощность, Вт.</summary>
    public static SelectResult Select(double q, string catalog = null, string[] types = null, string[] heights = null,
        double tS = 80, double tR = 60, double tIn = 20, string method = null, double k = 1,
        double reserve = 0, double minL = 0, double maxL = 0, double windowL = 0, double minRatio = 0,
        int maxUnits = 3, double pipesQ = 0, double pipesK = 0.9)
    {
        Catalog cat;
        if (catalog != null && Catalogs.TryGetValue(catalog, out var c)) cat = c;
        else if (catalog == "rifar") cat = RifarCatalog();
        else if (!Catalogs.TryGetValue("prado", out cat))
            return new SelectResult { Ok = false, Note = "Каталог не загружен (для Prado вызовите AddPradoCatalog)" };

        var dT = DeltaT(tS, tR, tIn, method);
        var need = q - (pipesK == 0 ? 0.9 : pipesK) * pipesQ;
        var res = reserve;
        var minL2 = minL;
        var maxL2 = maxL == 0 ? 1e9 : maxL;
        if (windowL != 0 && minRatio != 0) minL2 = Math.Max(minL2, windowL * minRatio);
        var maxU = maxUnits == 0 ? 3 : maxUnits;
        Row bestRow = null;
        var bestP = 0.0;
        var bestU = 0;
        if (need <= 0)
            return new SelectResult { Ok = true, Units = 0, Need = need, DT = dT, Note = "Теплопотери покрываются теплоотдачей трубопроводов" };
        for (var u = 1; u <= maxU && bestRow == null; u++)
        {
            var q1 = need / u;
            foreach (var r in cat.Rows)
            {
                if (types != null && types.Length > 0 && OvMath.LowerIndex(types, r.Type) < 0) continue;
                if (heights != null && heights.Length > 0 && OvMath.LowerIndex(heights, r.H.ToString()) < 0) continue;
                if (r.L < minL2 / u - 1e-9 || r.L > maxL2 + 1e-9) continue;
                var P = Power(r, dT, k);
                if (P < q1 * (1 + res) - 1e-9) continue;
                if (bestRow == null || P < bestP - 1e-9 || (Math.Abs(P - bestP) < 1e-9 && r.L < bestRow.L))
                { bestRow = r; bestP = P; bestU = u; }
            }
        }
        if (bestRow == null)
            return new SelectResult { Ok = false, Need = need, DT = dT, Note = "Нет подходящего прибора в каталоге при заданных ограничениях" };
        var total = bestP * bestU;
        return new SelectResult
        {
            Ok = true, Units = bestU, Type = bestRow.Type, H = bestRow.H, L = bestRow.L,
            Q70 = bestRow.Q70, N = Exponent(bestRow), P1 = bestP, P = total,
            Need = need, Reserve = total / need - 1, DT = dT,
            Name = NameOf(cat, bestRow), Brand = cat.Brand, Catalog = cat.Key
        };
    }

    public class CheckResult
    {
        public double P, Need, Reserve, DT;
        public bool Ok;
    }

    /// <summary>Проверка уже установленного прибора.</summary>
    public static CheckResult Check(Row row, double q, double tS = 80, double tR = 60, double tIn = 20,
        string method = null, double k = 1, int units = 1, double reserve = 0)
    {
        var dT = DeltaT(tS, tR, tIn, method);
        var P = Power(row, dT, k) * (units == 0 ? 1 : units);
        return new CheckResult
        {
            P = P, Need = q, Reserve = q > 0 ? P / q - 1 : 0,
            Ok = P >= q * (1 + reserve) - 1e-9, DT = dT
        };
    }

    public class ChainItem
    {
        public string Id;
        public double Q;
        public double? TIn;
        public double? Alpha;
    }

    public class ChainItemResult
    {
        public string Id;
        public double Q, TIn, TOutDev, TAfter, Gdev;
        public SelectResult Sel;
    }

    /// <summary>Однотрубный стояк/ветка: остывание теплоносителя по приборам, подбор каждого по своим температурам.</summary>
    public static (double G, double TS, double TR, List<ChainItemResult> Items) Chain(
        double tS, double? g, double tR, double alpha, double tIn, List<ChainItem> items,
        string catalog = null, double k = 1)
    {
        var sumQ = 0.0;
        foreach (var x in items ?? new List<ChainItem>()) sumQ += x.Q;
        var tS2 = tS == 0 ? 80 : tS;
        var G = g ?? (sumQ / (1.163 * (tS2 - tR)));
        var t = tS2;
        var outp = new List<ChainItemResult>();
        foreach (var it in items ?? new List<ChainItem>())
        {
            var a = it.Alpha ?? alpha;
            if (a == 0) a = 1;
            var q = it.Q;
            var tInW = t;
            var dtDev = q / (1.163 * G * a);
            var tOutDev = tInW - dtDev;
            var tAfter = tInW - q / (1.163 * G);
            var ti = it.TIn ?? tIn;
            var sel = Select(q, catalog: catalog, tS: tInW, tR: tOutDev, tIn: ti == 0 ? 20 : ti, k: k);
            outp.Add(new ChainItemResult
            {
                Id = it.Id, Q = q, TIn = tInW, TOutDev = tOutDev, TAfter = tAfter,
                Gdev = G * a, Sel = sel
            });
            t = tAfter;
        }
        return (G, tS2, t, outp);
    }
}
