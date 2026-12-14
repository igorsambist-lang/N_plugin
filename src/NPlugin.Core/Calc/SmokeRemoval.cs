using System;
using System.Collections.Generic;

namespace NPlugin.Core.Calc;

/// <summary>
/// Противодымная вентиляция по Методическим рекомендациям к СП 7.13130.2013 (ВНИИПО, 2013).
/// Дымоудаление из горящего помещения, коридоров, атриумов, лестничных клеток, лифтовых шахт,
/// подпор в тамбур-шлюзы, компенсирующая подача, сети дымоудаления с учётом подсосов.
/// </summary>
public static class SmokeRemoval
{
    private const double Gg = 9.81;

    /// <summary>Приложение 1 МР: усреднённые параметры пожарной нагрузки [наименование, Qн МДж/кг, Uл м/с, ψ кг/(м²·с)].</summary>
    public static readonly object[][] Loads =
    {
        new object[] { "Здания I и II ст. огнестойкости: мебель + бытовые изделия", 13.8, 0.0108, 0.0145 },
        new object[] { "Здания I и II ст. огнестойкости: мебель + ткани", 14.7, 0.0108, 0.0145 },
        new object[] { "Здания I ст. огнестойкости: мебель + ткани (0,75 + 0,25)", 14.9, 0.0125, 0.0162 },
        new object[] { "Кабинет: мебель + бумага (0,75 + 0,25)", 14.0, 0.042, 0.0129 },
        new object[] { "Помещения, облицованные панелями ДВП", 18.1, 0.0405, 0.013 },
        new object[] { "Административное помещение: мебель + бумага (0,75 + 0,25)", 14.0, 0.022, 0.021 },
        new object[] { "Общественные здания: мебель + линолеум ПВХ (0,9 + 0,1)", 14.0, 0.015, 0.0137 },
        new object[] { "Библиотеки, архивы: книги, журналы на стеллажах", 14.5, 0.0103, 0.011 },
        new object[] { "Сценическая часть зрительных залов: древесина", 13.8, 0.0368, 0.0145 },
        new object[] { "Верхняя одежда: ворс, ткани (шерсть + нейлон)", 23.3, 0.0835, 0.013 },
        new object[] { "Резинотехнические изделия: резина, изделия из нее", 36.0, 0.0184, 0.0112 },
        new object[] { "Окрашенные полы, стены: дерево + краска РХО (0,9 + 0,1)", 14.1, 0.0151, 0.0145 },
        new object[] { "Выставочные залы, мастерские: дерево + ткани + краска", 14.0, 0.0163, 0.0152 },
        new object[] { "Издательства, типографии", 15.4, 0.004, 0.0061 },
        new object[] { "Мебель: дерево + облицовка", 14.4, 0.0154, 0.0135 },
        new object[] { "Промтовары: текстильные изделия", 16.7, 0.0071, 0.0244 },
        new object[] { "Кабельный подвал/лоток: кабели АВВГ + АПВГ", 30.7, 0.0071, 0.0244 },
        new object[] { "Радиоматериалы: полиэтилен, стирол, пропилен, гетинакс", 34.8, 0.0137, 0.0177 },
        new object[] { "Электротехнические материалы: текстолит, карболит", 20.9, 0.0125, 0.0076 },
        new object[] { "Электрокабель АВВГ: ПВХ оболочка + изоляция", 25.0, 0.0071, 0.0244 },
        new object[] { "Электрокабель АПВГ: ПВХ оболочка + полиэтилен", 36.4, 0.0071, 0.0244 },
        new object[] { "Телефонный кабель ТПВ: ПВХ + полиэтилен", 34.6, 0.0062, 0.0085 },
        new object[] { "Лиственные древесные стройматериалы: штабель", 13.8, 0.0585, 0.014 },
        new object[] { "Клееные стройматериалы: фанера", 18.4, 0.0167, 0.0089 }
    };

    /// <summary>Приложение 2 МР: удельная теплоёмкость газа, кДж/(кг·К), T — К.</summary>
    public static double Cp(double T) => 1.3615803 / Math.Pow(1 + Math.Exp(7.0065648 - 0.0053034712 * T), 1 / 20.761095);

    public static double Alpha(double tsm) => 0.01163 * Math.Exp(0.0023 * (tsm - 273));

    public class RoomInput
    {
        public double A, B, H;
        public double? Hsm;        // толщина дымового слоя
        public double? HNZ;        // высота незадымляемой зоны
        public double Fo;          // площадь очага, м²
        public double? Qn;         // низшая теплота сгорания, МДж/кг
        public double Psi;         // удельная массовая скорость выгорания, кг/(м²·с)
        public double? Eta;
        public double? R;
        public double? Qf;         // заданная мощность пожара, кВт
        public double Ta = 20;
        public double? Lsm, Asm;
        public string Formula;     // 'auto' | '7' | '8' | '9'
        public double W;           // ширина струи для (9)
        public double Zg, Hg;      // для (9)
        public double Qr = 15;     // критическая интенсивность излучения, кВт/м²
        public double Disbalance = 0.3;
        public HatchesInput Natural;
    }

    public class HatchesInput
    {
        public double Gsm;         // требуемый расход, кг/с
        public double Tsm;         // К
        public double Ta;          // К
        public double Hsm;
        public double Fpr;         // проходное сечение люка, м²
        public double Mu = 0.64;
        public double? N;
        public double Fa;
        public double Mua = 0.64;
        public double DEdge;
        public double Gamma = 1;
    }

    public class RoomResult
    {
        public double Qf, RQf, Hf, Z, Hsm;
        public string Formula;
        public double Gk, Tk, Cpk, Tsm, DT, AlphaR, Cpsm, RhoSm, RhoA, Gsm, Lsm, WallLen, Asm, Rsafe, TsmC;
        public double? LsmWall;
        public HatchesResult Natural;
        public double Ga, La;
    }

    public class HatchesResult
    {
        public double N, Fsm, G, G1, L, L1, Ratio, D, V1max, DT;
        public bool Ok, PlugOk;
    }

    /// <summary>Естественное дымоудаление через дымовые люки (NFPA 204, как в «КВМ-Люк»).</summary>
    public static HatchesResult Hatches(HatchesInput p)
    {
        var Ta = p.Ta;
        var Tsm = p.Tsm;
        var hsm = p.Hsm;
        var rhoA = 353 / Ta;
        var rhoSm = 353 / Tsm;
        var Fpr = p.Fpr;
        var mu = p.Mu == 0 ? 0.64 : p.Mu;
        var faMu = p.Fa * (p.Mua == 0 ? 0.64 : p.Mua);
        double G(double n)
        {
            var fsm = Fpr * mu * n;
            var num = 2 * rhoA * rhoA * Gg * hsm * Ta * (Tsm - Ta) / (Tsm * Tsm);
            var den = 1 + (faMu > 0 ? fsm * fsm / (faMu * faMu) * Ta / Tsm : 0);
            return fsm * Math.Sqrt(num / den);
        }
        var n = p.N ?? 0;
        var need = p.Gsm;
        if (n == 0) { n = 1; while (G(n) < need && n < 10000) n++; }
        var gt = G(n);
        var d = hsm - p.DEdge;
        var vmax = 4.16 * (p.Gamma == 0 ? 1 : p.Gamma) * Math.Pow(d, 2.5) * Math.Sqrt((Tsm - Ta) / Ta);
        return new HatchesResult
        {
            N = n, Fsm = Fpr * mu * n, G = gt, Ok = gt >= need - 1e-9, G1 = gt / n,
            L = 3600 * gt / rhoSm, L1 = 3600 * gt / n / rhoSm,
            Ratio = Fpr > 0 ? faMu / (Fpr * mu * n) : 0,
            D = d, V1max = vmax, PlugOk = gt / n / rhoSm <= vmax, DT = Tsm - Ta
        };
    }

    /// <summary>Удаление продуктов горения из горящего помещения (МР, п. 3.1), ф. (2)–(12).</summary>
    public static RoomResult Room(RoomInput p)
    {
        var a = p.A;
        var b = p.B;
        var H = p.H;
        var hsm = p.Hsm != null ? p.Hsm.Value : H - (p.HNZ ?? 0);
        var z = H - hsm;
        var Ta = p.Ta + 273;
        var rhoA = 353 / Ta;
        var eta = p.Eta ?? 1;
        var r = p.R ?? 0.75;
        var lsm = p.Lsm ?? 2 * (a + b);
        var asm = p.Asm ?? a * b;
        var qf = p.Qf ?? eta * (p.Qn ?? 0) * 1000 * p.Psi * p.Fo;
        var rQ = r * qf;
        var hf = 0.166 * Math.Pow(rQ, 0.4);
        var f = p.Formula ?? "auto";
        if (f == "auto") f = hf < z ? "7" : "8";
        double gk;
        if (f == "7") gk = 0.071 * Math.Pow(rQ, 1 / 3.0) * Math.Pow(z, 5 / 3.0) + 0.0018 * rQ;
        else if (f == "8") gk = 0.032 * Math.Pow(rQ, 0.6) * z;
        else gk = 0.36 * Math.Pow(qf * p.W * p.W, 1 / 3.0) * (p.Zg + 0.25 * p.Hg);
        /* Tk = Ta + rQf/(cpk·Gk), итерации */
        var Tk = Ta + 300;
        var cpk = 1.0;
        for (var i = 0; i < 60; i++)
        {
            cpk = Cp(Tk);
            var t2 = Ta + rQ / (cpk * gk);
            if (Math.Abs(t2 - Tk) < 1e-7) { Tk = t2; break; }
            Tk = t2;
        }
        cpk = Cp(Tk);
        /* Средняя температура дымового слоя (4) */
        var Tsm = Ta + 100;
        double al = 0, cps = 1;
        var Aw = hsm * lsm + asm;
        for (var i = 0; i < 100; i++)
        {
            al = Alpha(Tsm);
            cps = Cp(Tsm);
            var tn = Ta + cps / cpk * rQ / (al * Aw) * (1 - Math.Exp(-al * Aw / (cps * gk)));
            if (Math.Abs(tn - Tsm) < 1e-8) { Tsm = tn; break; }
            Tsm = tn;
        }
        al = Alpha(Tsm);
        cps = Cp(Tsm);
        var rhoSm = rhoA * Ta / Tsm;
        var Lsm = 3600 * gk / rhoSm;
        var qr = p.Qr == 0 ? 15 : p.Qr;
        var rSafe = Math.Sqrt((1 - r) * qf / (4 * Math.PI * qr));
        var outp = new RoomResult
        {
            Qf = qf, RQf = rQ, Hf = hf, Z = z, Hsm = hsm, Formula = f, Gk = gk, Tk = Tk, Cpk = cpk,
            Tsm = Tsm, DT = Tsm - Ta, AlphaR = al, Cpsm = cps, RhoSm = rhoSm, RhoA = rhoA,
            Gsm = gk, Lsm = Lsm, WallLen = lsm, Asm = asm, Rsafe = rSafe, TsmC = Tsm - 273
        };
        if (p.Natural != null)
        {
            var nh = p.Natural;
            nh.Gsm = gk;
            nh.Tsm = Tsm;
            nh.Ta = Ta;
            nh.Hsm = hsm;
            outp.Natural = Hatches(nh);
        }
        var nd = p.Disbalance;
        outp.Ga = gk / (1 - nd);
        outp.La = 3600 * outp.Ga / rhoA;
        return outp;
    }

    public class CorridorInput
    {
        public double Tr = 20;
        public string Mode;        // 'ПРВ' | 'ПРН'
        public double G;
        public double Hsm, Lc, Ac, H;
        public double? Km;
        public double Ad, Hd;
        public string Building;    // 'res' | 'pub'
    }

    public class CorridorResult
    {
        public double Tomax, To, Tsm, TsmC, Km, Gsm, RhoSm, Lsm, Ratio;
        public bool RatioOk;
    }

    /// <summary>Удаление продуктов горения из коридора, холла (МР, п. 3.2.1), ф. (13)–(17).</summary>
    public static CorridorResult Corridor(CorridorInput p)
    {
        var Tr = p.Tr + 273;
        var gg = p.G;
        var toMax = p.Mode == "ПРН" ? Tr + 224 * Math.Pow(gg, 0.528) : Tr + 940 * Math.Exp(0.0047 * gg - 0.141);
        var to = 0.8 * toMax;
        var hsm = p.Hsm;
        var lc = p.Lc;
        var ac = p.Ac;
        var H = p.H;
        var c = 2 * hsm + ac / lc;
        var tsm = Tr + 1.22 * (to - Tr) * c / lc * (1 - Math.Exp(-0.58 * lc / c));
        var km = p.Km ?? (p.Building == "res" ? 1.0 : 1.2);
        var gsm = km * p.Ad * Math.Pow(p.Hd, 1.5);
        var rho = 353 / tsm;
        var ratio = H > 0 ? hsm / H : 0;
        return new CorridorResult
        {
            Tomax = toMax, To = to, Tsm = tsm, TsmC = tsm - 273, Km = km, Gsm = gsm, RhoSm = rho,
            Lsm = 3600 * gsm / rho, Ratio = ratio, RatioOk = ratio >= 0.5 - 1e-9 && ratio <= 0.6 + 1e-9
        };
    }

    /// <summary>Пожарная нагрузка по прил. 1 МР: g0, gk, gkкр — для определения ПРВ/ПРН.</summary>
    public static (double G0, double Gk, double Fw, double P, double V0, double GkKr, string Mode) FireLoad(
        double m, double qn, double qwood, double ff, double v, double a0, double h0)
    {
        var g0 = ff > 0 ? m * qn / (ff * qwood) : 0;
        var fw = 6 * Math.Pow(v, 2 / 3.0);
        var gk = fw - a0 > 0 ? m * qn / ((fw - a0) * qwood) : 0;
        var P = v > 0 ? a0 * Math.Sqrt(h0) / Math.Pow(v, 2 / 3.0) : 0;
        var v0 = 0.263 * qn * 1000 / 1000;
        var gkr = 4500 * Math.Pow(P, 3) / (1 + 500 * Math.Pow(P, 3)) + Math.Pow(v, 1 / 3.0) / (6 * v0);
        return (g0, gk, fw, P, v0, gkr, gk > gkr ? "ПРВ" : "ПРН");
    }

    /// <summary>Атриумы, моллы, многосветные вестибюли (МР, ф. (18)).</summary>
    public static (double A, double Gk, double? RhoSm, double? Lsm) Atrium(double aw, double hw, double zw, double tsm = 0)
    {
        var aa = 2.4 * Math.Pow(aw, 0.4) * Math.Pow(hw, 0.2) - 2.1 * hw;
        var gk = 0.68 * Math.Pow(aw * Math.Sqrt(hw), 1 / 3.0) * Math.Pow(zw + aa, 5 / 3.0) + 1.59 * aw * Math.Sqrt(hw);
        if (tsm > 0)
        {
            var rhoSm = 353 / tsm;
            return (aa, gk, rhoSm, 3600 * gk / rhoSm);
        }
        return (aa, gk, null, null);
    }

    /// <summary>Тамбур-шлюз с открытой дверью (МР, ф. (59)).</summary>
    public static (double G, double L, double Rho) LockOpen(double fd, double ta = -25, double v = 1.3)
    {
        var rho = 353 / (ta + 273);
        var g = v * rho * fd;
        return (g, 3600 * g / rho, rho);
    }

    /// <summary>Тамбур-шлюзы автостоянок с закрытыми дверями (МР, ф. (60)).</summary>
    public static (double G, double L, double S, double Rho) LockClosed(double fd, double n = 1, double s = 0, double dp = 20, double ta = -25)
    {
        var rho = 353 / (ta + 273);
        var s1 = s != 0 ? s : 5300 / rho;
        var g = n * fd * Math.Sqrt(dp / s1);
        return (g, 3600 * g / rho, s1, rho);
    }

    /// <summary>Компенсирующая подача (МР, ф. (65), (66)): Ga = Gsm/(1 − n), −0,3 ≤ n ≤ 0,3.</summary>
    public static (double Ga, double La, bool Ok) Compensation(double gsm, double n = 0.3, double ta = 20)
    {
        var rho = 353 / (ta + 273);
        var ga = gsm / (1 - n);
        return (ga, 3600 * ga / rho, n >= -0.3 && n <= 0.3);
    }

    public class StairInput
    {
        public double Ta = -25, Tr = 20, Va;
        public double Kww = 0.8, Kw0 = -0.6;
        public double N;
        public double FloorH = 3;
        public double[] Levels;
        public double Hd = 2.1, Hda = 2.1;
        public double Fda = 1.8;
        public double NDoors = 2;
        public double XiR = 0.99;
        public double Fs = 12;
        public double ZMarch = 1;
        public double Gsm;
        public double Q = 1;
        public double XiS = 60;
        public double Fd = 1.8;
        public bool SmokeTight;
    }

    public class StairFloor
    {
        public int I;
        public double P, G, DG, DpDoor, V;
    }

    public class StairResult
    {
        public double Ts, RhoA, RhoS, RhoR, Wind, Ps2, Gsa, Gs2, Start, G, L, MaxDoorDp;
        public bool Ok150;
        public List<StairFloor> Floors = new List<StairFloor>();
    }

    /// <summary>Лестничная клетка Н2 надземной части с обособленным наружным выходом (МР, п. 4.1.1, ф. (21)–(32)).</summary>
    public static StairResult Stair(StairInput p)
    {
        var Ta = p.Ta + 273;
        var Tr = p.Tr + 273;
        var Ts = 0.5 * (Ta + Tr);
        var ra = 353 / Ta;
        var rr = 353 / Tr;
        var rs = 353 / Ts;
        var va = p.Va;
        var wind = 0.25 * (p.Kww - p.Kw0) * ra * va * va;
        var N = (int)p.N;
        var fh = p.FloorH == 0 ? 3 : p.FloorH;
        var hd = p.Hd == 0 ? 2.1 : p.Hd;
        double H(int i) => p.Levels != null ? p.Levels[i - 1] : (i - 1) * fh;
        var fda = p.Fda == 0 ? 1.8 : p.Fda;
        var nD = p.NDoors == 0 ? 2 : p.NDoors;
        const double xiD = 2.44;
        var xiR = p.XiR == 0 ? 0.99 : p.XiR;
        var fs = p.Fs == 0 ? 12 : p.Fs;
        var z = p.ZMarch == 0 ? 1 : p.ZMarch;
        var ps2 = 20 - Gg * (H(2) + 0.5 * hd) * (rs - rr) + wind;
        var brk = wind + 20 - Gg * (H(2) + 0.5 * hd) * (rs - rr) + 0.5 * Gg * (p.Hda == 0 ? 2.1 : p.Hda) * (ra - rs);
        var gsa = Math.Sqrt(Math.Max(0, 2 * rs / ((nD * xiD + xiR + 1) / (fda * fda) + 60 * z / (fs * fs)) * brk));
        var gs2 = p.Gsm / (p.Q == 0 ? 1 : p.Q);
        var G = Math.Max(gs2, gsa);
        var P = ps2;
        var xiS = p.XiS == 0 ? 60 : p.XiS;
        var sd = p.SmokeTight ? 60000 / rs : 5300 / rs;
        var fd = p.Fd == 0 ? 1.8 : p.Fd;
        var floors = new List<StairFloor>
        {
            new StairFloor { I = 2, P = P, G = G, DG = 0, DpDoor = P + Gg * (H(2) + 0.5 * hd) * (rs - rr) - wind }
        };
        var maxDp = 0.0;
        for (var i = 2; i < N; i++)
        {
            var v = G / (rs * fs);
            P = P + 0.5 * xiS * rs * v * v;
            var dpd = P + Gg * (H(i + 1) + 0.5 * hd) * (rs - rr) - wind;
            var dG = fd / Math.Sqrt(sd) * Math.Sqrt(Math.Max(0, dpd));
            G = G + dG;
            if (dpd > maxDp) maxDp = dpd;
            floors.Add(new StairFloor { I = i + 1, P = P, G = G, DG = dG, DpDoor = dpd, V = v });
        }
        return new StairResult
        {
            Ts = Ts, RhoA = ra, RhoS = rs, RhoR = rr, Wind = wind, Ps2 = ps2, Gsa = gsa, Gs2 = gs2,
            Start = Math.Max(gs2, gsa), G = G, L = 3600 * G / ra, Floors = floors, MaxDoorDp = maxDp,
            Ok150 = maxDp <= 150
        };
    }

    public class LiftInput
    {
        public double Ta = -25, Tr = 20;
        public double N;
        public double FloorH = 3;
        public double[] Levels;
        public double NCab = 1;
        public double Fdl = 1.89, Hdl = 2.1;
        public double Ftc = 2.5, Fls = 4;
        public bool Hall;
        public double MHall = 1;
        public double Fdr = 1.8;
        public bool HallsAbove;
    }

    public class LiftFloor
    {
        public int I;
        public double Dp, DG;
    }

    public class LiftResult
    {
        public double Tl, XiL, P2, G1, Leak, G, L;
        public List<LiftFloor> Floors = new List<LiftFloor>();
    }

    /// <summary>Лифтовая шахта в центральной части здания (МР, п. 4.2.1, 4.2.2, ф. (43)–(50)).</summary>
    public static LiftResult Lift(LiftInput p)
    {
        var Ta = p.Ta + 273;
        var Tr = p.Tr + 273;
        var Tl = 0.5 * (Ta + Tr);
        var ra = 353 / Ta;
        var rr = 353 / Tr;
        var rl = 353 / Tl;
        var N = (int)p.N;
        var fh = p.FloorH == 0 ? 3 : p.FloorH;
        double H(int i) => p.Levels != null ? p.Levels[i - 1] : (i - 1) * fh;
        var n = p.NCab == 0 ? 1 : p.NCab;
        var fdl = p.Fdl == 0 ? 1.89 : p.Fdl;
        var hdl = p.Hdl == 0 ? 2.1 : p.Hdl;
        var xiL = 4.3 + (p.Ftc == 0 ? 2.5 : p.Ftc) / (p.Fls == 0 ? 4 : p.Fls);
        var P2 = 20 - Gg * (H(2) + 0.5 * hdl) * (rl - rr);
        var den = xiL / Math.Pow(n * fdl, 2);
        var m = p.MHall == 0 ? 1 : p.MHall;
        var fdr = p.Fdr == 0 ? 1.8 : p.Fdr;
        if (p.Hall) den += (2.44 + 1) / Math.Pow(m * fdr, 2);
        var br = 20 - Gg * (H(2) + 0.5 * hdl) * (rl - rr) + 0.5 * Gg * hdl * (ra - rl);
        var g1 = Math.Sqrt(Math.Max(0, 2 * rl / den * br));
        var sdl = 2600 / rl;
        var sdr = 5300 / rl;
        var sum = 0.0;
        var floors = new List<LiftFloor>();
        for (var i = 2; i <= N; i++)
        {
            var slr = sdl / Math.Pow(n * fdl, 2) + (p.HallsAbove ? sdr / Math.Pow(m * fdr, 2) : 0);
            var dp = P2 + Gg * (H(i) + 0.5 * hdl) * (rl - rr);
            var dG = Math.Sqrt(Math.Max(0, dp) / slr);
            sum += dG;
            floors.Add(new LiftFloor { I = i, Dp = dp, DG = dG });
        }
        var G = g1 + sum;
        return new LiftResult { Tl = Tl, XiL = xiL, P2 = P2, G1 = g1, Leak = sum, G = G, L = 3600 * G / ra, Floors = floors };
    }

    /// <summary>Характеристика удельного сопротивления дымогазопроницанию закрытых клапанов S, м³/кг.</summary>
    public static double ValveS(double tc)
    {
        if (tc <= 20) return 29900;
        if (tc <= 100) return 30300;
        if (tc <= 200) return 38300;
        if (tc <= 300) return 37900;
        return 29300;
    }

    public class NetSegment
    {
        public string Name;
        public double L;
        public double A, B, D;
        public string Shape;
        public double? K;          // мм
        public double Zeta;
        public double Gin;         // кг/с, открытый клапан на входе участка
        public double Tin = 300;   // °C
        public double Fclosed;     // м² закрытых клапанов в начале участка
        public double Tair = 20;
        public double DpValve;     // перепад на открытом клапане первого участка
        public bool Open;
    }

    public class NetSegResult
    {
        public string Name;
        public double G, Leak, T, TC, Rho, L, V, R, Rl, Z, DP, Cum;
    }

    public class NetResult2
    {
        public List<NetSegResult> Segments = new List<NetSegResult>();
        public double G, L, TFan, DP, FanP, FanL;
    }

    /// <summary>Расчёт сети дымоудаления от открытого клапана до вентилятора (с подсосами через закрытые клапаны).</summary>
    public static NetResult2 Network(List<NetSegment> segments, string mode = "all", double reserve = 1.1, double reserveL = 1)
    {
        var G = 0.0;
        var H = 0.0;
        var dpc = 0.0;
        var outp = new NetResult2();
        var i = 0;
        foreach (var s in segments ?? new List<NetSegment>())
        {
            var T = G > 0 ? H / G : 293;
            var leak = 0.0;
            if (s.Fclosed > 0 && dpc > 0)
            {
                leak = s.Fclosed * Math.Sqrt(dpc / ValveS(T - 273));
                var tAir = s.Tair + 273;
                G += leak;
                H += leak * tAir;
            }
            if (s.Gin > 0 && (mode != "one" || i == 0 || s.Open))
            {
                var tIn = s.Tin + 273;
                G += s.Gin;
                H += s.Gin * tIn;
                if (i == 0 && s.DpValve > 0) dpc += s.DpValve;
            }
            T = G > 0 ? H / G : 293;
            var rho = 353 / T;
            var L = G > 0 ? 3600 * G / rho : 0;
            var nu = 15.7e-6 * Math.Pow(T / 293, 1.75);
            var r = Aerodynamics.Segment(new Aerodynamics.SegmentInput
            {
                L = L, A = s.A, B = s.B, D = s.D, Shape = s.Shape, Len = s.L,
                Zeta = s.Zeta, K = s.K ?? 0.1, Rho = rho, Nu = nu
            });
            dpc += r.DP;
            outp.Segments.Add(new NetSegResult
            {
                Name = s.Name, G = G, Leak = leak, T = T, TC = T - 273, Rho = rho, L = L,
                V = r.V, R = r.R, Rl = r.Rl, Z = r.Z, DP = r.DP, Cum = dpc
            });
            i++;
        }
        var last = outp.Segments.Count > 0 ? outp.Segments[outp.Segments.Count - 1] : new NetSegResult();
        outp.G = last.G;
        outp.L = last.L;
        outp.TFan = last.TC;
        outp.DP = dpc;
        outp.FanP = dpc * (reserve == 0 ? 1.1 : reserve);
        outp.FanL = last.L * reserveL;
        return outp;
    }

    /* ---------- Дерево сети противодымной вентиляции (МР ВНИИПО, ф. (83)–(87), прил. 3) ---------- */

    public class TreeInlet
    {
        public double G;          // кг/с
        public double T = 300;    // °C (дымоудаление) или наружная (подпор)
        public double Zeta;       // КМС открытого клапана и решётки
        public double F;          // м², сечение клапана (для подсосов в закрытом положении)
        public string Group;      // клапаны одной группы открываются вместе
        public double P0;         // Па, давление в обслуживаемом объёме
    }

    public class TreeSegment
    {
        public string Id;
        public string Parent;     // к вентилятору
        public string Name;
        public double L;          // м, полная длина участка
        public double H;          // м, подъём по ходу к вентилятору, со знаком
        public string Shape;
        public double A, B, D;
        public double Zeta;
        public double? K;         // мм
        public bool AutoSize;
        public double Vmax;
        public double? FixB;
        public bool NoLeak;       // не учитывать неплотности стенок
        public TreeInlet Inlet;
        public double[] ClosedF;  // м², закрытые клапаны на стенке участка
    }

    public class TreeRow
    {
        public string Id, Name;
        public double G1, T1, T1C, Rho, L, V, R, Rl, Z, Pd, DP, DpG, P1, P2;
        public double LeakBranches, LeakDuct, LeakValves, G2, T2, T2C, H, Len, F, De;
    }

    public class TreeScenario
    {
        public string Group;
        public List<string> Open = new List<string>();
        public List<TreeRow> Segments = new List<TreeRow>();
        public List<(string Id, string Name, double Excess, double P, double Pnode)> Excess = new List<(string, string, double, double, double)>();
        public (double G, double T, double TC, double Rho, double L, double P, double Pfan, double Lfan, double P20) Fan;
    }

    public class TreeResult
    {
        public string Mode;      // 'exhaust' | 'supply'
        public List<TreeScenario> Scenarios = new List<TreeScenario>();
        public List<(string Id, object Size, string Text, bool Picked, double Lmax)> Sizes = new List<(string, object, string, bool, double)>();
        public (double L, double P, double P20, double TC, string ScenarioL, string ScenarioP) Fan;
        public List<string> Notes = new List<string>();
        public string Src = "Методические рекомендации ВНИИПО к СП 7.13130.2013, ф. (83)–(87), прил. 3";
        public string Warn;
    }

    private class TreeAcc
    {
        public TreeSegment S;
        public List<string> Kids = new List<string>();
        public (double D, string Shape, double A, double B)? Size;
    }

    private static (double F, double De) TreeGeom(TreeAcc n)
    {
        var s = n.S;
        if (n.Size != null)
        {
            var sz = n.Size.Value;
            if (sz.Shape == "round")
            {
                var d = sz.D / 1000;
                return (Math.PI * d * d / 4, d);
            }
            var a2 = sz.A / 1000;
            var b2 = sz.B / 1000;
            return (a2 * b2, 2 * a2 * b2 / (a2 + b2));
        }
        if (s.Shape == "round" || (s.D != 0 && s.A == 0))
        {
            var d = s.D / 1000;
            return (Math.PI * d * d / 4, d);
        }
        var a = s.A / 1000;
        var b = s.B / 1000;
        return (a * b, a + b > 0 ? 2 * a * b / (a + b) : 0);
    }

    /// <summary>
    /// Расчёт сети противодымной вентиляции по модели (дерево воздуховодов от вентилятора).
    /// Сценарии — группы клапанов; подсосы/утечки по прил. 3 МР; автоподбор сечений по скорости.
    /// </summary>
    public static TreeResult Tree(List<TreeSegment> segments, string mode = "exhaust", double tAir = 20,
        double tOut = 0, string scenario = "each", double vmax = 15, double reserveP = 1.1, double reserveL = 1)
    {
        var segs = segments ?? new List<TreeSegment>();
        var exh = mode != "supply";
        var sgn = exh ? -1 : 1;
        var TA = tAir + 273.15;
        var rhoA = 353 / TA;
        var tOutV = tOut != 0 ? tOut : (exh ? 20 : -25);
        var rhoLeak = exh ? rhoA : 353 / (tOutV + 273.15);
        var vmaxV = vmax == 0 ? 15 : vmax;

        var byId = new Dictionary<string, TreeAcc>();
        var roots = new List<string>();
        foreach (var s in segs) byId[s.Id] = new TreeAcc { S = s };
        foreach (var s in segs)
        {
            if (!string.IsNullOrEmpty(s.Parent) && byId.ContainsKey(s.Parent)) byId[s.Parent].Kids.Add(s.Id);
            else roots.Add(s.Id);
        }

        /* группы (сценарии) */
        var groups = new List<(string Group, List<string> Ids)>();
        var gmap = new Dictionary<string, List<string>>();
        foreach (var s in segs)
        {
            var inl = s.Inlet;
            if (inl == null || inl.G <= 0) continue;
            string gk;
            if (scenario == "all" || (!exh && scenario != "each")) gk = "all";
            else gk = !string.IsNullOrEmpty(inl.Group) ? inl.Group : s.Id;
            if (!gmap.TryGetValue(gk, out var ids))
            {
                gmap[gk] = ids = new List<string>();
                groups.Add((gk, ids));
            }
            ids.Add(s.Id);
        }
        if (groups.Count == 0)
            return new TreeResult { Mode = exh ? "exhaust" : "supply", Warn = "Нет открываемых клапанов (не заданы расходы на входах)" };

        (double G, double T) Mix(List<(double G, double T)> parts)
        {
            var G = 0.0;
            double H = 0;
            foreach (var p in parts)
            {
                G += p.G;
                H += Cp(p.T) * p.G * p.T;
            }
            if (!(G > 0)) return (0, TA);
            if (parts.Count == 1) return (parts[0].G, parts[0].T);
            var T = H / (Cp(TA) * G);
            if (T == 0) T = TA;
            for (var k = 0; k < 30; k++)
            {
                var T2 = H / (Cp(T) * G);
                if (Math.Abs(T2 - T) < 1e-9) { T = T2; break; }
                T = T2;
            }
            return (G, T);
        }

        (double fv, double fd) Passive(string id)
        {
            var n = byId[id];
            var s = n.S;
            var gm = TreeGeom(n);
            var fv = 0.0;
            var fd = s.NoLeak ? 0 : gm.F / gm.De * s.L;
            if (s.Inlet != null && s.Inlet.F > 0) fv += s.Inlet.F;
            if (s.ClosedF != null)
                foreach (var f in s.ClosedF) fv += f;
            foreach (var k in n.Kids)
            {
                var c = Passive(k);
                fv += c.fv;
                fd += c.fd;
            }
            return (fv, fd);
        }

        TreeScenario Run(HashSet<string> open)
        {
            var rows = new Dictionary<string, TreeRow>();
            var excess = new List<(string Id, string Name, double Excess, double P, double Pnode)>();

            (bool Active, string Id, double G, double T, double P) Calc(string id)
            {
                var n = byId[id];
                var s = n.S;
                var gm = TreeGeom(n);
                var parts = new List<(double G, double T)>();
                var act = new List<(string Id, double G, double T, double P, bool Inlet, double DpValve)>();
                var pas = new List<string>();
                foreach (var k in n.Kids)
                {
                    var st = Calc(k);
                    if (st.Active) act.Add((st.Id, st.G, st.T, st.P, false, 0));
                    else pas.Add(k);
                }
                var inl = s.Inlet;
                var isOpen = inl != null && open.Contains(id);
                if (isOpen)
                {
                    var tIn = (inl.T != 0 ? inl.T : (exh ? 300 : tOutV)) + 273.15;
                    var rin = 353 / tIn;
                    var gin = inl.G;
                    var vin = gin / rin / gm.F;
                    var pIn = inl.P0 + inl.Zeta * rin * vin * vin / 2;
                    act.Add((id, gin, tIn, pIn, true, inl.Zeta * rin * vin * vin / 2));
                }
                if (act.Count == 0) return (false, id, 0, 0, 0);
                var p1 = 0.0;
                foreach (var a in act)
                    if (a.P > p1) p1 = a.P;
                foreach (var a in act)
                {
                    parts.Add((a.G, a.T));
                    if (!a.Inlet && p1 - a.P > 0.5)
                        excess.Add((a.Id, byId[a.Id].S.Name ?? string.Empty, p1 - a.P, a.P, p1));
                }
                var fvP = 0.0;
                var fdP = 0.0;
                foreach (var pid in pas)
                {
                    var pp = Passive(pid);
                    fvP += pp.fv;
                    fdP += pp.fd;
                }
                var m0 = Mix(parts);
                if (inl != null && !isOpen && inl.F > 0 && act.Count > 0) fvP += inl.F;
                var leakP = 0.0;
                if (p1 > 0 && (fvP > 0 || fdP > 0))
                {
                    leakP = fvP * Math.Sqrt(p1 / ValveS(m0.T - 273.15)) + 3.556e-5 * rhoLeak * Math.Pow(p1, 0.65) * fdP;
                    parts.Add((leakP, exh ? TA : m0.T));
                }
                var m1 = Mix(parts);
                var g1 = m1.G;
                var t1 = exh ? m1.T : m0.T;
                var rho = 353 / t1;
                var nu = 15.7e-6 * Math.Pow(t1 / 293, 1.75);
                var L = 3600 * g1 / rho;
                Aerodynamics.GeomResult geo;
                if (n.Size != null)
                {
                    var sz = n.Size.Value;
                    geo = sz.Shape == "round"
                        ? new Aerodynamics.GeomResult { F = Math.PI * Math.Pow(sz.D / 1000.0, 2) / 4, De = sz.D / 1000.0 }
                        : new Aerodynamics.GeomResult { F = sz.A * sz.B / 1e6, De = 2 * (sz.A / 1000.0) * (sz.B / 1000.0) / (sz.A / 1000.0 + sz.B / 1000.0) };
                }
                else
                {
                    geo = new Aerodynamics.GeomResult
                    {
                        F = gm.F,
                        De = gm.De
                    };
                }
                var r = Aerodynamics.Segment(new Aerodynamics.SegmentInput
                {
                    L = L, Len = s.L, Zeta = s.Zeta, K = s.K ?? 0.1, Rho = rho, Nu = nu,
                    F = geo.F, De = geo.De
                });
                var h = s.H;
                var dpg = sgn * Gg * h * (rhoA - rho);
                var p2 = p1 + r.DP + dpg;
                var dGd = 0.0;
                if (!s.NoLeak)
                {
                    var pm = (p1 + p2) / 2;
                    if (pm > 0) dGd = 3.556e-5 * rhoLeak * Math.Pow(pm, 0.65) * gm.F / gm.De * s.L;
                }
                var dGv = 0.0;
                var fvSum = 0.0;
                if (s.ClosedF != null)
                    foreach (var f in s.ClosedF) fvSum += f;
                if (fvSum > 0 && p2 > 0) dGv = fvSum * Math.Sqrt(p2 / ValveS(t1 - 273.15));
                (double G, double T) m2;
                if (exh)
                {
                    var mixParts = new List<(double G, double T)> { (g1, t1), (dGd + dGv, TA) };
                    m2 = Mix(mixParts);
                }
                else m2 = (g1 + dGd + dGv, t1);
                rows[id] = new TreeRow
                {
                    Id = id, Name = s.Name,
                    G1 = g1, T1 = t1, T1C = t1 - 273.15, Rho = rho, L = L, V = r.V, R = r.R,
                    Rl = r.Rl, Z = r.Z, Pd = r.Pd, DP = r.DP, DpG = dpg, P1 = p1, P2 = p2,
                    LeakBranches = leakP, LeakDuct = dGd, LeakValves = dGv,
                    G2 = m2.G, T2 = m2.T, T2C = m2.T - 273.15, H = h, Len = s.L, F = gm.F, De = gm.De
                };
                return (true, id, m2.G, m2.T, p2);
            }

            var outs = new List<(bool Active, string Id, double G, double T, double P)>();
            foreach (var r in roots)
            {
                var o = Calc(r);
                if (o.Active) outs.Add(o);
            }
            var pf = 0.0;
            var mixF = new List<(double G, double T)>();
            foreach (var o in outs)
            {
                if (o.P > pf) pf = o.P;
                mixF.Add((o.G, o.T));
            }
            var mf = Mix(mixF);
            var rhoF = mf.G > 0 ? 353 / mf.T : 1.2;
            var fan = (mf.G, mf.T, mf.T - 273.15, rhoF, mf.G > 0 ? 3600 * mf.G / rhoF : 0, pf, pf * (reserveP == 0 ? 1.1 : reserveP), 0.0, 0.0);
            fan.Item8 = fan.Item7 * 1.2 / rhoF;   // P20
            var list = new List<TreeRow>();
            foreach (var s in segs)
                if (rows.TryGetValue(s.Id, out var row)) list.Add(row);
            return new TreeScenario
            {
                Segments = list,
                Excess = excess,
                Fan = fan
            };
        }

        void SizeAll(Dictionary<string, double> lmax)
        {
            foreach (var s in segs)
            {
                var n = byId[s.Id];
                if (!(s.AutoSize || (s.A == 0 && s.D == 0))) continue;
                if (!lmax.TryGetValue(s.Id, out var lq) || !(lq > 0)) continue;
                var pk = Aerodynamics.Size(lq, s.Shape == "round" ? "round" : "rect", s.Vmax != 0 ? s.Vmax : vmaxV, fixB: s.FixB);
                if (s.Shape == "round") n.Size = (pk.D.Value, "round", 0, 0);
                else n.Size = (0, "rect", pk.A.Value, pk.B.Value);
            }
        }

        /* предварительный подбор сечений — по расходам открытых клапанов без подсосов */
        var lpre = new Dictionary<string, double>();
        for (var gi = 0; gi < groups.Count; gi++)
        {
            foreach (var id in groups[gi].Ids)
            {
                var inl2 = byId[id].S.Inlet;
                var lq = 3600 * inl2.G / (353 / ((inl2.T != 0 ? inl2.T : (exh ? 300 : tOutV)) + 273.15));
                var cur = id;
                var guard = 0;
                var acc = new Dictionary<string, double>();
                while (!string.IsNullOrEmpty(cur) && byId.ContainsKey(cur) && guard++ < 10000)
                {
                    acc[cur] = (acc.TryGetValue(cur, out var v) ? v : 0) + lq;
                    cur = byId[cur].S.Parent;
                }
                foreach (var kv in acc)
                {
                    var key = "g" + gi + "|" + kv.Key;
                    lpre[key] = (lpre.TryGetValue(key, out var v2) ? v2 : 0) + kv.Value;
                }
            }
        }
        var lmax = new Dictionary<string, double>();
        foreach (var kv in lpre)
        {
            var sid = kv.Key.Split('|')[1];
            if (!lmax.TryGetValue(sid, out var cur2) || kv.Value > cur2) lmax[sid] = kv.Value;
        }
        SizeAll(lmax);

        var res = new List<TreeScenario>();
        for (var pass = 0; pass < 2; pass++)
        {
            res = new List<TreeScenario>();
            foreach (var g in groups)
            {
                var open = new HashSet<string>(g.Ids);
                var sc = Run(open);
                sc.Group = g.Group;
                sc.Open = g.Ids;
                res.Add(sc);
            }
            if (pass == 0)
            {
                lmax = new Dictionary<string, double>();
                foreach (var sc in res)
                    foreach (var row in sc.Segments)
                        if (!lmax.TryGetValue(row.Id, out var cur3) || row.L > cur3) lmax[row.Id] = row.L;
                SizeAll(lmax);
            }
        }

        TreeScenario worstP = null;
        TreeScenario worstL = null;
        foreach (var sc in res)
        {
            if (worstP == null || sc.Fan.Pfan > worstP.Fan.Pfan) worstP = sc;
            if (worstL == null || sc.Fan.Item7 > worstL.Fan.Item7) worstL = sc;
        }
        var sizes = new List<(string Id, object Size, string Text, bool Picked, double Lmax)>();
        foreach (var s in segs)
        {
            var n = byId[s.Id];
            object sizeObj;
            string text;
            if (n.Size != null)
            {
                var sz = n.Size.Value;
                sizeObj = sz;
                text = sz.Shape == "round" ? "Ø" + sz.D : sz.A + "×" + sz.B;
            }
            else
            {
                var g2 = TreeGeom(n);
                sizeObj = null;
                text = s.Shape == "round" || (s.D != 0 && s.A == 0) ? "Ø" + s.D : s.A + "×" + s.B;
            }
            sizes.Add((s.Id, sizeObj, text, n.Size != null, lmax.TryGetValue(s.Id, out var lm) ? lm : 0));
        }
        var tMax = 0.0;
        foreach (var sc in res)
            if (sc.Fan.TC > tMax) tMax = sc.Fan.TC;

        return new TreeResult
        {
            Mode = exh ? "exhaust" : "supply",
            Scenarios = res,
            Sizes = sizes,
            Fan = (worstL.Fan.Lfan, worstP.Fan.Pfan, worstP.Fan.P20, tMax, worstL.Group, worstP.Group),
            Notes = new List<string>
            {
                "Сечения с пометкой «подобрано» — по скорости не более " + vmaxV + " м/с (скорость в сетях противодымной вентиляции СП 7.13130 не нормирует, принимается по условиям шума и потерь давления)",
                "Теплопотери через стенки воздуховодов не учитываются — температура газа у вентилятора получается с запасом",
                exh
                    ? "Подсосы через неплотности воздуховодов — по классу герметичности «В» (прил. 3 МР ВНИИПО), через закрытые клапаны — по характеристике S клапана при температуре газа"
                    : "Утечки через неплотности воздуховодов — по классу «В» (прил. 3 МР ВНИИПО)"
            }
        };
    }
}
