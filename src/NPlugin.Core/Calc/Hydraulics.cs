using System;
using System.Collections.Generic;

namespace NPlugin.Core.Calc;

/// <summary>Гидравлический расчёт систем водяного отопления и холодоснабжения
/// (методика курса: G = Q/(1,163·Δt), формула Альтшуля, главное кольцо, увязка колец, Kv клапанов,
/// остывание теплоносителя в стояках, теплоотдача труб).</summary>
public static class Hydraulics
{
    public static double Flow(double q, double dt) => dt > 0 ? q / (1.163 * dt) : 0;

    /// <summary>Коэффициент трения: ламинарный режим λ = 64/Re, иначе формула Альтшуля.</summary>
    public static double Lambda(double re, double k, double d)
    {
        if (re <= 0) return 0;
        if (re < 2320) return 64 / re;
        return 0.11 * Math.Pow(k / d + 68 / re, 0.25);
    }

    public class SegmentInput
    {
        public double? Q;         // Вт
        public double? G;         // кг/ч (приоритет над Q)
        public double TS = 80, TR = 60;
        public double? TMean;
        public string FluidKind;  // 'water' | 'eg' | 'pg'
        public double FluidConc;
        public double? RhoOverride;
        public double? NuOverride;
        public double? K;         // шероховатость, м (по умолчанию 0,0002)
        public bool WaterMode;    // таблицы шаблона курса для воды
        public double D;          // внутренний диаметр, м
        public double L;          // м
        public double Zeta;
        public bool ForceAltshul;
        public double? Pi;
    }

    public class SegmentResult
    {
        public double Q, G, D, V, Pd, Zeta, L, R, Rl, Z, DP, Re, Lambda, Rho, Nu;
        public string Id;
    }

    /// <summary>Гидравлический расчёт участка.</summary>
    public static SegmentResult Segment(SegmentInput s, SegmentInput opt = null)
    {
        s = Merge(opt, s);
        var tS = s.TS == 0 ? 80 : s.TS;
        var tR = s.TR == 0 ? 60 : s.TR;
        var tm = s.TMean ?? (tS + tR) / 2;
        var notWater = s.FluidKind != null && !HeatTransferFluid.IsWater(s.FluidKind, s.FluidConc);
        HeatTransferFluid.FluidProps fl = notWater ? HeatTransferFluid.Props(s.FluidKind, s.FluidConc, tm) : null;
        var rho = s.RhoOverride ?? (fl != null ? fl.Rho : WaterProperties.Rho(tm, s.WaterMode));
        var nu = s.NuOverride ?? (fl != null ? fl.Nu : WaterProperties.Nu(tm, s.WaterMode));
        var k = s.K ?? 0.0002;
        var pi = s.Pi ?? Math.PI;
        var G = s.G ?? HeatTransferFluid.Flow(s.Q ?? 0, tS - tR, s.FluidKind, s.FluidConc, tm);
        var d = s.D;
        var l = s.L;
        var z = s.Zeta;
        var v = d > 0 ? G / rho / (pi * d * d / 4) / 3600 : 0;
        var pd = rho * v * v / 2;
        var re = nu > 0 ? v * d / nu : 0;
        var lam = s.ForceAltshul ? 0.11 * Math.Pow(k / d + 68 / re, 0.25) : Lambda(re, k, d);
        var R = d > 0 ? lam / d * pd : 0;
        var rl = R * l;
        var Z = z * pd;
        return new SegmentResult
        {
            Q = s.Q ?? 0, G = G, D = d, V = v, Pd = pd, Zeta = z, L = l, R = R, Rl = rl,
            Z = Z, DP = rl + Z, Re = re, Lambda = lam, Rho = rho, Nu = nu
        };
    }

    private static SegmentInput Merge(params SegmentInput[] inputs)
    {
        var outp = new SegmentInput();
        foreach (var src in inputs)
        {
            if (src == null) continue;
            if (src.Q != null) outp.Q = src.Q;
            if (src.G != null) outp.G = src.G;
            if (src.TS != 0) outp.TS = src.TS;
            if (src.TR != 0) outp.TR = src.TR;
            if (src.TMean != null) outp.TMean = src.TMean;
            if (src.FluidKind != null) outp.FluidKind = src.FluidKind;
            if (src.FluidConc != 0) outp.FluidConc = src.FluidConc;
            if (src.RhoOverride != null) outp.RhoOverride = src.RhoOverride;
            if (src.NuOverride != null) outp.NuOverride = src.NuOverride;
            if (src.K != null) outp.K = src.K;
            if (src.WaterMode) outp.WaterMode = true;
            if (src.D != 0) outp.D = src.D;
            if (src.L != 0) outp.L = src.L;
            if (src.Zeta != 0) outp.Zeta = src.Zeta;
            if (src.ForceAltshul) outp.ForceAltshul = true;
            if (src.Pi != null) outp.Pi = src.Pi;
        }
        return outp;
    }

    public class TableResult
    {
        public List<SegmentResult> Rows = new List<SegmentResult>();
        public double Sum, Total;
    }

    /// <summary>Последовательный расчёт таблицы участков; reserve — коэффициент на неучтённые потери (1,1).</summary>
    public static TableResult Table(List<SegmentInput> rows, SegmentInput opt = null, double reserve = 1)
    {
        var outp = new TableResult();
        var sum = 0.0;
        foreach (var row in rows ?? new List<SegmentInput>())
        {
            var r = Segment(row, opt);
            sum += r.DP;
            outp.Rows.Add(r);
        }
        outp.Sum = sum;
        outp.Total = sum * (reserve == 0 ? 1 : reserve);
        return outp;
    }

    public class PipeSize
    {
        public double Dn;
        public double D;      // внутренний диаметр, м
        public string Label;
    }

    public class SizeResult
    {
        public PipeSize Size;
        public SegmentResult Seg;
        public bool Ok;
    }

    /// <summary>Подбор диаметра: минимальный, при котором v ≤ vmax и R ≤ rmax (если задано).</summary>
    public static SizeResult Size(double g, List<PipeSize> sizes, SegmentInput opt = null, double vmax = 1.5, double rmax = 0, double vmin = 0)
    {
        SizeResult best = null;
        var list = new List<PipeSize>(sizes ?? new List<PipeSize>());
        list.Sort((a, b) => a.D.CompareTo(b.D));
        foreach (var sz in list)
        {
            var s = Segment(new SegmentInput { G = g, D = sz.D, L = 1 }, opt);
            best = new SizeResult { Size = sz, Seg = s };
            if (s.V <= vmax + 1e-9 && (rmax == 0 || s.R <= rmax + 1e-9)) break;
        }
        if (best != null)
            best.Ok = best.Seg.V <= vmax + 1e-9 && (rmax == 0 || best.Seg.R <= rmax + 1e-9) && best.Seg.V >= vmin;
        return best;
    }

    /// <summary>Kv = G[м³/ч] / √ΔP[бар].</summary>
    public static double Kv(double gkgh, double dPpa, double rho = 1000)
    {
        var q = gkgh / rho;
        return dPpa > 0 ? q / Math.Sqrt(dPpa / 1e5) : 0;
    }

    public static double DpByKv(double gkgh, double kv, double rho = 1000)
    {
        var q = gkgh / rho;
        return kv > 0 ? Math.Pow(q / kv, 2) * 1e5 : 0;
    }

    public class NetSegment
    {
        public string Id;
        public string Parent;   // null — участок от источника
        public double L;        // суммарная длина подающего и обратного трубопроводов
        public double D;
        public bool AutoSize;
        public double Zeta;
        public double Q;        // нагрузка прибора на конце
        public double? G;
        public double? TIn;     // температура помещения у прибора
        public double DpDev;    // потери в приборе + узле, Па
        public double DpNom;    // паспортный перепад прибора
        public double Gnom;     // паспортный расход прибора
        public double? Kv;      // клапан прибора
        public bool Terminal;
        public string Name;
        public double? K;
        public List<PipeSize> Sizes;
    }

    public class NetResult
    {
        public string Id, Parent, Name;
        public double Q, Qsum, G, D, V, Pd, R, Rl, Z, DP, Re, Lambda, L, Zeta, Rho;
        public PipeSize Picked;
    }

    public class RingResult
    {
        public string Id, Name;
        public double Q, G, DpNet, DpDev, Dp, Excess, ValveDp, KvReq, Imbalance;
        public List<string> Path = new List<string>();
    }

    public class NodeImbalance
    {
        public string Id;
        public List<(string Id, double Dp)> Branches = new List<(string, double)>();
        public double Mismatch;
    }

    public class NetworkResult
    {
        public List<NetResult> Segments = new List<NetResult>();
        public List<RingResult> Rings = new List<RingResult>();
        public RingResult Critical;
        public List<NodeImbalance> Nodes = new List<NodeImbalance>();
        public double PumpHead, PumpHeadM, Dt;
        public HeatTransferFluid.FluidProps Fluid;
        public double Flow;
    }

    /// <summary>
    /// Расчёт сети (дерево): расходы, потери, кольца по каждому прибору, главное кольцо,
    /// избыточные давления и требуемый Kv балансировочных клапанов, невязка в узлах.
    /// </summary>
    public static NetworkResult Network(List<NetSegment> segments, SegmentInput opt = null,
        string catalog = "steel_vgp", List<PipeSize> sizes = null, double minValveDp = 0, double reserve = 1.1,
        double tS = 80, double tR = 60, string fluidKind = null, double fluidConc = 0)
    {
        var netOpt = new SegmentInput
        {
            TS = tS == 0 ? 80 : tS,
            TR = tR == 0 ? 60 : tR,
            FluidKind = fluidKind,
            FluidConc = fluidConc
        };
        var merged = Merge(netOpt, opt);
        var byId = new Dictionary<string, NetAcc>();
        var roots = new List<string>();
        foreach (var s in segments ?? new List<NetSegment>()) byId[s.Id] = new NetAcc { Src = s };
        foreach (var s in segments ?? new List<NetSegment>())
        {
            if (!string.IsNullOrEmpty(s.Parent) && byId.ContainsKey(s.Parent)) byId[s.Parent].Children.Add(s.Id);
            else roots.Add(s.Id);
        }
        var dt = Math.Abs((merged.TS == 0 ? 80 : merged.TS) - (merged.TR == 0 ? 60 : merged.TR));
        var tmNet = ((merged.TS == 0 ? 80 : merged.TS) + (merged.TR == 0 ? 60 : merged.TR)) / 2;
        double GOf(double q) => HeatTransferFluid.Flow(q, dt, fluidKind, fluidConc, tmNet);
        double Load(string id)
        {
            var n = byId[id];
            var q = n.Src.Q;
            foreach (var c in n.Children) q += Load(c);
            n.Qsum = q;
            return q;
        }
        foreach (var r in roots) Load(r);

        var sizeList = sizes ?? PipeCatalogs.Sizes(catalog).Sizes;
        var results = new Dictionary<string, NetResult>();
        foreach (var s in segments ?? new List<NetSegment>())
        {
            var n = byId[s.Id];
            var G = s.G ?? GOf(n.Qsum);
            var d = s.D;
            PipeSize picked = null;
            if (d == 0 || s.AutoSize)
            {
                var pick = Size(G, s.Sizes ?? sizeList, merged);
                if (pick != null) { picked = pick.Size; d = picked.D; }
            }
            var r = Segment(new SegmentInput { G = G, D = d, L = s.L, Zeta = s.Zeta, K = s.K ?? merged.K }, merged);
            results[s.Id] = new NetResult
            {
                Id = s.Id, Parent = s.Parent, Name = s.Name, Q = r.Q, Qsum = n.Qsum, G = r.G,
                D = r.D, V = r.V, Pd = r.Pd, R = r.R, Rl = r.Rl, Z = r.Z, DP = r.DP,
                Re = r.Re, Lambda = r.Lambda, L = r.L, Zeta = r.Zeta, Rho = r.Rho,
                Picked = picked
            };
        }

        double DevDp(NetSegment src, double g)
        {
            var v = src.DpDev;
            if (src.DpNom > 0 && src.Gnom > 0) v += src.DpNom * Math.Pow(g / src.Gnom, 2);
            return v;
        }
        bool IsTerm(string id)
        {
            var n = byId[id];
            return n.Src.Terminal || (n.Src.Q > 0 && n.Children.Count == 0);
        }

        var rings = new List<RingResult>();
        RingResult crit = null;
        foreach (var s in segments ?? new List<NetSegment>())
        {
            if (!IsTerm(s.Id)) continue;
            var path = new List<string>();
            var dp = 0.0;
            var cur = s.Id;
            var guard = 0;
            while (!string.IsNullOrEmpty(cur) && results.ContainsKey(cur) && guard++ < 10000)
            {
                path.Add(cur);
                dp += results[cur].DP;
                cur = byId[cur].Src.Parent;
            }
            var gDev = GOf(s.Q);
            var dpDev = DevDp(s, gDev);
            if (s.Kv != null) dpDev += DpByKv(gDev, s.Kv.Value, results[s.Id].Rho);
            var ring = new RingResult
            {
                Id = s.Id, Name = s.Name, Q = s.Q, G = gDev, DpNet = dp, DpDev = dpDev, Dp = dp + dpDev,
                Path = path
            };
            rings.Add(ring);
            if (crit == null || ring.Dp > crit.Dp) crit = ring;
        }
        var minValve = minValveDp;
        foreach (var rg in rings)
        {
            rg.Excess = crit != null ? crit.Dp - rg.Dp : 0;
            rg.ValveDp = rg.Excess + minValve;
            rg.KvReq = rg.ValveDp > 0 ? Kv(rg.G, rg.ValveDp, results[rg.Id].Rho) : 0;
            rg.Imbalance = crit != null && crit.Dp > 0 ? rg.Excess / crit.Dp : 0;
        }

        /* невязка в узлах */
        var nodes = new List<NodeImbalance>();
        double MaxRingFrom(string id)
        {
            var n = byId[id];
            var best = 0.0;
            if (IsTerm(id)) best = DevDp(n.Src, GOf(n.Src.Q)) + (n.Src.Kv != null ? DpByKv(GOf(n.Src.Q), n.Src.Kv.Value, results[id].Rho) : 0);
            foreach (var c in n.Children)
            {
                var v = MaxRingFrom(c);
                if (v > best) best = v;
            }
            return best + results[id].DP;
        }
        foreach (var kv in byId)
        {
            var ch = kv.Value.Children;
            if (ch.Count < 2) continue;
            var vals = new List<(string Id, double Dp)>();
            var mx = 0.0;
            var mn = 1e18;
            foreach (var c in ch)
            {
                var vv = MaxRingFrom(c);
                vals.Add((c, vv));
                if (vv > mx) mx = vv;
                if (vv < mn) mn = vv;
            }
            nodes.Add(new NodeImbalance { Id = kv.Key, Branches = vals, Mismatch = mx > 0 ? (mx - mn) / mx : 0 });
        }

        var list = new List<NetResult>();
        foreach (var s in segments ?? new List<NetSegment>()) list.Add(results[s.Id]);
        var head = crit != null ? crit.Dp * (reserve == 0 ? 1.1 : reserve) : 0;
        var rhoNet = fluidKind != null && !HeatTransferFluid.IsWater(fluidKind, fluidConc) && list.Count > 0
            ? list[0].Rho : 1000;
        var flowSum = 0.0;
        foreach (var r in roots) flowSum += results[r].G;
        return new NetworkResult
        {
            Segments = list, Rings = rings, Critical = crit, Nodes = nodes,
            PumpHead = head, PumpHeadM = head / (OvMath.G * rhoNet), Dt = dt,
            Fluid = fluidKind != null && !HeatTransferFluid.IsWater(fluidKind, fluidConc)
                ? HeatTransferFluid.Props(fluidKind, fluidConc, tmNet) : null,
            Flow = flowSum
        };
    }

    private class NetAcc
    {
        public NetSegment Src;
        public List<string> Children = new List<string>();
        public double Qsum;
    }

    public class SinglePipeDevice
    {
        public double Q;        // требуемая теплоотдача, Вт
        public double QPipe;    // теплоотдача открытых труб, Вт
        public double? TIn;
    }

    public class SinglePipeDeviceResult
    {
        public int I;
        public double TEnter, TLeaveDev, TMean, DT, Q, Gdev, Factor, QNom;
    }

    /// <summary>Остывание теплоносителя в однотрубном стояке (Q = Qном·(ΔT/ΔTном)^m).</summary>
    public static (double G, double TEnd, List<SinglePipeDeviceResult> Devices) SinglePipe(
        double tS, double g, double alpha, double tIn, List<SinglePipeDevice> devices,
        double m = 1.3, double dtNom = 70, double tR = 70)
    {
        var t = tS == 0 ? 90 : tS;
        var G = g;
        var a = alpha == 0 ? 1 : alpha;
        var outp = new List<SinglePipeDeviceResult>();
        if (G == 0)
        {
            var qs = 0.0;
            foreach (var d in devices ?? new List<SinglePipeDevice>()) qs += d.Q + d.QPipe;
            G = Flow(qs, (tS == 0 ? 90 : tS) - tR);
        }
        var idx = 0;
        foreach (var d in devices ?? new List<SinglePipeDevice>())
        {
            var Q = d.Q;
            var ti = d.TIn ?? tIn;
            if (ti == 0) ti = 20;
            var gd = a * G;
            var tOutDev = t - Q / (1.163 * gd);
            var tMean = (t + tOutDev) / 2;
            var dt = tMean - ti;
            var k = dt > 0 ? Math.Pow(dt / dtNom, m) : 0;
            outp.Add(new SinglePipeDeviceResult
            {
                I = ++idx, TEnter = t, TLeaveDev = tOutDev, TMean = tMean, DT = dt, Q = Q,
                Gdev = gd, Factor = k, QNom = k > 0 ? Q / k : 0
            });
            t = t - (Q + d.QPipe) / (1.163 * G);
        }
        return (G, t, outp);
    }

    public class PipeHeatInput
    {
        public double T;        // температура теплоносителя
        public double TAir = 20;
        public double DOut = 0.0268;
        public double Ins;      // толщина изоляции, мм
        public double Lambda = 0.04;
        public double Eps = 0.9;
        public double? Alpha;   // заданный общий коэффициент теплоотдачи
    }

    public class PipeHeatResult
    {
        public double Q, Alpha, TSurf, D, Rins;
    }

    /// <summary>Теплоотдача 1 м трубы, Вт/м (свободная конвекция горизонтального цилиндра + излучение).</summary>
    public static PipeHeatResult PipeHeat(PipeHeatInput p)
    {
        var t = p.T;
        var ta = p.TAir;
        var D0 = p.DOut == 0 ? 0.0268 : p.DOut;
        var s = p.Ins / 1000;
        var lam = p.Lambda == 0 ? 0.04 : p.Lambda;
        var eps = p.Eps == 0 ? 0.9 : p.Eps;
        var sigma = 5.67e-8;
        var dT = t - ta;
        if (Math.Abs(dT) < 1e-9 || D0 <= 0)
            return new PipeHeatResult { Q = 0, Alpha = 0, TSurf = t, D = D0 };

        double AlphaOut(double ts, double D)
        {
            var d = Math.Abs(ts - ta);
            if (p.Alpha != null) return p.Alpha.Value;
            var ac = d > 1e-6 ? 1.32 * Math.Pow(d / D, 0.25) : 0;
            var T1 = ts + 273.15;
            var T2 = ta + 273.15;
            var ar = Math.Abs(T1 - T2) > 1e-6
                ? eps * sigma * (Math.Pow(T1, 4) - Math.Pow(T2, 4)) / (T1 - T2)
                : 4 * eps * sigma * Math.Pow(T2, 3);
            return ac + ar;
        }

        if (!(s > 0))
        {
            var a0 = AlphaOut(t, D0);
            return new PipeHeatResult { Q = Math.PI * D0 * a0 * dT, Alpha = a0, TSurf = t, D = D0 };
        }
        var D = D0 + 2 * s;
        var rins = Math.Log(D / D0) / (2 * Math.PI * lam);
        var ts2 = ta + dT * 0.1;
        var a = 10.0;
        var q = 0.0;
        for (var i = 0; i < 30; i++)
        {
            a = AlphaOut(ts2, D);
            q = dT / (rins + 1 / (a * Math.PI * D));
            var tsNew = ta + q / (a * Math.PI * D);
            if (Math.Abs(tsNew - ts2) < 1e-4) { ts2 = tsNew; break; }
            ts2 = tsNew;
        }
        return new PipeHeatResult { Q = q, Alpha = a, TSurf = ts2, D = D, Rins = rins };
    }

    public class TwoPipeSegment : NetSegment
    {
        public double? LSup;      // длина подающей трубы (иначе l/2)
        public double DOut;       // наружный диаметр, м
        public double TAir = 20;
        public double? Ins;
        public double? LambdaIns;
        public double? Eps;
    }

    public class TwoPipeSegResult
    {
        public string Id, Name;
        public double G, L, DOut, TAir, Q, Qseg, TStart, TEnd, Drop;
    }

    public class TwoPipeDeviceResult
    {
        public string Id, Name;
        public double Q, G, TEnter, TLeave, TMean, TMeanDesign, Drop, Factor, Extra, TIn;
    }

    public class TwoPipeCoolingResult
    {
        public List<TwoPipeSegResult> Segments = new List<TwoPipeSegResult>();
        public List<TwoPipeDeviceResult> Devices = new List<TwoPipeDeviceResult>();
        public TwoPipeDeviceResult Worst;
        public double QSupply, QReturn, MaxDrop;
        public bool Cool;
        public string Note, Src;
    }

    /// <summary>Остывание (нагрев) теплоносителя в подающих трубопроводах двухтрубной системы.</summary>
    public static TwoPipeCoolingResult TwoPipeCooling(List<TwoPipeSegment> segments, SegmentInput opt = null,
        double tS = 80, double tR = 60, double tIn = 20, double m = 1.3,
        string fluidKind = null, double fluidConc = 0, double tAir = 20,
        double ins = 0, double lambda = 0.04, double eps = 0.9, NetworkResult result = null)
    {
        var net = new List<NetSegment>();
        foreach (var s in segments) net.Add(s);
        var res = result ?? Network(net, opt, tS: tS, tR: tR, fluidKind: fluidKind, fluidConc: fluidConc);
        var tS2 = tS == 0 ? 80 : tS;
        var tR2 = tR == 0 ? 60 : tR;
        var tm0 = (tS2 + tR2) / 2;
        var mExp = m == 0 ? 1.3 : m;
        var cool = tS2 < tR2;
        var cw = HeatTransferFluid.CWh(fluidKind, fluidConc, tm0);
        var byId = new Dictionary<string, TwoPipeAcc>();
        var roots = new List<string>();
        var i = 0;
        foreach (var s in segments ?? new List<TwoPipeSegment>())
            byId[s.Id] = new TwoPipeAcc { Src = s, R = res.Segments[i++] };
        foreach (var s in segments ?? new List<TwoPipeSegment>())
        {
            if (!string.IsNullOrEmpty(s.Parent) && byId.ContainsKey(s.Parent)) byId[s.Parent].Children.Add(s.Id);
            else roots.Add(s.Id);
        }
        var outp = new Dictionary<string, TwoPipeSegResult>();
        var total = 0.0;
        var totalRet = 0.0;
        var devices = new List<TwoPipeDeviceResult>();
        var maxDrop = 0.0;
        TwoPipeDeviceResult worst = null;

        void Walk(string id, double tStart)
        {
            var n = byId[id];
            var s = n.Src;
            var G = n.R.G;
            var l = s.LSup ?? s.L / 2;
            var dOut = s.DOut != 0 ? s.DOut : n.R.D * 1.25;
            var ta = s.TAir != 0 ? s.TAir : (tAir == 0 ? 20 : tAir);
            var hp = new PipeHeatInput
            {
                TAir = ta, DOut = dOut,
                Ins = s.Ins ?? ins,
                Lambda = s.LambdaIns ?? lambda,
                Eps = s.Eps ?? eps
            };
            var tEnd = tStart;
            var q = 0.0;
            for (var k = 0; k < 3; k++)
            {
                hp.T = (tStart + tEnd) / 2;
                q = PipeHeat(hp).Q;
                tEnd = G > 0 ? tStart - q * l / (cw * G) : tStart;
            }
            var qp = q * l;
            total += qp;
            var hr = new PipeHeatInput { TAir = ta, DOut = dOut, Ins = hp.Ins, Lambda = hp.Lambda, Eps = hp.Eps, T = tR2 };
            totalRet += PipeHeat(hr).Q * l;
            var o = new TwoPipeSegResult
            {
                Id = id, Name = s.Name, G = G, L = l, DOut = dOut, TAir = ta, Q = q, Qseg = qp,
                TStart = tStart, TEnd = tEnd, Drop = tS2 - tEnd
            };
            outp[id] = o;
            if (Math.Abs(o.Drop) > Math.Abs(maxDrop)) maxDrop = o.Drop;
            var isTerm = s.Terminal || (s.Q > 0 && n.Children.Count == 0);
            if (isTerm)
            {
                var qd = s.Q;
                var ti = s.TIn ?? tIn;
                if (ti == 0) ti = cool ? 24 : 20;
                var gd = HeatTransferFluid.Flow(qd, Math.Abs(tS2 - tR2), fluidKind, fluidConc, tm0);
                var tOutD = gd > 0 ? tEnd - (cool ? -1 : 1) * qd / (cw * gd) : tEnd;
                var tmD = (tEnd + tOutD) / 2;
                var dtD = Math.Abs(tm0 - ti);
                var dtF = Math.Abs(tmD - ti);
                var kk = dtF > 0 ? Math.Pow(dtD / dtF, mExp) : 0;
                var dev = new TwoPipeDeviceResult
                {
                    Id = id, Name = s.Name, Q = qd, G = gd, TEnter = tEnd, TLeave = tOutD, TMean = tmD,
                    TMeanDesign = tm0, Drop = tS2 - tEnd, Factor = kk, Extra = kk - 1, TIn = ti
                };
                devices.Add(dev);
                if (worst == null || dev.Extra > worst.Extra) worst = dev;
            }
            foreach (var c in n.Children) Walk(c, tEnd);
        }
        foreach (var r in roots) Walk(r, tS2);

        var list = new List<TwoPipeSegResult>();
        foreach (var s in segments ?? new List<TwoPipeSegment>()) list.Add(outp[s.Id]);
        return new TwoPipeCoolingResult
        {
            Segments = list, Devices = devices, Worst = worst,
            QSupply = total, QReturn = totalRet, MaxDrop = maxDrop, Cool = cool,
            Note = cool ? "Холодоснабжение: показан нагрев холодоносителя в подающих трубах от окружающего воздуха"
                : "Отопление: остывание теплоносителя в подающих трубах",
            Src = "Теплоотдача труб: свободная конвекция горизонтального цилиндра и излучение; поправка мощности прибора — по формуле Q = Qном·(Δtср/Δtном)^m"
        };
    }

    private class TwoPipeAcc
    {
        public TwoPipeSegment Src;
        public NetResult R;
        public List<string> Children = new List<string>();
    }
}
