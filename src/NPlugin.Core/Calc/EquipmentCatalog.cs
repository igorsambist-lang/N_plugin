using System;
using System.Collections.Generic;

namespace NPlugin.Core.Calc;

/// <summary>
/// Каталоги производителей: терморегуляторы и балансировочные клапаны с заводскими настройками,
/// решётки, огнезадерживающие клапаны, дроссель-клапаны, вентиляторы, фанкойлы.
/// Значения — из технических описаний производителей (ссылка Src у каждого каталога).
/// Пользователь может добавить свой каталог (Add).
/// </summary>
public static class EquipmentCatalog
{
    public class Valve
    {
        public string Key;
        public string Brand;
        public string Name;
        public double Dn;
        public string Type = "thermostatic";   // 'thermostatic' | 'balancing'
        public string Family;
        public double[] Pos;                   // число оборотов (балансировочные)
        public string[] Settings;              // позиции настройки (термостатические)
        public double[] Kv;
        public double Kvs;
        public double Step = 1;
        public double DpMax;
        public string Src;
    }

    public class ValveFamily
    {
        public string Key;
        public string Brand;
        public string Name;
        public List<string> Keys = new List<string>();
        public string Src;
    }

    public static readonly Dictionary<string, Valve> Valves = new Dictionary<string, Valve>();
    public static readonly Dictionary<string, ValveFamily> ValveFamilies = new Dictionary<string, ValveFamily>();

    private static readonly double[] Turns = { 0.5, 1, 1.5, 2, 2.5, 3, 3.5, 4 };

    static EquipmentCatalog()
    {
        Valves["danfoss-ra-n15"] = new Valve
        {
            Key = "danfoss-ra-n15", Brand = "Danfoss", Name = "Клапан терморегулятора Danfoss RA-N 15 (RTR-N 15)", Dn = 15,
            Settings = new[] { "1", "2", "3", "4", "5", "6", "7", "N" },
            Kv = new[] { 0.04, 0.09, 0.16, 0.25, 0.36, 0.43, 0.52, 0.73 }, Kvs = 0.9, Step = 0.5, DpMax = 60000,
            Src = "https://assets.danfoss.com/documents/latest/107408/AI007486404559ru-000501.pdf"
        };
        Valves["danfoss-rtr-n20"] = new Valve
        {
            Key = "danfoss-rtr-n20", Brand = "Danfoss", Name = "Клапан терморегулятора Danfoss RTR-N 20/25", Dn = 20,
            Settings = new[] { "1", "2", "3", "4", "5", "6", "7", "N" },
            Kv = new[] { 0.10, 0.15, 0.17, 0.26, 0.35, 0.46, 0.73, 1.04 }, Kvs = 1.4, Step = 0.5, DpMax = 60000,
            Src = "https://assets.danfoss.com/documents/latest/44292/AI327838029508ru-RU0101.pdf"
        };
        Valves["heimeier-vexact2"] = new Valve
        {
            Key = "heimeier-vexact2", Brand = "IMI Heimeier", Name = "Термостатический клапан IMI Heimeier V-exact II DN 10/15/20", Dn = 15,
            Settings = new[] { "1", "2", "3", "4", "5", "6", "7", "8" },
            Kv = new[] { 0.049, 0.090, 0.150, 0.265, 0.330, 0.470, 0.590, 0.670 }, Kvs = 0.86, Step = 0.125, DpMax = 100000,
            Src = "https://assets.imi-hydronic.com/Documents/Catalogues/English_International/PDF_low/V-exact_II_EN_low.pdf"
        };
        Valves["oventrop-av9"] = new Valve
        {
            Key = "oventrop-av9", Brand = "Oventrop", Name = "Термостатический клапан Oventrop AV 9 DN 15", Dn = 15,
            Settings = new[] { "1", "2", "3", "4", "5", "6", "7", "8", "9" },
            Kv = new[] { 0.05, 0.09, 0.14, 0.20, 0.26, 0.32, 0.43, 0.57, 0.67 }, Kvs = 0.67, Step = 0.25, DpMax = 100000,
            Src = "https://www.oventrop.com/Pools/Files/hbtd/ru/db_1183763_ru_pdf_408a4d9b-8511-4b0a-9826-403c35aa4783.pdf"
        };
        AddBalancing("imi-stad-d", "IMI TA", "Балансировочный клапан IMI TA STAD-D",
            "https://assets.imi-hydronic.com/Documents/Catalogues/English_International/PDF_low/STAD-D_EN_low.pdf", Turns,
            new Dictionary<double, double[]>
            {
                [15] = new[] { 0.136, 0.226, 0.347, 0.618, 0.931, 1.46, 2.07, 2.56 },
                [20] = new[] { 0.533, 0.781, 1.22, 1.95, 2.71, 3.71, 4.51, 5.39 },
                [25] = new[] { 0.599, 1.03, 2.13, 3.64, 5.26, 6.65, 7.79, 8.59 },
                [32] = new[] { 1.19, 2.09, 3.36, 5.22, 7.77, 9.82, 11.9, 14.2 },
                [40] = new[] { 1.89, 3.4, 4.74, 6.25, 9.16, 12.8, 16.2, 19.3 },
                [50] = new[] { 2.62, 4.1, 6.76, 11.4, 15.8, 21.5, 27.0, 32.3 }
            }, 200000);
        AddBalancing("imi-stad", "IMI TA", "Балансировочный клапан IMI TA STAD (выпуск до 06.2018)",
            "https://assets.imi-hydronic.com/Documents/Achive_www/Balancing_Valves/Manual_balancing_valves/old_STAD_EN_up_to_2018-06.pdf", Turns,
            new Dictionary<double, double[]>
            {
                [15] = new[] { 0.127, 0.212, 0.314, 0.571, 0.877, 1.38, 1.98, 2.52 },
                [20] = new[] { 0.511, 0.757, 1.19, 1.9, 2.8, 3.87, 4.75, 5.7 },
                [25] = new[] { 0.6, 1.03, 2.1, 3.62, 5.3, 6.9, 8.0, 8.7 },
                [32] = new[] { 1.14, 1.9, 3.1, 4.66, 7.1, 9.5, 11.8, 14.2 },
                [40] = new[] { 1.75, 3.3, 4.6, 6.1, 8.8, 12.6, 16.0, 19.2 },
                [50] = new[] { 2.56, 4.2, 7.2, 11.7, 16.2, 21.5, 26.5, 33.0 }
            }, 200000);
        AddBalancing("danfoss-msv-bd", "Danfoss", "Ручной балансировочный клапан Danfoss MSV-BD",
            "https://assets.danfoss.com/documents/latest/317591/AI144986479776en-011303.pdf",
            new Dictionary<double, double[]>
            {
                [15] = Range(0, 5.7, 0.1),
                [20] = Range(0, 5.2, 0.1),
                [25] = Range(0, 6.2, 0.1),
                [32] = Range(0, 4.3, 0.1)
            },
            new Dictionary<double, double[]>
            {
                [15] = new[] { 0.1, 0.11, 0.12, 0.13, 0.14, 0.16, 0.19, 0.21, 0.24, 0.27, 0.29, 0.32, 0.35, 0.38, 0.41, 0.44, 0.48, 0.51, 0.55, 0.59, 0.63, 0.67, 0.71, 0.75, 0.8, 0.84, 0.88, 0.93, 0.97, 1.02, 1.06, 1.1, 1.14, 1.19, 1.23, 1.28, 1.34, 1.4, 1.46, 1.52, 1.59, 1.66, 1.74, 1.82, 1.91, 2.0, 2.12, 2.23, 2.33, 2.43, 2.53, 2.61, 2.7, 2.77, 2.84, 2.9, 2.95, 3.0 },
                [20] = new[] { 0.13, 0.15, 0.19, 0.24, 0.3, 0.37, 0.45, 0.53, 0.61, 0.68, 0.76, 0.84, 0.92, 0.99, 1.06, 1.13, 1.21, 1.28, 1.35, 1.43, 1.5, 1.59, 1.67, 1.76, 1.86, 1.96, 2.07, 2.19, 2.31, 2.44, 2.58, 2.72, 2.87, 3.03, 3.19, 3.36, 3.53, 3.7, 3.87, 4.05, 4.23, 4.4, 4.58, 4.75, 4.91, 5.07, 5.22, 5.37, 5.51, 5.64, 5.77, 5.88, 6.0 },
                [25] = new[] { 0.33, 0.44, 0.53, 0.61, 0.68, 0.74, 0.79, 0.85, 0.91, 0.96, 1.03, 1.09, 1.16, 1.24, 1.32, 1.41, 1.5, 1.6, 1.7, 1.8, 1.91, 2.03, 2.15, 2.26, 2.39, 2.51, 2.64, 2.76, 2.89, 3.02, 3.15, 3.28, 3.41, 3.54, 3.68, 3.81, 3.95, 4.09, 4.24, 4.39, 4.55, 4.71, 4.88, 5.05, 5.23, 5.42, 5.62, 5.83, 6.05, 6.27, 6.51, 6.75, 7.0, 7.26, 7.53, 7.8, 8.06, 8.33, 8.59, 8.84, 9.08, 9.3, 9.5 },
                [32] = new[] { 0.5, 0.75, 0.95, 1.13, 1.29, 1.45, 1.62, 1.8, 1.99, 2.2, 2.42, 2.66, 2.92, 3.19, 3.47, 3.75, 4.05, 4.36, 4.67, 4.98, 5.3, 5.63, 5.97, 6.32, 6.68, 7.06, 7.46, 7.89, 8.34, 8.83, 9.35, 9.92, 10.52, 11.16, 11.85, 12.51, 13.23, 13.98, 14.74, 15.49, 16.23, 16.91, 17.51, 18.0 }
            }, 200000);
    }

    private static double[] Range(double from, double to, double step)
    {
        var n = (int)Math.Round((to - from) / step) + 1;
        var arr = new double[n];
        for (var i = 0; i < n; i++) arr[i] = Math.Round((from + i * step) * 10) / 10;
        return arr;
    }

    private static void AddBalancing(string fam, string brand, string title, string src,
        Dictionary<double, double[]> pos, Dictionary<double, double[]> table, double dpMax)
    {
        var keys = new List<string>();
        foreach (var dn in table.Keys)
        {
            var key = fam + "-" + dn;
            var kv = table[dn];
            var ps = pos.TryGetValue(dn, out var p) ? p : null;
            Valves[key] = new Valve
            {
                Key = key, Brand = brand, Name = title + " DN " + dn, Dn = dn, Type = "balancing",
                Family = fam, Pos = ps, Kv = kv, Kvs = kv[kv.Length - 1], Step = 0.1, DpMax = dpMax, Src = src
            };
            keys.Add(key);
        }
        ValveFamilies[fam] = new ValveFamily { Key = fam, Brand = brand, Name = title + " (DN по расчёту)", Keys = keys, Src = src };
    }

    private static void AddBalancing(string fam, string brand, string title, string src,
        double[] pos, Dictionary<double, double[]> table, double dpMax)
    {
        var posMap = new Dictionary<double, double[]>();
        foreach (var dn in table.Keys) posMap[dn] = pos;
        AddBalancing(fam, brand, title, src, posMap, table, dpMax);
    }

    public class ValveListItem
    {
        public string Key, Name, Type, Src;
        public string[] Settings;
        public double[] Pos, Kv;
        public double Dn;
        public bool Family;
    }

    public static List<ValveListItem> ValveList(bool all = false)
    {
        var outp = new List<ValveListItem>();
        foreach (var kv in Valves)
        {
            var v = kv.Value;
            if (v.Type == "balancing" && !all) continue;
            outp.Add(new ValveListItem
            {
                Key = kv.Key, Name = v.Name, Settings = v.Settings, Pos = v.Pos, Kv = v.Kv,
                Src = v.Src, Type = v.Type, Dn = v.Dn
            });
        }
        foreach (var kv in ValveFamilies)
            outp.Add(new ValveListItem { Key = kv.Key, Name = kv.Value.Name, Type = "balancing", Family = true, Src = kv.Value.Src });
        return outp;
    }

    /// <summary>Клапан по ключу; для семейства — наименьший DN, у которого требуемый Kv ≤ 90 % Kvs.</summary>
    public static Valve ValveGet(string key, double kvReq = 0)
    {
        if (key != null && Valves.TryGetValue(key, out var v)) return v;
        if (key == null || !ValveFamilies.TryGetValue(key, out var fam))
            return Valves["danfoss-ra-n15"];
        Valve best = null;
        foreach (var k in fam.Keys)
        {
            var vv = Valves[k];
            if (kvReq <= 0.9 * vv.Kvs) { best = vv; break; }
        }
        return best ?? Valves[fam.Keys[fam.Keys.Count - 1]];
    }

    /// <summary>Kv клапана при настройке x (позиция 1…n или число оборотов; промежуточные — линейно).</summary>
    public static double KvAt(Valve v, double x)
    {
        if (v.Pos != null) return OvMath.Interp(v.Pos, v.Kv, x);
        var n = v.Kv.Length;
        var i = (int)Math.Floor(x) - 1;
        var f = x - Math.Floor(x);
        if (i < 0) return v.Kv[0];
        if (i >= n - 1) return v.Kv[n - 1];
        return v.Kv[i] + (v.Kv[i + 1] - v.Kv[i]) * f;
    }

    public class ValveSettingResult
    {
        public string Valve, Name, Setting, Unit, Warn;
        public double X, Kv, KvReq, Dn, Dp;
    }

    /// <summary>Настройка клапана под требуемый Kv: ближайшая допустимая позиция с шагом производителя.</summary>
    public static ValveSettingResult ValveSetting(string key, double kvReq, double g = 0)
    {
        var v = ValveGet(key, kvReq);
        var step = v.Step == 0 ? 1 : v.Step;
        double x0, x1;
        if (v.Pos != null) { x0 = v.Pos[0]; x1 = v.Pos[v.Pos.Length - 1]; }
        else { x0 = 1; x1 = v.Kv.Length; }
        var nSteps = (int)Math.Round((x1 - x0) / step);
        double best = -1;
        for (var i = 0; i <= nSteps; i++)
        {
            var x = x0 + i * step;
            if (KvAt(v, x) >= kvReq - 1e-12) { best = x; break; }
        }
        if (best < 0) best = x1;
        if (best > x0 + 1e-9)
        {
            var lo = best - step;
            var kvLo = KvAt(v, lo);
            var kvHi = KvAt(v, best);
            if (Math.Abs(kvLo - kvReq) < Math.Abs(kvHi - kvReq)) best = lo;
        }
        best = Math.Round(best * 1000) / 1000;
        var kvF = KvAt(v, best);
        var gm = g / 1000;
        string label;
        if (v.Pos != null)
        {
            label = OvMath.Round(best, 1).ToString("0.0").Replace('.', ',');
        }
        else
        {
            label = Math.Abs(best - Math.Round(best)) < 1e-9
                ? v.Settings[(int)Math.Round(best) - 1]
                : OvMath.Round(best, 2).ToString("0.##").Replace('.', ',');
        }
        var outp = new ValveSettingResult
        {
            Valve = v.Key, Name = v.Name, Setting = label, X = best, Kv = kvF, KvReq = kvReq, Dn = v.Dn,
            Dp = gm > 0 ? Math.Pow(gm / kvF, 2) * 1e5 : 0
        };
        if (v.Pos != null) outp.Unit = "оборотов маховика";
        if (kvReq < v.Kv[0] * 0.95)
            outp.Warn = "требуемый Kv " + OvMath.Round(kvReq, 3) + " меньше минимального " + v.Kv[0] + " — клапан не погасит избыток давления";
        else if (kvReq > v.Kv[v.Kv.Length - 1] * 1.0001)
            outp.Warn = "требуемый Kv " + OvMath.Round(kvReq, 2) + " больше Kv открытого клапана " + v.Kv[v.Kv.Length - 1] + " — нужен клапан большего DN";
        return outp;
    }

    public class BalanceRing
    {
        public string Id;
        public double G;      // кг/ч
        public double Dp;     // потери кольца без клапана, Па
        public string Valve;  // ключ, необязательно
    }

    public class BalanceRingResult
    {
        public string Id;
        public double G, Dp, DpValveReq, KvReq, Kv, DpValve, Gfact, Dev, Imbalance, Dn;
        public string Setting, Valve, ValveName, Unit, Warn;
    }

    public class BalanceResult
    {
        public List<BalanceRingResult> Rings = new List<BalanceRingResult>();
        public double DpSystem, PumpHead, MaxDeviation, Limit;
        public string Critical;
        public int OverLimit;
        public string Src = "СП 60.13330.2020, п. 6.2.10: настройки арматуры — по гидравлическому расчёту; невязка не более 5 % (попутная) и 15 % (тупиковая), неучтённые потери 10 %";
    }

    /// <summary>Увязка двухтрубной системы клапанами с предварительной настройкой.</summary>
    public static BalanceResult Balance(List<BalanceRing> rings, string valve = null, double dpMinValve = 0,
        double pumpReserve = 1.1, string layout = null)
    {
        var need = 0.0;
        string crit = null;
        foreach (var r in rings ?? new List<BalanceRing>())
        {
            var vk = r.Valve ?? valve ?? "danfoss-ra-n15";
            var fam = ValveFamilies.TryGetValue(vk, out var f) ? f : null;
            double dpV;
            if (fam != null)
                dpV = Math.Max(dpMinValve != 0 ? dpMinValve : 0, 3000);
            else
            {
                var v = ValveGet(vk);
                var kvMax = v.Kv[v.Kv.Length - 1];
                var gm = r.G / 1000;
                dpV = Math.Pow(gm / kvMax, 2) * 1e5;
                if (dpMinValve != 0) dpV = Math.Max(dpV, dpMinValve);
            }
            var tot = r.Dp + dpV;
            if (tot > need) { need = tot; crit = r.Id; }
        }
        var outp = new List<BalanceRingResult>();
        var worst = 0.0;
        foreach (var rr in rings ?? new List<BalanceRing>())
        {
            var key = rr.Valve ?? valve ?? "danfoss-ra-n15";
            var dpReq = Math.Max(0, need - rr.Dp);
            var gm2 = rr.G / 1000;
            var vv = ValveGet(key, dpReq > 0 ? gm2 / Math.Sqrt(dpReq / 1e5) : 0);
            var kvReq = dpReq > 0 ? gm2 / Math.Sqrt(dpReq / 1e5) : vv.Kv[vv.Kv.Length - 1];
            var s = ValveSetting(key, kvReq, rr.G);
            var gf = rr.G * Math.Sqrt(need / Math.Max(1, rr.Dp + s.Dp));
            var dev = rr.G > 0 ? gf / rr.G - 1 : 0;
            var imb = need > 0 ? 1 - (rr.Dp + s.Dp) / need : 0;
            if (Math.Abs(dev) > Math.Abs(worst)) worst = dev;
            string warn = null;
            if (s.Kv < kvReq * 0.8) warn = "недостаточна пропускная способность клапана";
            else if (vv.DpMax != 0 && s.Dp > vv.DpMax) warn = "перепад на клапане больше допустимого — нужен регулятор перепада на стояке";
            else warn = s.Warn;
            outp.Add(new BalanceRingResult
            {
                Id = rr.Id, G = rr.G, Dp = rr.Dp, DpValveReq = dpReq, KvReq = kvReq,
                Setting = s.Setting, Kv = s.Kv, DpValve = s.Dp, Gfact = gf, Dev = dev,
                Imbalance = imb, Valve = s.Valve, ValveName = s.Name, Dn = s.Dn, Unit = s.Unit ?? string.Empty,
                Warn = warn
            });
        }
        var lim = layout == "reverse" ? 0.05 : 0.15;
        var bad = 0;
        foreach (var r in outp)
            if (Math.Abs(r.Imbalance) > lim + 1e-9) bad++;
        return new BalanceResult
        {
            Rings = outp, DpSystem = need, Critical = crit,
            PumpHead = need * (pumpReserve == 0 ? 1.1 : pumpReserve),
            MaxDeviation = worst, Limit = lim, OverLimit = bad
        };
    }

    /* Решётки Арктос АМН-К / АДН-К: [A, B, Fo, L20, dp20, L25, dp25, L35, dp35, L45, dp45] */
    public class GrilleCatalog
    {
        public string Key, Brand, Name, Src;
        public double[][] Rows;
    }

    public static readonly Dictionary<string, GrilleCatalog> Grilles = new Dictionary<string, GrilleCatalog>
    {
        ["arktos-amn-k"] = new GrilleCatalog
        {
            Key = "arktos-amn-k", Brand = "Арктос", Name = "Решётка Арктос АМН-К",
            Src = "http://www.arktos.ru/detailitem.phtml?item_id=94",
            Rows = new[]
            {
                new[] { 200.0, 100, 0.014, 120, 4, 180, 9, 250, 17, 380, 38 },
                new[] { 300.0, 100, 0.022, 160, 3, 260, 7, 350, 13, 520, 29 },
                new[] { 400.0, 100, 0.030, 200, 2, 350, 7, 460, 13, 700, 29 },
                new[] { 500.0, 100, 0.039, 250, 2, 420, 6, 580, 13, 800, 24 },
                new[] { 600.0, 100, 0.047, 280, 2, 450, 5, 680, 12, 900, 21 },
                new[] { 150.0, 150, 0.017, 120, 3, 200, 8, 280, 15, 400, 31 },
                new[] { 300.0, 150, 0.036, 240, 2, 380, 6, 550, 13, 850, 30 },
                new[] { 400.0, 150, 0.049, 300, 2, 500, 6, 750, 13, 1000, 23 },
                new[] { 500.0, 150, 0.063, 380, 2, 600, 5, 900, 12, 1400, 28 },
                new[] { 600.0, 150, 0.076, 440, 2, 700, 5, 1000, 10, 1500, 22 },
                new[] { 700.0, 150, 0.089, 520, 2, 800, 5, 1200, 10, 1800, 23 },
                new[] { 800.0, 150, 0.102, 600, 2, 1000, 5, 1500, 12, 1900, 19 },
                new[] { 200.0, 200, 0.032, 220, 3, 350, 6, 460, 11, 700, 26 },
                new[] { 300.0, 200, 0.050, 300, 2, 500, 6, 750, 12, 1000, 22 },
                new[] { 400.0, 200, 0.069, 400, 2, 650, 5, 900, 10, 1400, 23 },
                new[] { 500.0, 200, 0.087, 480, 2, 800, 5, 1200, 11, 1700, 22 },
                new[] { 600.0, 200, 0.105, 600, 2, 980, 5, 1500, 12, 2000, 20 },
                new[] { 700.0, 200, 0.123, 640, 2, 1050, 4, 1600, 9, 2200, 18 },
                new[] { 800.0, 200, 0.141, 760, 2, 1250, 5, 1800, 9, 2600, 19 },
                new[] { 1000.0, 200, 0.177, 920, 2, 1500, 4, 2000, 7, 3000, 16 },
                new[] { 300.0, 300, 0.079, 400, 1, 650, 4, 1000, 9, 1500, 20 },
                new[] { 400.0, 300, 0.107, 600, 2, 1000, 5, 1400, 10, 1880, 17 },
                new[] { 500.0, 300, 0.139, 750, 2, 1250, 5, 1800, 10, 2500, 19 },
                new[] { 600.0, 300, 0.163, 850, 2, 1400, 4, 2000, 8, 2800, 17 },
                new[] { 700.0, 300, 0.191, 980, 1, 1600, 4, 2200, 7, 3400, 18 },
                new[] { 800.0, 300, 0.219, 1100, 1, 1800, 4, 2500, 7, 3800, 17 },
                new[] { 1000.0, 300, 0.275, 1250, 1, 2000, 3, 3200, 7, 4000, 12 }
            }
        }
    };

    public class GrilleResult
    {
        public bool Ok;
        public string Note, Name, Src;
        public double A, B, Fo, L, Units, V0, Dp, Noise;
    }

    /// <summary>Подбор решётки по расходу L (м³/ч) и допустимому шуму (20/25/35/45 дБА).</summary>
    public static GrilleResult Grille(double l, string catalog = null, double noise = 25, double maxB = 0, int units = 1)
    {
        var cat = Grilles.TryGetValue(catalog ?? "arktos-amn-k", out var c) ? c : Grilles["arktos-amn-k"];
        var col = noise <= 20 ? 3 : noise <= 25 ? 5 : noise <= 35 ? 7 : 9;
        var u = Math.Max(1, units);
        var q = l / u;
        double[] best = null;
        foreach (var r in cat.Rows)
        {
            if (maxB != 0 && r[1] > maxB) continue;
            if (r[col] < q - 1e-9) continue;
            if (best == null || r[0] * r[1] < best[0] * best[1]) best = r;
        }
        if (best == null)
            return new GrilleResult { Ok = false, Note = "Расход " + OvMath.Round(q, 0) + " м³/ч больше табличного для самой большой решётки при " + noise + " дБА — увеличьте число решёток" };
        var dp = best[col + 1] * Math.Pow(q / best[col], 2);
        return new GrilleResult
        {
            Ok = true, Name = cat.Name + " " + best[0] + "×" + best[1],
            A = best[0], B = best[1], Fo = best[2], L = q, Units = u,
            V0 = q / 3600 / best[2], Dp = dp, Noise = noise, Src = cat.Src
        };
    }

    /* Огнезадерживающие клапаны КЛОП-1 (ВИНГС-М) */
    public const string DamperSrc = "https://melder-snab.ru/pdf/klapani/protivopozharnie/vings/klop-1/pasport_protivopozharniy_klapan_klop_1_pryamougolniy.pdf";

    public class DamperZetaResult
    {
        public double Zeta, F, Fkl;
        public string Size, Src;
    }

    private static readonly double[] KlopRD = { 100, 125, 140, 160, 180, 200, 225, 250, 280, 315, 355, 400, 450, 500, 560, 630, 710, 800 };
    private static readonly double[] KlopRZ = { 1.02, 0.86, 0.81, 0.77, 0.84, 1.01, 0.57, 0.40, 0.30, 0.25, 0.20, 0.17, 0.15, 0.13, 0.11, 0.09, 0.07, 0.06 };

    /// <summary>ζ огнезадерживающего клапана КЛОП-1 (размеры округляются вверх до шага 50 мм).</summary>
    public static DamperZetaResult DamperZeta(double A = 0, double B = 0, double D = 0)
    {
        if (D > 0)
        {
            for (var j = 0; j < KlopRD.Length; j++)
                if (KlopRD[j] >= D - 1e-9)
                    return new DamperZetaResult
                    {
                        Zeta = KlopRZ[j],
                        Size = "Ø" + KlopRD[j],
                        F = Math.PI * Math.Pow(KlopRD[j] / 1000.0, 2) / 4,
                        Src = DamperSrc
                    };
            return new DamperZetaResult { Zeta = 0.06, Size = "Ø" + D, Src = DamperSrc };
        }
        var a = Math.Max(A, B);
        var b = Math.Min(A, B);
        a = Math.Max(150, Math.Ceiling(a / 50 - 1e-9) * 50);
        b = Math.Max(150, Math.Ceiling(b / 50 - 1e-9) * 50);
        if (b > 1000) b = 1000;
        var row = KlopRect(b);
        var idx = (int)((a - b) / 50);
        double z;
        if (row != null)
        {
            idx = Math.Min(row.Length - 1, Math.Max(0, idx));
            z = row[idx];
        }
        else z = 0.24;
        return new DamperZetaResult
        {
            Zeta = z,
            Size = a + "×" + b,
            F = a * b / 1e6,
            Fkl = (a - 36) * (b - 63) / 1e6,
            Src = DamperSrc
        };
    }

    private static double[] KlopRect(double b)
    {
        switch ((int)b)
        {
            case 150: return new[] { 5.15, 4.36, 3.92, 3.62, 3.41, 3.26, 3.15, 3.06, 2.99, 2.94, 2.90, 2.86, 2.83, 2.80, 2.78, 2.76, 2.74, 2.72, 2.71, 2.69, 2.68, 2.67, 2.66, 2.65, 2.65, 2.64, 2.63, 2.63 };
            case 200: return new[] { 2.39, 2.14, 1.96, 1.83, 1.73, 1.66, 1.61, 1.56, 1.53, 1.50, 1.47, 1.45, 1.44, 1.42, 1.41, 1.40, 1.38, 1.37, 1.37, 1.36, 1.35, 1.35, 1.34, 1.33, 1.33, 1.32, 1.32 };
            case 250: return new[] { 1.22, 1.11, 1.04, 0.98, 0.93, 0.90, 0.87, 0.85, 0.83, 0.81, 0.80, 0.79, 0.78, 0.77, 0.76, 0.76, 0.75, 0.74, 0.74, 0.73, 0.73, 0.73, 0.72, 0.72, 0.72, 0.71 };
            case 300: return new[] { 0.77, 0.72, 0.67, 0.64, 0.61, 0.59, 0.57, 0.56, 0.55, 0.54, 0.53, 0.52, 0.51, 0.51, 0.50, 0.50, 0.49, 0.49, 0.49, 0.48, 0.48, 0.48, 0.48, 0.47, 0.47 };
            case 350: return new[] { 0.57, 0.53, 0.50, 0.48, 0.46, 0.45, 0.44, 0.43, 0.42, 0.41, 0.40, 0.40, 0.39, 0.39, 0.38, 0.38, 0.38, 0.37, 0.37, 0.37, 0.37, 0.36, 0.36, 0.36 };
            case 400: return new[] { 0.46, 0.44, 0.41, 0.40, 0.38, 0.37, 0.36, 0.36, 0.35, 0.34, 0.34, 0.33, 0.33, 0.32, 0.32, 0.32, 0.32, 0.31, 0.31, 0.31, 0.31, 0.30, 0.30 };
            case 450: return new[] { 0.40, 0.38, 0.36, 0.35, 0.34, 0.33, 0.32, 0.32, 0.31, 0.30, 0.30, 0.30, 0.29, 0.29, 0.29, 0.28, 0.28, 0.28, 0.28, 0.27, 0.27, 0.27 };
            case 500: return new[] { 0.36, 0.34, 0.33, 0.32, 0.31, 0.30, 0.30, 0.29, 0.29, 0.28, 0.28, 0.27, 0.27, 0.27, 0.26, 0.26, 0.26, 0.26, 0.26, 0.25, 0.25 };
            case 550: return new[] { 0.34, 0.32, 0.31, 0.30, 0.29, 0.29, 0.28, 0.27, 0.27, 0.27, 0.26, 0.26, 0.26, 0.25, 0.25, 0.25, 0.25, 0.24, 0.24 };
            case 600: return new[] { 0.32, 0.31, 0.30, 0.29, 0.28, 0.27, 0.27, 0.26, 0.26, 0.26, 0.25, 0.25, 0.25, 0.24, 0.24, 0.24, 0.24 };
            case 650: return new[] { 0.31, 0.30, 0.29, 0.28, 0.27, 0.27, 0.26, 0.26, 0.25, 0.25, 0.25, 0.24, 0.24, 0.24, 0.24 };
            case 700: return new[] { 0.30, 0.29, 0.28, 0.27, 0.27, 0.26, 0.26, 0.25, 0.25, 0.25, 0.24, 0.24, 0.24 };
            case 750: return new[] { 0.29, 0.28, 0.27, 0.27, 0.26, 0.26, 0.25, 0.25, 0.25, 0.24, 0.24 };
            case 800: return new[] { 0.28, 0.27, 0.27, 0.26, 0.26, 0.25, 0.25, 0.25, 0.24 };
            case 850: return new[] { 0.27, 0.27, 0.26, 0.26, 0.25, 0.25, 0.25 };
            case 900: return new[] { 0.26, 0.26, 0.26, 0.25, 0.25 };
            case 950: return new[] { 0.25, 0.25, 0.25 };
            case 1000: return new[] { 0.24 };
            default: return null;
        }
    }

    /* Дроссель-клапаны */
    public class ThrottleTable
    {
        public string Key, Name, Src;
        public double[] A;
        public double[] Z;
    }

    public static readonly Dictionary<string, ThrottleTable> Throttles = new Dictionary<string, ThrottleTable>
    {
        ["round"] = new ThrottleTable
        {
            Key = "round", Name = "Дроссель-клапан круглый, одна поворотная заслонка",
            A = new[] { 0.0, 5, 10, 15, 20, 25, 30, 40, 50, 60, 65, 70 },
            Z = new[] { 0.19, 0.24, 0.52, 0.90, 1.54, 2.51, 3.91, 10.8, 32.6, 118, 256, 751 },
            Src = "https://ventilatorry.ru/downloads/002r/klapany/klapany.pdf; https://www.kgau.ru/do/content/458.pdf (табл. 4.1); https://mcgillairflow.com/pdf/cas/designAdvisory03.pdf"
        },
        ["rect"] = new ThrottleTable
        {
            Key = "rect", Name = "Дроссель-клапан прямоугольный, одна поворотная заслонка",
            A = new[] { 0.0, 5, 10, 15, 20, 25, 30, 40, 50, 60, 65, 70 },
            Z = new[] { 0.04, 0.28, 0.45, 0.77, 1.34, 2.16, 3.54, 9.30, 24.9, 77.4, 158, 368 },
            Src = "https://ventilatorry.ru/downloads/002r/klapany/klapany.pdf; https://www.kgau.ru/do/content/458.pdf (табл. 4.1); https://mcgillairflow.com/pdf/cas/designAdvisory03.pdf"
        }
    };

    public class DamperSettingResult
    {
        public string Kind, Name, Note, Src, Warn;
        public double Angle, Angle5, Zeta, ZetaReq, Excess, Pd, DpAt5;
    }

    /// <summary>Угол установки дросселя для гашения избытка давления; логарифмическая интерполяция, округление до 5°.</summary>
    public static DamperSettingResult DamperSetting(string kind, double excess, double pd)
    {
        var T = Throttles.TryGetValue(kind ?? "round", out var t) ? t : Throttles["round"];
        var ex = Math.Max(0, excess);
        if (!(pd > 0))
            return new DamperSettingResult { Kind = T.Key, Angle = 0, Angle5 = 0, Zeta = T.Z[0], ZetaReq = T.Z[0], Note = "нет скорости в сечении", Src = T.Src };
        var zr = T.Z[0] + ex / pd;
        var n = T.A.Length;
        if (ex <= 0.5)
            return new DamperSettingResult { Kind = T.Key, Angle = 0, Angle5 = 0, Zeta = T.Z[0], ZetaReq = zr, Excess = ex, Pd = pd, Note = "открыт", Src = T.Src };
        double a;
        if (zr >= T.Z[n - 1]) a = T.A[n - 1];
        else
        {
            a = T.A[n - 1];
            for (var i = 0; i < n - 1; i++)
                if (zr <= T.Z[i + 1])
                {
                    a = T.A[i] + (T.A[i + 1] - T.A[i]) * Math.Log(zr / T.Z[i]) / Math.Log(T.Z[i + 1] / T.Z[i]);
                    break;
                }
        }
        var a5 = Math.Min(T.A[n - 1], Math.Round(a / 5) * 5);
        var outp = new DamperSettingResult
        {
            Kind = T.Key, Name = T.Name, Angle = a, Angle5 = a5, ZetaReq = zr, Excess = ex, Pd = pd, Src = T.Src
        };
        outp.Zeta = OvMath.Interp(T.A, T.Z, a5);
        outp.DpAt5 = (outp.Zeta - T.Z[0]) * pd;
        if (zr > T.Z[n - 1])
            outp.Warn = "избыток " + OvMath.Round(ex, 0) + " Па не гасится дросселем (нужен ζ = " + OvMath.Round(zr, 0) + " > " + T.Z[n - 1] + " при 70°) — уменьшите сечение ответвления или поставьте диафрагму";
        else if (a > 45)
            outp.Note = "угол больше 45° — регулирование грубое и шумное, лучше уменьшить сечение ответвления или поставить диафрагму";
        return outp;
    }

    /// <summary>Предел огнестойкости нормально открытого противопожарного клапана (СП 7.13130.2013, п. 6.22).</summary>
    public static (double EI, string Text, string Src) DamperEI(double rei, double ductEI = 0)
    {
        var r = rei;
        var e = r >= 150 ? 60 : r >= 60 ? 45 : r >= 45 ? 30 : 15;
        if (r == 0 && ductEI != 0) e = Math.Max(15, (int)ductEI);
        return (e, "EI " + e, "СП 7.13130.2013, п. 6.22");
    }

    /* Вентиляторы «Тепломаш» (каталог «Библиотека СОК») */
    public class FanCatalog
    {
        public string Key, Brand, Name, Src;
        public object[][] Rows;   // [модель, размер, L1, P1, L2, P2, N]
    }

    public static readonly Dictionary<string, FanCatalog> Fans = new Dictionary<string, FanCatalog>
    {
        ["teplomash-vkk"] = new FanCatalog
        {
            Key = "teplomash-vkk", Brand = "Тепломаш", Name = "Канальный вентилятор ВКК (круглый)",
            Src = "https://www.c-o-k.ru/library/catalogs/teplomash/36763/134082.pdf",
            Rows = new object[][]
            {
                new object[] { "ВКК-100", 100, 50, 310, 230, 10, 65 }, new object[] { "ВКК-125", 125, 50, 300, 340, 10, 67 },
                new object[] { "ВКК-160", 160, 50, 350, 690, 10, 104 }, new object[] { "ВКК-200", 200, 50, 530, 960, 10, 150 },
                new object[] { "ВКК-250", 250, 50, 550, 1100, 10, 150 }, new object[] { "ВКК-315", 315, 50, 650, 1450, 10, 205 }
            }
        },
        ["teplomash-vkp"] = new FanCatalog
        {
            Key = "teplomash-vkp", Brand = "Тепломаш", Name = "Канальный вентилятор ВКП (прямоугольный)",
            Src = "https://www.c-o-k.ru/library/catalogs/teplomash/36763/134082.pdf",
            Rows = new object[][]
            {
                new object[] { "ВКП 40-20-4D", "400×200", 0, 260, 1200, 0, 330 }, new object[] { "ВКП 50-25-4D", "500×250", 0, 320, 1800, 0, 490 },
                new object[] { "ВКП 50-30-4D", "500×300", 0, 375, 2450, 0, 870 }, new object[] { "ВКП 60-30-4D", "600×300", 0, 450, 3500, 0, 1700 },
                new object[] { "ВКП 60-35-4D", "600×350", 0, 625, 4200, 0, 2200 }, new object[] { "ВКП 70-40-4D", "700×400", 0, 765, 5600, 0, 3500 },
                new object[] { "ВКП 80-50-4D", "800×500", 0, 1000, 6500, 0, 4800 }, new object[] { "ВКП 100-50-6D", "1000×500", 0, 460, 8000, 0, 3500 }
            }
        },
        ["teplomash-vkpn"] = new FanCatalog
        {
            Key = "teplomash-vkpn", Brand = "Тепломаш", Name = "Канальный вентилятор ВКПН (прямоугольный, шумоизолированный)",
            Src = "https://www.c-o-k.ru/library/catalogs/teplomash/36763/134082.pdf",
            Rows = new object[][]
            {
                new object[] { "ВКПН 40-20-2E", "400×200", 0, 650, 1200, 0, 200 }, new object[] { "ВКПН 50-25-2E", "500×250", 0, 745, 1300, 0, 250 },
                new object[] { "ВКПН 50-30-2E", "500×300", 0, 740, 1500, 0, 250 }, new object[] { "ВКПН 60-35-4D", "600×350", 0, 530, 3500, 0, 540 },
                new object[] { "ВКПН 70-40-4D", "700×400", 0, 700, 4900, 0, 810 }, new object[] { "ВКПН 80-50-4D", "800×500", 0, 840, 6600, 0, 1560 },
                new object[] { "ВКПН 100-50-4D", "1000×500", 0, 1150, 13100, 0, 4300 }
            }
        },
        ["teplomash-vkrc"] = new FanCatalog
        {
            Key = "teplomash-vkrc", Brand = "Тепломаш", Name = "Крышный радиальный вентилятор ВКРЦ(М)",
            Src = "https://www.c-o-k.ru/library/catalogs/teplomash/36763/134082.pdf",
            Rows = new object[][]
            {
                new object[] { "ВКРЦ(М)-4", "", 1900, 310, 4000, 100, 550 },
                new object[] { "ВКРЦ(М)-5", "", 4000, 540, 8000, 180, 1500 },
                new object[] { "ВКРЦ(М)-6,3", "", 8000, 830, 16000, 280, 5500 }
            }
        }
    };

    public class FanCurve
    {
        public double A, B;
        public double P(double l) => A - B * l * l;
    }

    public static FanCurve FanCurveFor(object[] row)
    {
        var L1 = Convert.ToDouble(row[2]);
        var P1 = Convert.ToDouble(row[3]);
        var L2 = Convert.ToDouble(row[4]);
        var P2 = Convert.ToDouble(row[5]);
        var b = (P1 - P2) / Math.Max(1, L2 * L2 - L1 * L1);
        return new FanCurve { A = P1 + b * L1 * L1, B = b };
    }

    public class FanResult
    {
        public bool Ok;
        public string Note, Name, Model, Size, Catalog, Src;
        public double L, Preq, Pfan, N;
    }

    /// <summary>Подбор вентилятора: L (м³/ч), P (Па, потери сети). Рабочая точка — в рабочей зоне каталога.</summary>
    public static FanResult Fan(double l, double p, string catalog = null, double reserve = 1.1, string size = null)
    {
        List<string> keys;
        if (catalog != null) keys = new List<string> { catalog };
        else keys = new List<string> { "teplomash-vkk", "teplomash-vkp", "teplomash-vkpn", "teplomash-vkrc" };
        var q = l;
        var pr = p * (reserve == 0 ? 1.1 : reserve);
        object[] bestR = null;
        var bestPf = 0.0;
        FanCatalog bestCat = null;
        var bestMatch = false;
        foreach (var key in keys)
        {
            if (!Fans.TryGetValue(key, out var cat)) continue;
            foreach (var r in cat.Rows)
            {
                var L1 = Convert.ToDouble(r[2]);
                var L2 = Convert.ToDouble(r[4]);
                if (q < L1 - 1e-9 || q > L2 + 1e-9) continue;
                var c = FanCurveFor(r);
                var pf = c.P(q);
                if (pf < pr - 1e-9) continue;
                var match = size != null && Convert.ToString(r[1]) == size;
                if (bestR == null || (match && !bestMatch)
                    || (match == bestMatch && (Convert.ToDouble(r[6]) < Convert.ToDouble(bestR[6])
                        || (Convert.ToDouble(r[6]) == Convert.ToDouble(bestR[6]) && pf < bestPf))))
                { bestR = r; bestPf = pf; bestCat = cat; bestMatch = match; }
            }
        }
        if (bestR == null)
            return new FanResult { Ok = false, L = q, Preq = pr, Note = "Нет вентилятора в каталогах для L = " + OvMath.Round(q, 0) + " м³/ч и P = " + OvMath.Round(pr, 0) + " Па" };
        return new FanResult
        {
            Ok = true, Name = bestCat.Name + " " + bestR[0], Model = Convert.ToString(bestR[0]),
            Size = Convert.ToString(bestR[1]), L = q, Preq = pr, Pfan = bestPf, N = Convert.ToDouble(bestR[6]),
            Catalog = bestCat.Key, Src = bestCat.Src,
            Note = "Характеристика аппроксимирована по двум точкам каталога; проверьте рабочую точку по программе подбора производителя"
        };
    }

    /* Фанкойлы */
    public class FancoilRow
    {
        public string Model;
        public double L, Qt, Qs, G, Dp, Qh;
    }

    public class FancoilCatalog
    {
        public string Key, Brand, Name, Src, Note;
        public List<FancoilRow> Rows = new List<FancoilRow>();
    }

    public static readonly Dictionary<string, FancoilCatalog> Fancoils = new Dictionary<string, FancoilCatalog>
    {
        ["rover-rcc"] = new FancoilCatalog
        {
            Key = "rover-rcc", Brand = "Rover", Name = "Rover RCC (кассетный 2-трубный, 600×600)",
            Src = "https://www.c-o-k.ru/library/catalogs/rover/32679/116405.pdf",
            Rows = new List<FancoilRow>
            {
                new FancoilRow { Model = "RCC 120", L = 530, Qt = 2.9, Qs = 2.4, G = 507, Dp = 7.0, Qh = 7.0 },
                new FancoilRow { Model = "RCC 220", L = 720, Qt = 3.6, Qs = 3.0, G = 614, Dp = 10.2, Qh = 8.6 },
                new FancoilRow { Model = "RCC 530", L = 810, Qt = 5.0, Qs = 3.8, G = 857, Dp = 12.4, Qh = 11.2 },
                new FancoilRow { Model = "RCC 630", L = 960, Qt = 5.5, Qs = 4.3, G = 953, Dp = 15.3, Qh = 12.6 },
                new FancoilRow { Model = "RCC 740", L = 800, Qt = 6.2, Qs = 4.4, G = 1070, Dp = 16.1, Qh = 12.4 },
                new FancoilRow { Model = "RCC 840", L = 950, Qt = 6.9, Qs = 5.0, G = 1192, Dp = 20.0, Qh = 13.9 }
            }
        },
        ["rover-rfc"] = new FancoilCatalog
        {
            Key = "rover-rfc", Brand = "Rover", Name = "Rover Universal RFC (2-трубный, 3 ряда)",
            Src = "https://www.c-o-k.ru/library/catalogs/rover/32679/116405.pdf",
            Rows = new List<FancoilRow>
            {
                new FancoilRow { Model = "RFC 130", L = 370, Qt = 1.5, Qs = 1.3, G = 257, Dp = 13, Qh = 3.7 },
                new FancoilRow { Model = "RFC 230", L = 400, Qt = 2.0, Qs = 1.6, G = 343, Dp = 16, Qh = 4.9 },
                new FancoilRow { Model = "RFC 330", L = 500, Qt = 2.5, Qs = 2.1, G = 429, Dp = 19, Qh = 6.0 },
                new FancoilRow { Model = "RFC 430", L = 550, Qt = 3.0, Qs = 2.3, G = 514, Dp = 21, Qh = 6.7 },
                new FancoilRow { Model = "RFC 530", L = 670, Qt = 3.8, Qs = 2.9, G = 651, Dp = 23, Qh = 8.2 },
                new FancoilRow { Model = "RFC 630", L = 720, Qt = 4.3, Qs = 3.2, G = 737, Dp = 24, Qh = 9.4 },
                new FancoilRow { Model = "RFC 730", L = 1000, Qt = 5.5, Qs = 4.3, G = 943, Dp = 25, Qh = 12.0 },
                new FancoilRow { Model = "RFC 830", L = 1050, Qt = 6.4, Qs = 4.8, G = 1097, Dp = 27, Qh = 13.3 },
                new FancoilRow { Model = "RFC 930", L = 1280, Qt = 7.5, Qs = 5.7, G = 1286, Dp = 29, Qh = 15.5 },
                new FancoilRow { Model = "RFC 1030", L = 1310, Qt = 9.0, Qs = 6.6, G = 1543, Dp = 29, Qh = 18.1 },
                new FancoilRow { Model = "RFC 930P", L = 1450, Qt = 8.1, Qs = 6.2, G = 1389, Dp = 34, Qh = 16.8 },
                new FancoilRow { Model = "RFC 1030P", L = 1500, Qt = 9.8, Qs = 7.3, G = 1680, Dp = 35, Qh = 19.8 },
                new FancoilRow { Model = "RFC 1130P", L = 1910, Qt = 9.6, Qs = 7.6, G = 1646, Dp = 31, Qh = 21.1 },
                new FancoilRow { Model = "RFC 1230P", L = 1940, Qt = 10.7, Qs = 8.4, G = 1834, Dp = 33, Qh = 23.2 }
            }
        },
        ["flakt-qzp"] = new FancoilCatalog
        {
            Key = "flakt-qzp", Brand = "Flakt Woods", Name = "Flakt Woods QZP POWER (горизонтальный канальный, 2-трубный)",
            Src = "https://www.c-o-k.ru/library/instructions/flaktwoods/kondicionery-promyshlennye/21498/72514.pdf",
            Note = "расход воды рассчитан по Q/(c·Δt), Δt = 5 K; нагрев — вода 50 °C, воздух 20 °C",
            Rows = new List<FancoilRow>
            {
                new FancoilRow { Model = "QZP 10", L = 431, Qt = 2.759, Qs = 2.075, G = 474, Dp = 9.5, Qh = 3.228 },
                new FancoilRow { Model = "QZP 20", L = 727, Qt = 4.801, Qs = 3.535, G = 825, Dp = 14.4, Qh = 5.432 },
                new FancoilRow { Model = "QZP 30", L = 1289, Qt = 7.595, Qs = 5.690, G = 1305, Dp = 23.1, Qh = 8.775 },
                new FancoilRow { Model = "QZP 40", L = 1368, Qt = 8.586, Qs = 6.494, G = 1475, Dp = 20.9, Qh = 9.814 },
                new FancoilRow { Model = "QZP 50", L = 2250, Qt = 11.788, Qs = 9.404, G = 2026, Dp = 29.1, Qh = 14.47 },
                new FancoilRow { Model = "QZP 60", L = 3899, Qt = 26.786, Qs = 19.358, G = 4603, Dp = 31.5, Qh = 29.884 },
                new FancoilRow { Model = "QZP 70", L = 7698, Qt = 48.921, Qs = 36.279, G = 8406, Dp = 37.2, Qh = 55.599 }
            }
        }
    };

    public static List<(string Key, string Name, string Src)> FancoilList()
    {
        var outp = new List<(string, string, string)>();
        foreach (var kv in Fancoils) outp.Add((kv.Key, kv.Value.Name, kv.Value.Src));
        return outp;
    }

    /// <summary>Добавить пользовательский каталог.</summary>
    public static void Add(string kind, string key, object cat)
    {
        switch (kind)
        {
            case "fan":
                Fans[key] = (FanCatalog)cat;
                break;
            case "fancoil":
                Fancoils[key] = (FancoilCatalog)cat;
                break;
            case "grille":
                Grilles[key] = (GrilleCatalog)cat;
                break;
            default:
                throw new ArgumentException("Неизвестный вид каталога: " + kind + " (поддерживаются: fan, fancoil, grille)");
        }
    }
}
