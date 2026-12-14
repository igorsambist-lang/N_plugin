using System;
using System.Collections.Generic;

namespace NPlugin.Core.Calc;

/// <summary>
/// Тепловая изоляция воздуховодов по СП 61.13330.2012 (с Изм. № 1).
/// Критерии: конденсация на поверхности (В.2.4, табл. В.4), нормированная плотность теплового потока (табл. 4, 5),
/// температура поверхности (6.7.1), изменение температуры воздуха по длине.
/// </summary>
public static class Insulation
{
    public class Material
    {
        public string Key, Name, Fire, Cover;   // cover: 'low' — металл/фольга, 'high' — окраска, ткань
        public double A, B, Lc;                 // λ = a + b·tm при tm ≥ 20; lc — при 19 °C и ниже
        public double Tmin, Tmax;
        public double[] Th;                     // толщины изоляции, мм
    }

    public static readonly List<Material> Materials = new List<Material>
    {
        new Material { Key = "mw-foil", Name = "Маты минераловатные на синтетическом связующем, 60–80 кг/м³ (фольга)", A = 0.036, B = 0.00022, Lc = 0.035, Tmin = -60, Tmax = 400, Fire = "НГ", Cover = "low", Th = new[] { 20.0, 25, 30, 40, 50, 60, 70, 80, 100 } },
        new Material { Key = "mw-mat", Name = "Маты минераловатные прошивные, 100 кг/м³", A = 0.038, B = 0.00021, Lc = 0.038, Tmin = -180, Tmax = 700, Fire = "НГ", Cover = "high", Th = new[] { 40.0, 50, 60, 70, 80, 90, 100, 120 } },
        new Material { Key = "glass", Name = "Маты из стеклянного штапельного волокна, 50 кг/м³", A = 0.036, B = 0.0002, Lc = 0.037, Tmin = -60, Tmax = 450, Fire = "НГ", Cover = "low", Th = new[] { 20.0, 25, 30, 40, 50, 60, 80, 100 } },
        new Material { Key = "basalt", Name = "Маты из супертонкого базальтового волокна, 40–60 кг/м³", A = 0.032, B = 0.00019, Lc = 0.031, Tmin = -180, Tmax = 700, Fire = "НГ", Cover = "low", Th = new[] { 20.0, 30, 40, 50, 60, 80, 100 } },
        new Material { Key = "rubber", Name = "Вспененный синтетический каучук", A = 0.034, B = 0.0002, Lc = 0.033, Tmin = -60, Tmax = 125, Fire = "Г1–Г3", Cover = "high", Th = new[] { 6.0, 9, 10, 13, 16, 19, 25, 32, 40, 50 } },
        new Material { Key = "pe", Name = "Вспененный полиэтилен, 50 кг/м³", A = 0.035, B = 0.00018, Lc = 0.033, Tmin = -70, Tmax = 70, Fire = "Г1–Г4", Cover = "high", Th = new[] { 5.0, 8, 10, 13, 15, 20, 25, 30 } }
    };

    public static Material Mat(string key)
    {
        foreach (var m in Materials)
            if (m.Key == key) return m;
        return Materials[0];
    }

    public static double Lambda(Material m, double tm) => tm >= 20 ? m.A + m.B * tm : m.Lc;

    /* Табл. В.4: расчётный перепад tв − tп, °C (строки — tв 10…30, столбцы — φ 40…90 %) */
    private static readonly double[] B4T = { 10, 15, 20, 25, 30 };
    private static readonly double[] B4P = { 40, 50, 60, 70, 80, 90 };
    private static readonly double?[][] B4 =
    {
        new double?[] { 13.4, 10.4, 7.8, 5.5, 3.5, 1.6 },
        new double?[] { 14.2, 10.9, 8.1, 5.7, 3.6, 1.7 },
        new double?[] { 14.8, 11.3, 8.4, 5.9, 3.7, 1.8 },
        new double?[] { 15.3, 11.7, 8.7, 6.1, 3.8, 1.9 },
        new double?[] { 15.9, 12.2, 9.0, 6.3, 4.0, 2.0 }
    };

    public static double Dew(double t, double phi)
    {
        var a = 17.625;
        var b = 243.04;
        var g = Math.Log(Math.Max(1, phi) / 100) + a * t / (b + t);
        return b * g / (a - g);
    }

    /// <summary>Расчётный перепад температур tв − tп по табл. В.4 (при φ > 90 % — по точке росы, не менее 0,3 °C).</summary>
    public static double DtCond(double t, double phi)
    {
        if (phi > 90) return Math.Max(0.3, t - Dew(t, phi));
        return OvMath.Interp2(B4T, B4P, B4, Math.Max(10, Math.Min(30, t)), Math.Max(40, phi));
    }

    /* Табл. 4 и 5, строка «плоские поверхности»: нормированная плотность теплового потока, Вт/м² */
    private static readonly double[] QT = { 50, 100, 150, 200, 250, 300, 350, 400, 450, 500, 550, 600 };
    private static readonly double[] Q4 = { 23, 41, 56, 69, 82, 94, 106, 118, 130, 141, 153, 165 };
    private static readonly double[] Q5 = { 26, 46, 63, 78, 92, 105, 119, 132, 145, 158, 171, 190 };

    public static double QNorm(double t, double hours) => OvMath.Interp(QT, hours > 5000 ? Q4 : Q5, t);

    /// <summary>Коэффициент теплоотдачи поверхности: what — 'cond' (В.2.4) или 'heat' (табл. В.2).</summary>
    public static double Alpha(string cover, string what, bool round)
    {
        if (what == "cond") return cover == "low" ? 5 : 7;
        if (round) return cover == "low" ? 7 : 10;
        return cover == "low" ? 8 : 12;
    }

    public class DuctGeom
    {
        public string Shape;   // 'round' | 'rect'
        public double A, B, D; // мм
    }

    public class StateResult
    {
        public double Lambda, Q, QL, Ts;
    }

    /// <summary>Тепловое состояние при толщине δ (м): плотность потока q (Вт/м²), линейная qL (Вт/м), t поверхности.</summary>
    public static StateResult State(DuctGeom d, Material m, double delta, double tw, double te, double alpha)
    {
        var round = d.Shape == "round" || (d.D != 0 && d.A == 0);
        var lam = m.Lc;
        var ts = te;
        var q = 0.0;
        var qL = 0.0;
        for (var i = 0; i < 4; i++)
        {
            lam = Lambda(m, (tw + ts) / 2);
            if (round)
            {
                var di = d.D / 1000;
                var D = di + 2 * delta;
                var rl = (delta > 0 ? Math.Log(D / di) / (2 * Math.PI * lam) : 0) + 1 / (alpha * Math.PI * D);
                qL = (tw - te) / rl;
                q = qL / (Math.PI * D);
                ts = te + q / alpha;
            }
            else
            {
                var a = d.A / 1000;
                var b = d.B / 1000;
                var R = delta / lam + 1 / alpha;
                q = (tw - te) / R;
                ts = te + q / alpha;
                qL = q * (2 * (a + b) + 4 * delta);
            }
        }
        return new StateResult { Lambda = lam, Q = q, QL = qL, Ts = ts };
    }

    private static double? Solve(Func<double, bool> ok, double maxD)
    {
        if (ok(0)) return 0;
        if (!ok(maxD)) return null;
        var lo = 0.0;
        var hi = maxD;
        for (var i = 0; i < 50; i++)
        {
            var mid = (lo + hi) / 2;
            if (ok(mid)) hi = mid; else lo = mid;
        }
        return hi;
    }

    public class DuctCriteria
    {
        public bool Cond = true, Norm = true, Surf = true, Drop = true;
    }

    public class DuctInput
    {
        public string Shape;
        public double A, B, D;
        public double Tw, Te = 20, Phi = 60;
        public string Mat;
        public string Cover;
        public double Hours = 5000;
        public double TsMax;
        public double L, Len, DtMax;   // расход воздуха м³/ч, длина м, доп. Δt °C
        public DuctCriteria Crit = new DuctCriteria();
    }

    public class DuctRow
    {
        public string Name, Note;
        public double? Delta;
    }

    public class DuctResult
    {
        public Material Mat;
        public string Cover;
        public List<DuctRow> Rows = new List<DuctRow>();
        public List<string> Warn = new List<string>();
        public double Req;
        public string By = string.Empty;
        public double DtCond, DewPoint, QNorm;
        public double ReqMm, Thickness;
        public int Layers;
        public StateResult At;
        public double DtAir, DtAir0;
    }

    /// <summary>Подбор толщины изоляции воздуховода по критериям СП 61.</summary>
    public static DuctResult Duct(DuctInput p)
    {
        var m = Mat(p.Mat);
        var cover = p.Cover ?? m.Cover;
        var round = p.Shape == "round" || (p.D != 0 && p.A == 0);
        var tw = p.Tw;
        var te = p.Te == 0 ? 20 : p.Te;
        var phi = p.Phi == 0 ? 60 : p.Phi;
        var crit = p.Crit ?? new DuctCriteria();
        var res = new DuctResult { Mat = m, Cover = cover };
        var maxD = 0.3;
        var geom = new DuctGeom { Shape = p.Shape, A = p.A, B = p.B, D = p.D };
        void Take(string name, double? dl, string note)
        {
            res.Rows.Add(new DuctRow { Name = name, Delta = dl, Note = note ?? string.Empty });
            if (dl != null && dl > res.Req + 1e-9) { res.Req = dl.Value; res.By = name; }
            if (dl == null) res.Warn.Add(name + ": не обеспечивается при толщине до 300 мм.");
        }
        if (crit.Cond && tw < te - 0.1)
        {
            var dt = DtCond(te, phi);
            var aC = Alpha(cover, "cond", round);
            Take("Без конденсата на поверхности (СП 61, В.2.4)",
                Solve(x => te - State(geom, m, x, tw, te, aC).Ts <= dt + 1e-9, maxD),
                "tв − tп ≤ " + OvMath.Round(dt, 1) + " °C (табл. В.4), точка росы " + OvMath.Round(Dew(te, phi), 1) + " °C, α = " + aC);
            res.DtCond = dt;
            res.DewPoint = Dew(te, phi);
        }
        var aH = Alpha(cover, "heat", round);
        var hours = p.Hours == 0 ? 5000 : p.Hours;
        if (crit.Norm && tw >= 50)
        {
            var qn = QNorm(tw, hours);
            var teN = 20.0;
            Take("Нормированная плотность теплового потока (табл. " + (hours > 5000 ? 4 : 5) + ")",
                Solve(x => State(geom, m, x, tw, teN, aH).Q <= qn + 1e-9, maxD),
                "q ≤ " + OvMath.Round(qn, 1) + " Вт/м² при tокр = 20 °C");
            res.QNorm = qn;
        }
        var tsMax = p.TsMax == 0 ? 40 : p.TsMax;
        if (crit.Surf && tw > tsMax)
            Take("Температура поверхности ≤ " + tsMax + " °C (СП 61, 6.7.1)",
                Solve(x => State(geom, m, x, tw, te, aH).Ts <= tsMax + 1e-9, maxD), string.Empty);
        var L = p.L;
        var l = p.Len;
        var dtMax = p.DtMax;
        if (crit.Drop && L > 0 && l > 0 && dtMax > 0 && Math.Abs(tw - te) > 0.5)
        {
            var G = L * 1.2 / 3600;
            const double c = 1005;
            Take("Изменение температуры воздуха ≤ " + OvMath.Round(dtMax, 1) + " °C на " + OvMath.Round(l, 1) + " м",
                Solve(x => Math.Abs(State(geom, m, x, tw, te, aH).QL) * l / (G * c) <= dtMax + 1e-9, maxD), string.Empty);
        }
        if (tw > m.Tmax) res.Warn.Add("Температура воздуха выше допустимой для материала (" + m.Tmax + " °C).");
        if (tw < m.Tmin) res.Warn.Add("Температура воздуха ниже допустимой для материала (" + m.Tmin + " °C).");
        if (m.Fire != "НГ") res.Warn.Add("Материал горючий (" + m.Fire + "): для транзитных участков и систем противодымной вентиляции проверьте требования СП 7.13130.");
        var mm = res.Req * 1000;
        double? pick = null;
        foreach (var t in m.Th)
            if (t >= mm - 0.05) { pick = t; break; }
        if (res.Req <= 0) pick = 0;
        if (pick == null)
        {
            var mx = m.Th[m.Th.Length - 1];
            var n = (int)Math.Ceiling(mm / mx);
            pick = n * mx;
            res.Layers = n;
            res.Warn.Add("Нужно " + n + " слоя по " + mx + " мм.");
        }
        res.ReqMm = mm;
        res.Thickness = pick.Value;
        var st = State(geom, m, pick.Value / 1000, tw, te, aH);
        var stC = State(geom, m, pick.Value / 1000, tw, te, Alpha(cover, "cond", round));
        var st0 = State(geom, m, 0, tw, te, aH);
        res.At = new StateResult
        {
            Ts = tw < te ? stC.Ts : st.Ts,
            Q = st.Q, QL = st.QL, Lambda = st.Lambda
        };
        res.DtAir0 = 0;
        if (L > 0 && l > 0)
        {
            res.DtAir = Math.Abs(st.QL) * l / (L * 1.2 / 3600 * 1005);
            res.DtAir0 = Math.Abs(st0.QL) * l / (L * 1.2 / 3600 * 1005);
        }
        return res;
    }
}
