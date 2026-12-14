using System;
using System.Collections.Generic;

namespace NPlugin.Core.Calc;

/// <summary>
/// Подбор канальной приточной (вытяжной) установки из наборных секций: воздушный клапан, фильтр,
/// рекуператор, нагреватель водяной или электрический, охладитель, вентилятор, шумоглушитель.
/// Потери давления секций — по данным производителей; предварительный подбор для проекта.
/// </summary>
public static class AirHandlingUnit
{
    public static readonly double[][] RectSizes = { new[] { 40.0, 20 }, new[] { 50.0, 25 }, new[] { 50.0, 30 }, new[] { 60.0, 30 }, new[] { 60.0, 35 }, new[] { 70.0, 40 }, new[] { 80.0, 50 }, new[] { 90.0, 50 }, new[] { 100.0, 50 } };
    public static readonly double[] RoundSizes = { 100, 125, 160, 200, 250, 315 };
    public const string SrcVertro = "Vertro: технические данные подбора VR24-001462-01 от 04.03.2024 (vertro.ru)";
    public const string SrcKorf = "KORF: каталог «Установки», с. 11 — потери давления чистых фильтров (po-korf.ru)";

    /// <summary>Фильтры: потеря давления чистого фильтра по скорости во фронтальном сечении.</summary>
    public class FilterDef
    {
        public string Name, Cls, Src;
        public double[] Fit;              // [a, b]: dp = a·v^b
        public Dictionary<int, double[]> Round;  // d → [v, dp]
        public double[][] T;              // [v, dp] таблица
    }

    public static readonly Dictionary<string, FilterDef> Filters = new Dictionary<string, FilterDef>
    {
        ["vertro-g3"] = new FilterDef
        {
            Name = "Фильтр кассетный G3 (Vertro FK/FKV3)", Cls = "G", Src = SrcVertro,
            Fit = new[] { 22.7, 1.23 },
            Round = new Dictionary<int, double[]>
            {
                [160] = new[] { 4.14, 24.86 }, [200] = new[] { 2.87, 20.6 }, [250] = new[] { 3.06, 27.35 }
            }
        },
        ["korf-eu3"] = new FilterDef
        {
            Name = "Фильтр кассетный EU3 (KORF)", Cls = "G", Src = SrcKorf,
            T = new[] { new[] { 1.5, 16.7 }, new[] { 2.0, 24.8 }, new[] { 2.5, 34.5 }, new[] { 3.0, 46.1 }, new[] { 3.5, 59 }, new[] { 4.0, 73.6 }, new[] { 4.5, 90 }, new[] { 5.5, 125.1 }, new[] { 6.0, 142 } }
        },
        ["korf-eu4"] = new FilterDef
        {
            Name = "Фильтр кассетный EU4 (KORF)", Cls = "G", Src = SrcKorf,
            T = new[] { new[] { 0.5, 3.5 }, new[] { 1.5, 14.3 }, new[] { 2.0, 21.8 }, new[] { 2.5, 31.5 }, new[] { 3.0, 42.3 }, new[] { 3.5, 54.7 }, new[] { 4.0, 69 }, new[] { 4.5, 84.4 }, new[] { 5.5, 117.3 }, new[] { 6.0, 133 } }
        },
        ["korf-eu5"] = new FilterDef
        {
            Name = "Фильтр карманный EU5 (KORF)", Cls = "F", Src = SrcKorf,
            T = new[] { new[] { 0.5, 4.4 }, new[] { 1.5, 24.3 }, new[] { 2.0, 31.5 }, new[] { 2.5, 42.4 }, new[] { 3.0, 53.3 }, new[] { 3.5, 67.8 }, new[] { 4.0, 84.1 }, new[] { 4.5, 104 }, new[] { 5.5, 147.5 }, new[] { 6.0, 167.5 } }
        },
        ["korf-eu7"] = new FilterDef
        {
            Name = "Фильтр карманный EU7 (KORF)", Cls = "F", Src = SrcKorf,
            T = new[] { new[] { 0.5, 27.9 }, new[] { 1.5, 73.2 }, new[] { 2.0, 100.4 }, new[] { 2.5, 129.4 }, new[] { 3.0, 162 }, new[] { 3.5, 198.3 }, new[] { 4.0, 238.2 }, new[] { 4.5, 281.7 }, new[] { 5.5, 388.6 }, new[] { 6.0, 443 } }
        },
        ["korf-eu9"] = new FilterDef
        {
            Name = "Фильтр карманный EU9 (KORF)", Cls = "F", Src = SrcKorf,
            T = new[] { new[] { 2.0, 118.5 }, new[] { 2.5, 160.2 }, new[] { 3.0, 220 }, new[] { 3.5, 301.6 }, new[] { 4.0, 414 }, new[] { 4.5, 584.4 }, new[] { 5.5, 1075.6 }, new[] { 6.0, 1373 } }
        }
    };

    /// <summary>Конечное сопротивление при испытаниях по EN 779:2012: 250 Па (G), 450 Па (M, F).</summary>
    public static readonly Dictionary<string, double> FinalDp = new Dictionary<string, double> { ["G"] = 250, ["F"] = 450 };

    public class FilterDpResult
    {
        public double Dp;
        public string Name, Cls, Note, Src;
        public double Final;
    }

    public static FilterDpResult FilterDp(string key, double v, bool round = false, double d = 0)
    {
        var f = key != null && Filters.TryGetValue(key, out var ff) ? ff : Filters["vertro-g3"];
        double dp;
        var note = string.Empty;
        if (f.Fit != null)
        {
            if (round && f.Round != null)
            {
                var best = 0;
                var bestD = double.MaxValue;
                foreach (var kv in f.Round)
                    if (Math.Abs(kv.Key - d) < bestD) { bestD = Math.Abs(kv.Key - d); best = kv.Key; }
                var r = f.Round[best];
                dp = r[1] * Math.Pow(v / r[0], f.Fit[1]);
                if (best != d) note = "для Ø" + d + " пересчитано с Ø" + best;
            }
            else dp = f.Fit[0] * Math.Pow(v, f.Fit[1]);
        }
        else
        {
            var xs = new List<double>();
            var ys = new List<double>();
            foreach (var row in f.T)
            {
                xs.Add(row[0]);
                ys.Add(row[1]);
            }
            if (v < xs[0]) dp = ys[0] * Math.Pow(v / xs[0], 1.3);
            else
            {
                dp = OvMath.Interp(xs, ys, v);
                if (v > xs[xs.Count - 1]) note = "скорость выше каталожного диапазона";
            }
        }
        return new FilterDpResult
        {
            Dp = dp, Name = f.Name, Cls = f.Cls, Note = note, Src = f.Src,
            Final = FinalDp.TryGetValue(f.Cls, out var fin) ? fin : 250
        };
    }

    public class SizeResult
    {
        public string Shape;     // 'round' | 'rect'
        public double D;         // мм (круглое)
        public double A, B;      // мм (прямоугольное)
        public string Text;
        public double F;         // м²
        public double V;         // м/с
        public bool Ok;
    }

    /// <summary>Сечение установки: прямоугольное по скорости во фронтальном сечении, круглое — по диаметру присоединения.</summary>
    public static SizeResult Size(double l, string shape = null, string size = null, double vmax = 0)
    {
        var q = l / 3600;
        if (shape == "round")
        {
            var vm = vmax == 0 ? 4.5 : vmax;
            double dsel = 0;
            if (!string.IsNullOrEmpty(size)) dsel = double.Parse(size);
            if (dsel == 0)
                foreach (var d in RoundSizes)
                    if (q / (Math.PI * Math.Pow(d / 1000.0, 2) / 4) <= vm + 1e-9) { dsel = d; break; }
            if (dsel == 0) dsel = RoundSizes[RoundSizes.Length - 1];
            var F = Math.PI * Math.Pow(dsel / 1000.0, 2) / 4;
            return new SizeResult { Shape = "round", D = dsel, Text = dsel.ToString(), F = F, V = q / F, Ok = q / F <= vm + 1e-9 };
        }
        var vmaxR = vmax == 0 ? 2.5 : vmax;
        double[] sel = null;
        if (!string.IsNullOrEmpty(size))
        {
            var parts = size.Split(new[] { '-', '×', 'x', '*' });
            sel = new[] { double.Parse(parts[0]), double.Parse(parts[1]) };
        }
        else
        {
            foreach (var r in RectSizes)
                if (q / (r[0] * r[1] / 1e4) <= vmaxR + 1e-9) { sel = r; break; }
        }
        if (sel == null) sel = RectSizes[RectSizes.Length - 1];
        var fr = sel[0] * sel[1] / 1e4;
        return new SizeResult
        {
            Shape = "rect", A = sel[0] * 10, B = sel[1] * 10, Text = sel[0] + "-" + sel[1],
            F = fr, V = q / fr, Ok = q / fr <= vmaxR + 1e-9
        };
    }

    /* Ступени электрических нагревателей, кВт */
    public static readonly double[] ESteps = { 1.2, 1.8, 2.4, 3, 4.5, 6, 9, 12, 15, 18, 22.5, 24, 27, 30, 36, 45, 54, 60, 72, 90 };

    /* Коэффициент гидравлического сопротивления водяного нагревателя: Δpw = k·Gw^1,75 (кПа, Gw в м³/ч), 2 ряда */
    public static readonly Dictionary<string, double> WaterK = new Dictionary<string, double>
    {
        ["60-30"] = 8.38, ["60-35"] = 2.63, ["70-40"] = 2.45
    };

    /* Шумоглушитель: ζ по скорости во фронтальном сечении */
    public static readonly double[] SilRoundD = { 160, 250, 315 };
    public static readonly double[] SilRoundZ = { 2.14, 2.54, 3.18 };

    public class CoolerOptions
    {
        public double T = 28, Phi, I, D, P, TSup = 16, PhiSup = 95, Rows = 4, Tw1 = 7, Tw2 = 12;
        public string FluidKind;
        public double FluidConc;
        public double? Dp;
    }

    public class RecuperatorOptions
    {
        public double Eps = 0.6, TExh = 20, Dp;
    }

    public class SelectOptions
    {
        public string Kind = "supply";   // 'supply' | 'exhaust'
        public string Shape;
        public string Size;
        public double Vmax;
        public bool Damper = true;
        public string Filter = "vertro-g3";
        public string Filter2;
        public string FilterMode;        // 'clean' | 'mean'
        public string Heater = "water";  // 'water' | 'electric' | 'none'
        public double TOut = -29, TSup = 18;
        public double Eta = 1;
        public double Tw1 = 90, Tw2 = 70, Rows = 2;
        public CoolerOptions Cooler;
        public RecuperatorOptions Recuperator;
        public bool Silencer = true;
        public double Pnet;
        public double Reserve = 1.1;
        public string FanCatalog;
    }

    public class Component
    {
        public string Key, Name, Type, Note, Src;
        public double Dp, DpClean, DpFinal, Q, TAfter, Rows, TIn, TOut, Tw1, Tw2, Gw, Gkg, DpWater, Qsens, Condensate, G;
        public object Fan;
    }

    public class SelectResult
    {
        public double L;
        public string Kind;
        public SizeResult Size;
        public double V;
        public RecuperatorOptions RecuperatorOpts;
        public Component Recuperator;
        public Component Heater;
        public Component Cooler;
        public List<Component> Components = new List<Component>();
        public double DpInternal, Pnet, Ptotal;
        public EquipmentCatalog.FanResult Fan;
        public string Marking;
        public List<string> Notes = new List<string>();
        public List<string> Src = new List<string> { SrcVertro, SrcKorf, "EquipmentCatalog.Fan — каталог вентиляторов" };
    }

    /// <summary>Подбор приточной/вытяжной установки.</summary>
    public static SelectResult Select(double l, SelectOptions opt = null)
    {
        opt = opt ?? new SelectOptions();
        var sup = opt.Kind != "exhaust";
        var sz = Size(l, opt.Shape, opt.Size, opt.Vmax);
        var v = sz.V;
        var round = sz.Shape == "round";
        var pd = 1.2 * v * v / 2;
        var comps = new List<Component>();
        var notes = new List<string>();
        var dpTot = 0.0;
        var res = new SelectResult { L = l, Kind = sup ? "supply" : "exhaust", Size = sz, V = v };

        void Add(Component c)
        {
            comps.Add(c);
            dpTot += c.Dp;
        }

        if (!sz.Ok)
            notes.Add("Скорость в сечении " + OvMath.Round(v, 2) + " м/с больше заданной — выберите больший типоразмер");
        if (opt.Damper)
            Add(new Component
            {
                Key = "damper",
                Name = "Воздушный клапан" + (sup ? " с электроприводом" : string.Empty),
                Dp = (round ? 0.12 : 0.06) * pd,
                Src = SrcVertro
            });
        if (sup || opt.Filter != null)
        {
            var fl = new List<string> { opt.Filter ?? "vertro-g3" };
            if (opt.Filter2 != null) fl.Add(opt.Filter2);
            foreach (var fk in fl)
            {
                var f = FilterDp(fk, v, round, sz.D);
                var dpf = f.Dp;
                if (opt.FilterMode == "mean") dpf = (f.Dp + f.Final) / 2;
                Add(new Component
                {
                    Key = "filter", Name = f.Name, Dp = dpf, DpClean = f.Dp, DpFinal = f.Final,
                    Note = (opt.FilterMode == "mean"
                        ? "среднее между чистым (" + OvMath.Round(f.Dp, 1) + " Па) и конечным (" + f.Final + " Па, EN 779) сопротивлением"
                        : "чистый фильтр") + (f.Note != string.Empty ? "; " + f.Note : string.Empty),
                    Src = f.Src
                });
            }
        }
        var tIn = opt.TOut;
        var tSup = opt.TSup;
        if (sup && opt.Recuperator != null)
        {
            var rc = opt.Recuperator;
            var eps = rc.Eps == 0 ? 0.6 : rc.Eps;
            var tEx = rc.TExh == 0 ? 20 : rc.TExh;
            var tAfter = tIn + eps * (tEx - tIn);
            var c = new Component
            {
                Key = "recuperator",
                Name = "Рекуператор (температурная эффективность " + OvMath.Round(eps * 100, 0) + " %)",
                Dp = rc.Dp != 0 ? rc.Dp : 150,
                TAfter = tAfter,
                Q = AirHeaters.Need(l, tIn, tAfter),
                Note = rc.Dp != 0 ? "потеря давления задана" : "потеря давления 150 Па — ориентировочно, уточните по каталогу",
                Src = "по заданной эффективности"
            };
            Add(c);
            res.Recuperator = c;
            tIn = tAfter;
        }
        if (sup && opt.Heater != "none")
        {
            var Q = AirHeaters.Need(l, tIn, tSup);
            Component h;
            if (opt.Heater == "electric")
            {
                var need = Q / (opt.Eta == 0 ? 1 : opt.Eta);
                double? step = null;
                foreach (var s in ESteps)
                    if (s >= need - 1e-9) { step = s; break; }
                var ze = round && sz.D <= 200 ? 2.0 : 1.0;
                h = new Component
                {
                    Key = "heater", Type = "electric",
                    Name = "Нагреватель электрический " + (step != null ? step + " кВт" : "— мощность больше ряда, составьте из секций"),
                    Q = Q, Dp = ze * pd, TIn = tIn, TOut = tSup,
                    Note = "Q = L·1,2·1,005·Δt/3600; в распечатках Vertro требуемая мощность электронагревателя на 3–4 % выше",
                    Src = SrcVertro
                };
            }
            else
            {
                var tw1 = opt.Tw1 == 0 ? 90 : opt.Tw1;
                var tw2 = opt.Tw2 == 0 ? 70 : opt.Tw2;
                var tm = (tw1 + tw2) / 2;
                var rows = opt.Rows == 0 ? 2 : opt.Rows;
                var gw = Q / (WaterProperties.C * (tw1 - tw2)) * 3600 / WaterProperties.Rho(tm);
                WaterK.TryGetValue(sz.Text, out var kw);
                h = new Component
                {
                    Key = "heater", Type = "water", Name = "Нагреватель водяной " + rows + "-рядный",
                    Q = Q, Rows = rows, TIn = tIn, TOut = tSup, Tw1 = tw1, Tw2 = tw2,
                    Gw = gw, Gkg = gw * WaterProperties.Rho(tm),
                    Dp = 5.82 * Math.Pow(v, 1.62) * rows / 2,
                    DpWater = kw != 0 ? kw * Math.Pow(gw, 1.75) : 0,
                    Note = "Q = L·1,2·1,005·Δt/3600, G = Q/(c·Δt)/ρ; потери по воздуху и воде — аппроксимация распечаток Vertro для 2-рядного нагревателя"
                        + (rows != 2 ? " (пересчитано на " + rows + " ряда пропорционально — уточните)" : string.Empty)
                        + (kw == 0 ? "; потерю по воде для типоразмера " + sz.Text + " возьмите из программы производителя" : string.Empty)
                        + "; хватит ли рядов при заданном графике — проверьте в программе производителя",
                    Src = SrcVertro
                };
            }
            Add(h);
            res.Heater = h;
        }
        if (sup && opt.Cooler != null)
        {
            var co = opt.Cooler;
            var fa = Cooling.FreshAir(l,
                (co.T == 0 ? 28 : co.T, co.Phi, co.I, co.D, co.P),
                (co.TSup == 0 ? 16 : co.TSup, co.PhiSup == 0 ? 95 : co.PhiSup, null));
            var cr = co.Rows == 0 ? 4 : co.Rows;
            var ct1 = co.Tw1 == 0 ? 7 : co.Tw1;
            var ct2 = co.Tw2 == 0 ? 12 : co.Tw2;
            var gc = HeatTransferFluid.Flow(fa.Q, ct2 - ct1, co.FluidKind, co.FluidConc, (ct1 + ct2) / 2);
            var dpc = co.Dp ?? 5.82 * Math.Pow(v, 1.62) * cr / 2 * 1.3;
            var c = new Component
            {
                Key = "cooler", Name = "Охладитель " + cr + "-рядный (" + ct1 + "/" + ct2 + " °C)",
                Q = fa.Q / 1000, Qsens = fa.Qsens / 1000, Condensate = fa.Condensate, G = gc, Dp = dpc,
                TOut = co.TSup == 0 ? 16 : co.TSup,
                Note = co.Dp != null ? "потеря давления задана" : "потеря давления — оценка (по 2-рядному нагревателю, пересчёт на ряды и коэффициент 1,3 на влажный режим), уточните по каталогу",
                Src = "Q = L·ρ·(iн − iпр)/3,6"
            };
            Add(c);
            res.Cooler = c;
        }
        if (opt.Silencer)
        {
            var zs = round ? OvMath.Interp(SilRoundD, SilRoundZ, sz.D) : 5.3;
            Add(new Component { Key = "silencer", Name = "Шумоглушитель", Dp = zs * pd, Src = SrcVertro });
        }
        var pnet = opt.Pnet;
        var ptot = pnet + dpTot;
        var fsz = round ? sz.D.ToString() : sz.A + "×" + sz.B;
        var fan = EquipmentCatalog.Fan(l, ptot, opt.FanCatalog ?? (round ? "teplomash-vkk" : "teplomash-vkp"), opt.Reserve == 0 ? 1.1 : opt.Reserve, fsz);
        if (!fan.Ok && opt.FanCatalog == null && !round)
        {
            var f2 = EquipmentCatalog.Fan(l, ptot, "teplomash-vkpn", opt.Reserve == 0 ? 1.1 : opt.Reserve, fsz);
            if (f2.Ok) fan = f2;
        }
        if (fan.Ok && fan.Size != fsz)
            notes.Add("Вентилятор " + fan.Model + " с присоединением " + (round ? "Ø" : string.Empty) + fan.Size + " мм — нужен переход на сечение установки " + (round ? "Ø" : string.Empty) + fsz + " мм");
        comps.Add(new Component { Key = "fan", Name = fan.Ok ? fan.Name : "Вентилятор не подобран", Dp = 0, Fan = fan });
        res.Components = comps;
        res.DpInternal = dpTot;
        res.Pnet = pnet;
        res.Ptotal = ptot;
        res.Fan = fan;
        var mk = new List<string>();
        foreach (var c in comps)
            mk.Add(c.Key == "fan" ? (fan.Ok ? fan.Model : "вентилятор ?") : (c.Name ?? string.Empty).Split(new[] { " (" }, StringSplitOptions.None)[0]);
        res.Marking = (sup ? "П" : "В") + ": " + (round ? "Ø" + sz.D : sz.Text) + " — " + string.Join(" + ", mk);
        res.Notes = notes;
        res.Notes.Add("Предварительный подбор: потери давления секций — аппроксимация данных производителей; комплектацию проверьте в программе подбора производителя");
        return res;
    }
}
