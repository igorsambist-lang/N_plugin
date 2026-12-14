using System;
using System.Collections.Generic;
using System.Text.Json;

namespace NPlugin.Core.Calc;

/// <summary>
/// Холод: теплопоступления по часам суток, подбор фанкойлов, мощность чиллера.
/// Методики: 'course' — упрощённая (HeatGain); 'detailed' — почасовая по «Справочнику проектировщика.
/// Вентиляция и кондиционирование воздуха», ч. 3, кн. 1 (1992), п. 2.3.
/// </summary>
public static class Cooling
{
    private static readonly string[] Ori = { "С", "СВ", "В", "ЮВ", "Ю", "ЮЗ", "З", "СЗ" };
    private static readonly string[] Before = { "С", "СВ", "В", "ЮВ", "Ю", "ЮЗ", "З", "СЗ", "Г" };
    private static readonly string[] After = { "С", "СЗ", "З", "ЮЗ", "Ю", "ЮВ", "В", "СВ", "Г" };

    /// <summary>Табл. 2.2 Справочника: теплота и влага, выделяемые взрослым мужчиной (Вт, г/ч) при t 10…35 °C.</summary>
    private static readonly double[] Pt = { 10, 15, 20, 25, 30, 35 };

    public class PeopleWork
    {
        public string Name;
        public double[] S, T, W;
    }

    public static readonly Dictionary<string, PeopleWork> PeopleTable = new Dictionary<string, PeopleWork>
    {
        ["rest"] = new PeopleWork { Name = "в состоянии покоя", S = new[] { 140.0, 120, 90, 60, 40, 10 }, T = new[] { 165.0, 145, 120, 95, 95, 95 }, W = new[] { 30.0, 30, 40, 50, 75, 115 } },
        ["light"] = new PeopleWork { Name = "лёгкая работа", S = new[] { 150.0, 120, 100, 65, 40, 5 }, T = new[] { 180.0, 160, 150, 145, 145, 145 }, W = new[] { 40.0, 55, 75, 115, 150, 200 } },
        ["medium"] = new PeopleWork { Name = "работа средней тяжести", S = new[] { 165.0, 135, 105, 70, 40, 5 }, T = new[] { 215.0, 210, 205, 200, 200, 200 }, W = new[] { 70.0, 110, 140, 185, 230, 280 } },
        ["heavy"] = new PeopleWork { Name = "тяжёлая работа", S = new[] { 200.0, 165, 130, 95, 50, 10 }, T = new[] { 290.0, 290, 290, 290, 290, 290 }, W = new[] { 135.0, 185, 240, 295, 355, 415 } }
    };

    public class PeopleInput
    {
        public double? Men, Women, Kids, N;
        public string Work;   // 'rest' | 'light' | 'medium' | 'heavy'
    }

    public class PeopleResult
    {
        public double N, Sens, Lat, Total, W;
    }

    /// <summary>Люди: женщины 0,85, дети 0,75 от значений для мужчин (примечание к табл. 2.2).</summary>
    public static PeopleResult People(PeopleInput p, double t)
    {
        p = p ?? new PeopleInput();
        var w = PeopleTable.TryGetValue(p.Work ?? "light", out var ww) ? ww : PeopleTable["light"];
        var n = (p.Men ?? 0) + 0.85 * (p.Women ?? 0) + 0.75 * (p.Kids ?? 0) + (p.N ?? 0);
        var s = OvMath.Interp(Pt, w.S, t) * n;
        var tot = OvMath.Interp(Pt, w.T, t) * n;
        return new PeopleResult { N = n, Sens = s, Lat = Math.Max(0, tot - s), Total = tot, W = OvMath.Interp(Pt, w.W, t) * n };
    }

    /// <summary>Табл. 2.4–2.5: Kотн и R окон (ориентировочные значения).</summary>
    public class WindowKind
    {
        public string Id, Name;
        public double Kotn, R, Tau2;
    }

    public static readonly List<WindowKind> Windows = new List<WindowKind>
    {
        new WindowKind { Id = "single", Name = "Одинарное остекление 4–6 мм", Kotn = 0.95, R = 0.17, Tau2 = 0.8 },
        new WindowKind { Id = "double", Name = "Двойное остекление 4–6 мм", Kotn = 0.8, R = 0.34, Tau2 = 0.8 },
        new WindowKind { Id = "triple", Name = "Тройное остекление 4–6 мм / двухкамерный стеклопакет", Kotn = 0.69, R = 0.52, Tau2 = 0.8 },
        new WindowKind { Id = "wood2", Name = "Двойные раздельные деревянные переплёты", Kotn = 0.8, R = 0.42, Tau2 = 0.65 },
        new WindowKind { Id = "pvc", Name = "Стеклопакет в ПВХ/металлическом переплёте", Kotn = 0.69, R = 0.54, Tau2 = 0.9 }
    };

    /// <summary>Ориентация по азимуту нормали (0 — север, по часовой).</summary>
    public static string Orient(double az)
    {
        var a = ((az % 360) + 360) % 360;
        return Ori[(int)Math.Round(a / 45) % 8];
    }

    /* Солнечная радиация (табл. 2.3 Справочника), данные — solar.json */
    private static double[] ParseCell(string cell)
    {
        var k = cell.IndexOf('/');
        if (k < 0) return new[] { 0.0, 0.0 };
        var a = cell.Substring(0, k);
        var b = cell.Substring(k + 1);
        return new[]
        {
            a == "-" || a == "" ? 0 : double.Parse(a, System.Globalization.CultureInfo.InvariantCulture),
            b == "-" || b == "" ? 0 : double.Parse(b, System.Globalization.CultureInfo.InvariantCulture)
        };
    }

    private static string[] RowFor(double lat, int s)
    {
        if (!CalcData.Solar.RootElement.TryGetProperty(((int)lat).ToString(), out var table))
            return null;
        foreach (var row in table.EnumerateArray())
            if (row[0].GetInt32() == s)
                return row[1].GetString().Split(' ');
        return null;
    }

    private static double[] SolarAt(double lat, string o, int h)
    {
        var s = h < 12 ? h : 23 - h;
        var cols = h < 12 ? Before : After;
        var row = RowFor(lat, s);
        if (row == null) return new[] { 0.0, 0.0 };
        var j = OvMath.LowerIndex(cols, o);
        if (j < 0) return new[] { 0.0, 0.0 };
        return ParseCell(row[j]);
    }

    /// <summary>Солнечная радиация (прямая, рассеянная), Вт/м², за час [h, h+1) истинного солнечного времени (интерполяция по широте).</summary>
    public static (double Direct, double Diffuse) Solar(double lat, object orient, int h)
    {
        var L = CalcData.SolarLat;
        var x = OvMath.Clamp(lat == 0 ? 56 : lat, L[0], L[L.Length - 1]);
        string o;
        if (orient is double az) o = Orient(az);
        else o = (string)orient;
        if (o == "Гор" || o == "горизонт" || o == "H") o = "Г";
        for (var i = 0; i < L.Length - 1; i++)
        {
            if (x >= L[i] && x <= L[i + 1])
            {
                var a = SolarAt(L[i], o, h);
                var b = SolarAt(L[i + 1], o, h);
                var k = (x - L[i]) / (L[i + 1] - L[i]);
                return (a[0] + (b[0] - a[0]) * k, a[1] + (b[1] - a[1]) * k);
            }
        }
        var c = SolarAt(L[L.Length - 1], o, h);
        return (c[0], c[1]);
    }

    /* СП 50.13330.2024, табл. Е.2: средняя суммарная радиация в июле, Вт/м² */
    private static readonly double[] E2Lat = { 36, 38, 40, 42, 44, 46, 48, 50, 52, 54, 56 };
    private static readonly double[] E2Hor = { 344, 334, 333, 334, 331, 329, 328, 328, 329, 329, 327 };
    private static readonly double[] E2West = { 162, 163, 169, 175, 180, 182, 184, 187, 194, 200, 201 };

    public static double IAvg(double lat, string kind)
        => OvMath.Interp(E2Lat, kind == "west" ? E2West : E2Hor, lat == 0 ? 56 : lat);

    /// <summary>αн = 1,16·(5 + 10·√v) по СП 50.13330.2024 (6.9).</summary>
    public static double AlphaOut(double v) => 1.16 * (5 + 10 * Math.Sqrt(Math.Max(1, v == 0 ? 1 : v)));

    /// <summary>Почасовая температура наружного воздуха.</summary>
    public static double TOut(double h, double tMax, double ampl)
        => tMax - 0.5 * ampl * (1 - Math.Cos(2 * Math.PI * (h - 15) / 24));

    public class RoomWindow
    {
        public double A;
        public object Orient;      // string румб или double азимут
        public double? Az;
        public bool Horizontal;
        public double? Kotn, Tau2, R, Kins, Kobl;
    }

    public class RoomSurface
    {
        public double A, R;
        public double? Rho;
    }

    public class RoomInput
    {
        public string Id, Name;
        public double TIn = 24;
        public double F;
        public List<RoomWindow> Windows = new List<RoomWindow>();
        public List<RoomSurface> Walls = new List<RoomSurface>();
        public List<RoomSurface> Roofs = new List<RoomSurface>();
        public PeopleInput People;
        public double LightW, EquipW, OtherW, OtherLat;
        public double[] Hours;      // [h0, h1] пребывания
        public double? Reserve;
        public string Method;       // 'course' — через HeatGain
        public HeatGain.HeatGainInput CourseInput;   // для method = 'course'
    }

    public class HourResult
    {
        public double H, TOut, Solar, Win, Walls, Roofs, People, Light, Equip, Other, Sens, Lat, Total, W;
    }

    public class RoomResult
    {
        public string Id, Name, Method;
        public double TIn, F, Q;
        public List<HourResult> Hours = new List<HourResult>();
        public HourResult Max;
        public PeopleResult PeopleRes;
        public HeatGain.HeatGainResult Raw;
    }

    private static bool InHours(double h, double[] hrs)
    {
        if (hrs == null || hrs.Length < 2) return true;
        var a = hrs[0];
        var b = hrs[1];
        return a <= b ? h >= a && h < b : h >= a || h < b;
    }

    /// <summary>Почасовой расчёт помещения (методика 'detailed').</summary>
    public static RoomResult Room(RoomInput r, double lat = 56, double tOut = 28, double ampl = 10,
        double v = 1, double[] hours = null, double reserve = 1)
    {
        var tIn = r.TIn == 0 ? 24 : r.TIn;
        var tMax = tOut == 0 ? 28 : tOut;
        var A = ampl == 0 ? 10 : ampl;
        var an = AlphaOut(v);
        var iHor = IAvg(lat, "hor");
        var iWest = IAvg(lat, "west");
        var pp = People(r.People, tIn);
        var h0 = 0;
        var h1 = 23;
        if (hours != null && hours.Length == 2) { h0 = (int)hours[0]; h1 = (int)hours[1]; }
        var res = r.Reserve ?? 1;
        if (res == 0) res = 1;
        var outp = new RoomResult { Id = r.Id, Name = r.Name, TIn = tIn, F = r.F, Method = "detailed", PeopleRes = pp };
        HourResult best = null;
        for (var h = h0; h <= h1; h++)
        {
            var tn = TOut(h, tMax, A);
            var qs = 0.0;
            var qw = 0.0;
            var qwall = 0.0;
            var qroof = 0.0;
            foreach (var w in r.Windows)
            {
                var aw = w.A;
                var o = w.Horizontal ? "Г" : (w.Orient as string ?? Orient(w.Az ?? 0));
                var sr = Solar(lat, o, h);
                qs += (sr.Direct * (w.Kins ?? 1) + sr.Diffuse * (w.Kobl ?? 1))
                    * (w.Kotn ?? 0.69) * (w.Tau2 ?? 0.8) * aw;
                qw += aw / (w.R ?? 0.54) * (tn - tIn);
            }
            foreach (var wl in r.Walls)
            {
                var rhoW = wl.Rho ?? 0;
                qwall += wl.A / Math.Max(0.05, wl.R == 0 ? 3 : wl.R) * (tn + rhoW * iWest / an - tIn);
            }
            foreach (var rf in r.Roofs)
            {
                var rhoR = rf.Rho ?? 0.7;
                qroof += rf.A / Math.Max(0.05, rf.R == 0 ? 4 : rf.R) * (tn + rhoR * iHor / an - tIn);
            }
            var occ = InHours(h, r.Hours);
            var qp = occ ? pp.Sens : 0;
            var ql = occ ? pp.Lat : 0;
            var W = occ ? pp.W : 0;
            var qLight = occ ? r.LightW : 0;
            var qEq = occ ? r.EquipW : 0;
            var qOth = r.OtherW;
            var sens = qs + qw + qwall + qroof + qp + qLight + qEq + qOth;
            var lat2 = ql + (occ ? r.OtherLat : 0);
            var it = new HourResult
            {
                H = h, TOut = tn, Solar = qs, Win = qw, Walls = qwall, Roofs = qroof,
                People = qp, Light = qLight, Equip = qEq, Other = qOth,
                Sens = sens * res, Lat = lat2 * res, Total = (sens + lat2) * res, W = W
            };
            outp.Hours.Add(it);
            if (best == null || it.Sens > best.Sens + 1e-9) best = it;
        }
        outp.Max = best;
        outp.Q = best != null && r.F != 0 ? best.Total / r.F : 0;
        return outp;
    }

    /// <summary>Здание: максимум каждого помещения и совпадающий максимум суммы по часам (для чиллера).</summary>
    public static (List<RoomResult> Rooms, double SumOfMax, double Coincident, int? PeakHour) Building(
        List<RoomInput> rooms, double lat = 56, double tOut = 28, double ampl = 10, double v = 1,
        double[] hours = null, double reserve = 1)
    {
        var outp = new List<RoomResult>();
        var sum = new Dictionary<int, double>();
        int? peakH = null;
        var peak = -1e18;
        var sumMax = 0.0;
        foreach (var r in rooms ?? new List<RoomInput>())
        {
            RoomResult res;
            if (r.Method == "course")
            {
                var g = HeatGain.Room(r.CourseInput ?? new HeatGain.HeatGainInput { F = r.F });
                var q = g.Q * 1000;
                res = new RoomResult
                {
                    Id = r.Id, Name = r.Name, Method = "course", Raw = g,
                    Max = new HourResult { Sens = q, Lat = 0, Total = q },
                    Q = r.F != 0 ? q / r.F : 0
                };
            }
            else
            {
                res = Room(r, lat, tOut, ampl, v, hours, reserve);
                foreach (var hh in res.Hours)
                    sum[(int)hh.H] = (sum.TryGetValue((int)hh.H, out var s) ? s : 0) + hh.Total;
            }
            outp.Add(res);
            sumMax += res.Max.Total;
        }
        var courseSum = 0.0;
        foreach (var r in outp)
            if (r.Method == "course") courseSum += r.Max.Total;
        foreach (var kv in sum)
            if (kv.Value > peak) { peak = kv.Value; peakH = kv.Key; }
        return (outp, sumMax, (peakH == null ? 0 : peak) + courseSum, peakH);
    }

    /// <summary>Нагрузка на воздухоохладитель приточной установки: Q = L·ρ·(iн − iпр)/3,6, Вт.</summary>
    public static (double L, double G, double IOut, double ISup, double DOut, double DSup, double Q, double Qsens, double Condensate) FreshAir(
        double l, (double? T, double? Phi, double? I, double? D, double? P) outp2, (double? T, double? Phi, double? D) sup)
    {
        var p = outp2.P ?? 101325;
        if (p == 0) p = 101325;
        var iN = outp2.I ?? Psychrometrics.IByPhi(outp2.T ?? 28, outp2.Phi ?? 50, p);
        var dN = outp2.D ?? Psychrometrics.D(outp2.T ?? 28, outp2.Phi ?? 50, p);
        var tS = sup.T ?? 16;
        var dS = sup.D ?? Math.Min(dN, Psychrometrics.D(tS, sup.Phi ?? 95, p));
        var iS = Psychrometrics.I(tS, dS);
        var rho = Psychrometrics.Rho(tS, p);
        var G = l * rho;
        var Q = Math.Max(0, G * (iN - iS) / 3.6);
        var Qs = Math.Max(0, G * 1.006 * ((outp2.T ?? 28) - tS) / 3.6);
        return (l, G, iN, iS, dN, dS, Q, Math.Min(Q, Qs), Math.Max(0, G * (dN - dS) / 1000));
    }

    /// <summary>Поправки к каталожным данным фанкойлов при 27/19 °C и воде 7/12 °C.</summary>
    public static (double Tot, double Sens) KRoom(double tIn)
    {
        var t = tIn == 0 ? 27 : tIn;
        if (t < 25) return (Math.Max(0.4, 0.82 - 0.07 * (25 - t)), Math.Max(0.5, 0.9 - 0.04 * (25 - t)));
        var kt = new[] { 25.0, 26, 27, 28 };
        var ktot = new[] { 0.82, 0.89, 1.0, 1.11 };
        var ksen = new[] { 0.9, 0.94, 1.0, 1.06 };
        return (OvMath.Interp(kt, ktot, t), OvMath.Interp(kt, ksen, t));
    }

    public class FancoilResult
    {
        public bool Ok;
        public string Note, Catalog, Name, Model, Src;
        public int Units;
        public double L, Qt, Qs, Need, NeedS, Reserve, G, Dp, Gtotal;
        public (double Tot, double Sens) KRoom;
    }

    /// <summary>Подбор фанкойла: Qt, Qs — полная и явная нагрузка помещения, Вт.</summary>
    public static FancoilResult Fancoil(double qt, double qs, string catalog = null, double tIn = 27,
        double reserve = 0.1, int maxUnits = 2, double speedK = 1)
    {
        var cat = EquipmentCatalog.Fancoils.TryGetValue(catalog ?? "rover-rcc", out var c)
            ? c : EquipmentCatalog.Fancoils["rover-rcc"];
        var k = KRoom(tIn);
        var res = reserve;
        var sk = speedK == 0 ? 1 : speedK;
        var maxU = maxUnits == 0 ? 2 : maxUnits;
        EquipmentCatalog.FancoilRow best = null;
        var bestPt = 0.0;
        var bestU = 0;
        for (var u = 1; u <= maxU && best == null; u++)
        {
            foreach (var m in cat.Rows)
            {
                var pt = m.Qt * 1000 * k.Tot * sk;
                var ps = m.Qs * 1000 * k.Sens * sk;
                if (pt * u < qt * (1 + res) - 1e-9 || ps * u < qs * (1 + res) - 1e-9) continue;
                if (best == null || pt < bestPt) { best = m; bestPt = pt; bestU = u; }
            }
        }
        if (best == null)
            return new FancoilResult { Ok = false, Note = "Нет фанкойла нужной мощности в каталоге " + cat.Name + " (до " + maxU + " шт.)" };
        var G = best.G * (bestPt / (best.Qt * 1000));
        var dp = best.Dp * Math.Pow(G / best.G, 2);
        return new FancoilResult
        {
            Ok = true, Catalog = cat.Key, Name = cat.Brand + " " + best.Model, Model = best.Model,
            Units = bestU, L = best.L, Qt = bestPt * bestU, Qs = best.Qs * 1000 * k.Sens * sk * bestU,
            Need = qt, NeedS = qs, Reserve = bestPt * bestU / Math.Max(1, qt) - 1,
            G = G, Dp = dp, Gtotal = G * bestU, KRoom = k, Src = cat.Src
        };
    }

    public class ChillerResult
    {
        public double Q, KW, Dt, G, Gkg, C, Rho, TS, TR;
        public string Fluid, Warn, Src;
        public double TFreeze, Mu;
    }

    /// <summary>Чиллер: суммарная совпадающая нагрузка + воздухоохладители, коэффициент запаса, расход холодоносителя.</summary>
    public static ChillerResult Chiller(double rooms, double fresh, double other, double reserve = 1.1,
        double tS = 7, double tR = 12, double glycol = 0, string glycolKind = "eg")
    {
        var Q = (rooms + fresh + other) * (reserve == 0 ? 1.1 : reserve);
        var tS2 = tS == 0 ? 7 : tS;
        var tR2 = tR == 0 ? 12 : tR;
        var dt = tR2 - tS2;
        if (dt == 0) dt = 5;
        var c = 4.19;
        var rho = 1000.0;
        HeatTransferFluid.FluidProps fl = null;
        if (glycol > 0)
        {
            fl = HeatTransferFluid.Props(glycolKind ?? "eg", glycol, (tS2 + tR2) / 2);
            c = fl.C;
            rho = fl.Rho;
        }
        var G = Q / 1000 / (c * dt) * 3.6 * 1000 / rho;
        var outp = new ChillerResult
        {
            Q = Q, KW = Q / 1000, Dt = dt, G = G, Gkg = G * rho, C = c, Rho = rho,
            TS = tS2, TR = tR2
        };
        if (fl != null)
        {
            outp.Fluid = fl.Name;
            outp.TFreeze = fl.TFreeze;
            outp.Mu = fl.Mu;
            if (fl.Warn != null) outp.Warn = fl.Warn;
            outp.Src = "Свойства раствора: ASHRAE Handbook — Fundamentals, гл. 31 (табл. 4, 5, 8, 9)";
        }
        return outp;
    }
}
