using System;
using System.Collections.Generic;

namespace NPlugin.Core.Calc;

/// <summary>
/// Аэродинамический расчёт воздуховодов: dэ = 2ab/(a+b), λ = 0,11·(kэ/dэ + 68ν/(v·dэ))^0,25
/// (эквивалентно R = 0,066·(0,0001 + 0,0010676/v)^0,25·v²/dэ^1,25 при kэ = 0,1 мм, ν = 15,7·10⁻⁶ м²/с),
/// подбор сечений, расчёт сети, главное направление, дросселирование ответвлений.
/// </summary>
public static class Aerodynamics
{
    public static readonly double[] RoundSizes = { 100, 125, 160, 200, 250, 315, 355, 400, 450, 500, 560, 630, 710, 800, 900, 1000, 1120, 1250, 1400, 1600, 1800, 2000 };
    public static readonly double[] RectSizes = { 100, 150, 200, 250, 300, 400, 500, 600, 800, 1000, 1200, 1250, 1600, 2000 };

    /// <summary>Шероховатость kэ, мм.</summary>
    public static readonly Dictionary<string, double> Rough = new Dictionary<string, double>
    {
        ["steel"] = 0.1, ["plastic"] = 0.01, ["brick"] = 4, ["concrete"] = 1.5, ["flex"] = 1.0, ["gypsum"] = 1.0
    };

    public class GeomInput
    {
        public string Shape;    // 'round' | 'rect'
        public double D;        // мм
        public double A, B;     // мм
        public double? F;       // м² (можно задать явно)
        public double? De;      // м
        public double? Pi;
    }

    public class GeomResult
    {
        public double F, De;
    }

    public static GeomResult Geom(GeomInput s)
    {
        GeomResult g;
        var pi = s.Pi ?? Math.PI;
        if (s.Shape == "round" || (s.D != 0 && s.A == 0))
        {
            var d = s.D / 1000;
            g = new GeomResult { F = pi * d * d / 4, De = d };
        }
        else
        {
            var a = s.A / 1000;
            var b = s.B / 1000;
            g = new GeomResult { F = a * b, De = a + b > 0 ? 2 * a * b / (a + b) : 0 };
        }
        if (s.F != null) g.F = s.F.Value;
        if (s.De != null) g.De = s.De.Value;
        return g;
    }

    public class SegmentInput
    {
        public double L;        // м³/ч
        public string Shape;
        public double A, B, D;  // мм
        public double? F;       // м²
        public double? De;      // м
        public double Len;      // м
        public double Zeta;
        public double? K;       // мм
        public double? Rho;
        public double? Nu;
        public double? Beta;    // поправка на шероховатость
        public bool ForceAltshul;
        public double? Pi;
    }

    public class SegmentResult
    {
        public double L, F, De, V, Re, Lambda, Pd, R, SegL, Rl, Zeta, Z, DP, Cum;
        public string Id;
    }

    public static SegmentResult Segment(SegmentInput s, SegmentInput opt = null)
    {
        if (opt != null)
        {
            if (s.L == 0) s.L = opt.L;
            if (s.Shape == null) s.Shape = opt.Shape;
            if (s.A == 0) s.A = opt.A;
            if (s.B == 0) s.B = opt.B;
            if (s.D == 0) s.D = opt.D;
            if (s.F == null) s.F = opt.F;
            if (s.De == null) s.De = opt.De;
            if (s.Len == 0) s.Len = opt.Len;
            if (s.Zeta == 0) s.Zeta = opt.Zeta;
            if (s.K == null) s.K = opt.K;
            if (s.Rho == null) s.Rho = opt.Rho;
            if (s.Nu == null) s.Nu = opt.Nu;
            if (s.Beta == null) s.Beta = opt.Beta;
            if (s.Pi == null) s.Pi = opt.Pi;
        }
        var g = Geom(new GeomInput { Shape = s.Shape, D = s.D, A = s.A, B = s.B, F = s.F, De = s.De, Pi = s.Pi });
        var L = s.L;
        var rho = s.Rho ?? 1.2;
        var nu = s.Nu ?? 15.7e-6;
        var k = (s.K ?? 0.1) / 1000;
        var v = g.F > 0 ? L / 3600 / g.F : 0;
        var re = nu > 0 ? v * g.De / nu : 0;
        var lam = v > 0 && g.De > 0
            ? (re < 2320 && !s.ForceAltshul ? 64 / re : 0.11 * Math.Pow(k / g.De + 68 / re, 0.25))
            : 0;
        var pd = rho * v * v / 2;
        var R = g.De > 0 ? lam / g.De * pd : 0;
        if (s.Beta != null) R *= s.Beta.Value;
        var rl = R * s.Len;
        var Z = s.Zeta * pd;
        return new SegmentResult
        {
            L = L, F = g.F, De = g.De, V = v, Re = re, Lambda = lam, Pd = pd, R = R,
            SegL = s.Len, Rl = rl, Zeta = s.Zeta, Z = Z, DP = rl + Z
        };
    }
    public class TableResult
    {
        public List<SegmentResult> Rows = new List<SegmentResult>();
        public double Sum, Total;
    }

    public static TableResult Table(List<SegmentInput> rows, SegmentInput opt = null, double reserve = 1)
    {
        var outp = new TableResult();
        var cum = 0.0;
        foreach (var row in rows ?? new List<SegmentInput>())
        {
            var r = Segment(row, opt);
            cum += r.DP;
            r.Cum = cum;
            outp.Rows.Add(r);
        }
        outp.Sum = cum;
        outp.Total = cum * (reserve == 0 ? 1 : reserve);
        return outp;
    }

    public class SizeResult
    {
        public double? D;
        public double? A, B;
        public double? Area;
        public SegmentResult Seg;
        public bool Ok;
    }

    /// <summary>Подбор сечения: круглое — минимальный диаметр; прямоугольное — по высоте b или соотношению ≤ 1:4.</summary>
    public static SizeResult Size(double l, string shape = null, double vmax = 4, double[] sizes = null, double? fixB = null)
    {
        if (shape == "round")
        {
            var ds = sizes ?? RoundSizes;
            for (var i = 0; i < ds.Length; i++)
            {
                var s = Segment(new SegmentInput { L = l, D = ds[i], Shape = "round", Len = 1 });
                if (s.V <= vmax + 1e-9) return new SizeResult { D = ds[i], Seg = s, Ok = true };
            }
            var lastSeg = Segment(new SegmentInput { L = l, D = ds[ds.Length - 1], Shape = "round", Len = 1 });
            return new SizeResult { D = ds[ds.Length - 1], Seg = lastSeg, Ok = false };
        }
        var rs = sizes ?? RectSizes;
        SizeResult best = null;
        for (var i = 0; i < rs.Length; i++)
        {
            for (var j = 0; j < rs.Length; j++)
            {
                var a = rs[i];
                var b = rs[j];
                if (fixB != null && b != fixB.Value) continue;
                if (a < b || a / b > 4) continue;
                var sg = Segment(new SegmentInput { L = l, A = a, B = b, Len = 1 });
                if (sg.V > vmax + 1e-9) continue;
                var area = a * b;
                if (best == null || area < best.Area.Value || (area == best.Area.Value && a - b < best.A.Value - best.B.Value))
                    best = new SizeResult { A = a, B = b, Area = area, Seg = sg, Ok = true };
            }
        }
        return best ?? new SizeResult
        {
            A = rs[rs.Length - 1],
            B = fixB ?? rs[rs.Length - 1],
            Seg = null,
            Ok = false
        };
    }

    public class NetSegment
    {
        public string Id;
        public string Parent;
        public double Lend;     // расход на конце (воздухораспределитель)
        public double? L;       // заданный расход участка
        public double Len;
        public double A, B, D;
        public string Shape;
        public bool AutoSize;
        public double Vmax;
        public double? FixB;
        public double Zeta;
        public double DpDev;    // потери в приборе на конце
        public string Name;
        public double? K;
    }

    public class NetResult
    {
        public string Id, Parent, Name;
        public double L, SegL, Zeta, DP, Pd;
        public GeomResult Size;
        public string Shape;
        public bool Picked;
        public string IdRef;
    }

    public class EndResult
    {
        public string Id, Name;
        public double L, Dp, Excess, Mismatch, ThrottleZeta;
        public List<string> Path = new List<string>();
        public EquipmentCatalog.DamperSettingResult Damper;
    }

    public class NetworkResult
    {
        public List<NetResult> Segments = new List<NetResult>();
        public List<EndResult> Ends = new List<EndResult>();
        public EndResult Critical;
        public double FanPressure, L;
    }

    /// <summary>Расчёт сети воздуховодов (дерево): потери, главное направление, избытки на ответвлениях.</summary>
    public static NetworkResult Network(List<NetSegment> segments, SegmentInput opt = null,
        double vmax = 4, double reserve = 1.1, string damper = null)
    {
        var byId = new Dictionary<string, NetAcc>();
        var roots = new List<string>();
        foreach (var s in segments ?? new List<NetSegment>()) byId[s.Id] = new NetAcc { Src = s };
        foreach (var s in segments ?? new List<NetSegment>())
        {
            if (!string.IsNullOrEmpty(s.Parent) && byId.ContainsKey(s.Parent)) byId[s.Parent].Children.Add(s.Id);
            else roots.Add(s.Id);
        }

        double Flow(string id)
        {
            var n = byId[id];
            var q = n.Src.Lend;
            foreach (var c in n.Children) q += Flow(c);
            n.L = n.Src.L ?? q;
            return n.L.Value;
        }
        foreach (var r in roots) Flow(r);

        var res = new Dictionary<string, NetResult>();
        foreach (var s in segments ?? new List<NetSegment>())
        {
            var n = byId[s.Id];
            GeomResult geo;
            bool picked;
            SegmentInput segInp;
            if (s.AutoSize || (s.A == 0 && s.D == 0))
            {
                var pr = Size(n.L.Value, s.Shape, s.Vmax != 0 ? s.Vmax : vmax, fixB: s.FixB);
                picked = true;
                if (s.Shape == "round")
                {
                    geo = Geom(new GeomInput { Shape = "round", D = pr.D.Value });
                    segInp = new SegmentInput { L = n.L.Value, Len = s.Len, Zeta = s.Zeta, K = s.K, D = pr.D.Value, Shape = "round" };
                }
                else
                {
                    geo = Geom(new GeomInput { A = pr.A.Value, B = pr.B.Value });
                    segInp = new SegmentInput { L = n.L.Value, Len = s.Len, Zeta = s.Zeta, K = s.K, A = pr.A.Value, B = pr.B.Value };
                }
            }
            else
            {
                picked = false;
                geo = Geom(new GeomInput { Shape = s.Shape, A = s.A, B = s.B, D = s.D });
                segInp = new SegmentInput { L = n.L.Value, Len = s.Len, Zeta = s.Zeta, K = s.K, A = s.A, B = s.B, D = s.D, Shape = s.Shape };
            }
            var r = Segment(segInp, opt);
            res[s.Id] = new NetResult
            {
                Id = s.Id, Parent = s.Parent, Name = s.Name,
                L = r.L, SegL = s.Len, Zeta = s.Zeta, DP = r.DP, Pd = r.Pd,
                Size = geo, Shape = s.Shape == "round" || (s.D != 0 && s.A == 0) ? "round" : "rect",
                Picked = picked
            };
        }

        var ends = new List<EndResult>();
        EndResult crit = null;
        foreach (var s in segments ?? new List<NetSegment>())
        {
            if (byId[s.Id].Children.Count > 0) continue;
            var dp = s.DpDev;
            var cur = s.Id;
            var path = new List<string>();
            var guard = 0;
            while (!string.IsNullOrEmpty(cur) && res.ContainsKey(cur) && guard++ < 10000)
            {
                path.Add(cur);
                dp += res[cur].DP;
                cur = byId[cur].Src.Parent;
            }
            var e = new EndResult { Id = s.Id, Name = s.Name, L = byId[s.Id].L.Value, Dp = dp, Path = path };
            ends.Add(e);
            if (crit == null || dp > crit.Dp) crit = e;
        }
        foreach (var e in ends)
        {
            e.Excess = crit != null ? crit.Dp - e.Dp : 0;
            e.Mismatch = crit != null && crit.Dp > 0 ? e.Excess / crit.Dp : 0;
            e.ThrottleZeta = ThrottleZeta(e.Excess, res[e.Id].Pd);
            if (crit != null && e.Id != crit.Id)
                e.Damper = EquipmentCatalog.DamperSetting(damper ?? (res[e.Id].Shape == "rect" ? "rect" : "round"), e.Excess, res[e.Id].Pd);
        }
        var list = new List<NetResult>();
        foreach (var s in segments ?? new List<NetSegment>()) list.Add(res[s.Id]);
        var totalL = 0.0;
        foreach (var r in roots) totalL += byId[r].L.Value;
        return new NetworkResult
        {
            Segments = list, Ends = ends, Critical = crit,
            FanPressure = crit != null ? crit.Dp * (reserve == 0 ? 1.1 : reserve) : 0,
            L = totalL
        };
    }

    /// <summary>Требуемый КМС дросселя для гашения избытка давления ΔP при динамическом давлении Pd.</summary>
    public static double ThrottleZeta(double excess, double pd) => pd > 0 ? excess / pd : 0;

    private class NetAcc
    {
        public NetSegment Src;
        public List<string> Children = new List<string>();
        public double? L;
    }
}
