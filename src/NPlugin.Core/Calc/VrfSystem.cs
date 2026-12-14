using System;
using System.Collections.Generic;

namespace NPlugin.Core.Calc;

/// <summary>
/// VRF: подбор внутренних и наружного блоков, диаметры фреонопроводов, разветвители (рефнеты),
/// дозаправка хладагента, проверка длин, перепадов высот и концентрации хладагента в помещениях.
/// Данные — Daikin VRV IV+ (тепловой насос RXYQ8-20U, R410A): руководство по монтажу 4P546220-1G,
/// каталог VRV ECPEN26-200; внутренние блоки — кассетные FXFQ-B.
/// </summary>
public static class VrfSystem
{
    public class OutdoorBlock
    {
        public string Model;
        public double Hp, Index, Qc, Charge;
    }

    public class IndoorBlock
    {
        public string Model;
        public double Cls, Index, Qc;
    }

    public static readonly List<OutdoorBlock> Outdoors = new List<OutdoorBlock>
    {
        new OutdoorBlock { Model = "RXYQ8U", Hp = 8, Index = 200, Qc = 22.4, Charge = 5.9 },
        new OutdoorBlock { Model = "RXYQ10U", Hp = 10, Index = 250, Qc = 28.0, Charge = 6.0 },
        new OutdoorBlock { Model = "RXYQ12U", Hp = 12, Index = 300, Qc = 33.5, Charge = 6.3 },
        new OutdoorBlock { Model = "RXYQ14U", Hp = 14, Index = 350, Qc = 40.0, Charge = 10.3 },
        new OutdoorBlock { Model = "RXYQ16U", Hp = 16, Index = 400, Qc = 45.0, Charge = 11.3 },
        new OutdoorBlock { Model = "RXYQ18U", Hp = 18, Index = 450, Qc = 50.4, Charge = 11.7 },
        new OutdoorBlock { Model = "RXYQ20U", Hp = 20, Index = 500, Qc = 52.0, Charge = 11.8 }
    };

    public static readonly List<IndoorBlock> Indoors = new List<IndoorBlock>
    {
        new IndoorBlock { Model = "FXFQ20B", Cls = 20, Index = 20, Qc = 2.2 },
        new IndoorBlock { Model = "FXFQ25B", Cls = 25, Index = 25, Qc = 2.8 },
        new IndoorBlock { Model = "FXFQ32B", Cls = 32, Index = 31.25, Qc = 3.6 },
        new IndoorBlock { Model = "FXFQ40B", Cls = 40, Index = 40, Qc = 4.5 },
        new IndoorBlock { Model = "FXFQ50B", Cls = 50, Index = 50, Qc = 5.6 },
        new IndoorBlock { Model = "FXFQ63B", Cls = 63, Index = 62.5, Qc = 7.1 },
        new IndoorBlock { Model = "FXFQ80B", Cls = 80, Index = 80, Qc = 9.0 },
        new IndoorBlock { Model = "FXFQ100B", Cls = 100, Index = 100, Qc = 11.2 },
        new IndoorBlock { Model = "FXFQ125B", Cls = 125, Index = 125, Qc = 14.0 }
    };

    public const double CrMin = 0.5, CrMax = 1.3, MaxIu = 64;

    /// <summary>Ограничения трасс (каталог RXYQ-U): фактическая/эквивалентная/общая длина, перепады.</summary>
    public static class Limits
    {
        public const double Actual = 165, Equiv = 190, Total = 1000;
        public const double AfterFirst = 40, AfterFirstMax = 90;
        public const double H1Up = 50, H1Down = 40, H2 = 30;
    }

    /// <summary>Удельная дозаправка на 1 м жидкостной трубы, кг/м (руководство, п. 14.4.3).</summary>
    private static readonly double[][] LiqWTable =
    {
        new[] { 22.2, 0.37 }, new[] { 19.1, 0.26 }, new[] { 15.9, 0.18 },
        new[] { 12.7, 0.12 }, new[] { 9.5, 0.059 }, new[] { 6.4, 0.022 }
    };

    /// <summary>Практический предел концентрации R410A, кг/м³ (EN 378-1, прил. C).</summary>
    public const double LimitR410A = 0.44;

    public static double? LiqW(double d)
    {
        foreach (var row in LiqWTable)
            if (Math.Abs(row[0] - d) < 0.05) return row[1];
        return null;
    }

    public static OutdoorBlock Outdoor(string model)
    {
        foreach (var o in Outdoors)
            if (o.Model == model || o.Hp.ToString() == model) return o;
        return null;
    }

    public static IndoorBlock Indoor(string model)
    {
        foreach (var b in Indoors)
            if (b.Model == model || b.Cls.ToString() == model) return b;
        return null;
    }

    public class IndoorSelection : IndoorBlock
    {
        public int Units;
        public double Need;
        public bool Ok;
    }

    /// <summary>Подбор внутреннего блока по полной холодильной нагрузке помещения (Вт).</summary>
    public static IndoorSelection SelectIndoor(double q, double reserve = 1, int units = 1)
    {
        var need = q / 1000 * reserve;
        var n = Math.Max(1, (int)Math.Round(units == 0 ? 1.0 : units));
        foreach (var b in Indoors)
            if (b.Qc * n >= need - 1e-9)
                return new IndoorSelection { Model = b.Model, Cls = b.Cls, Index = b.Index, Qc = b.Qc, Units = n, Need = need, Ok = true };
        var big = Indoors[Indoors.Count - 1];
        var k = (int)Math.Ceiling(need / big.Qc);
        return SelectIndoor(q, reserve, k);
    }

    /// <summary>Трубы к внутреннему блоку (участок E) по классу блока, мм.</summary>
    public static (double Gas, double Liq) PipeIu(double cls)
    {
        if (cls <= 50) return (12.7, 6.4);
        if (cls <= 140) return (15.9, 9.5);
        if (cls <= 200) return (19.1, 9.5);
        return (22.2, 9.5);
    }

    /// <summary>Трубы между разветвителями (участок D) по суммарному индексу блоков после участка, мм.</summary>
    public static (double Gas, double Liq) PipeBranch(double idx)
    {
        if (idx < 150) return (15.9, 9.5);
        if (idx < 200) return (19.1, 9.5);
        if (idx < 290) return (22.2, 9.5);
        if (idx < 420) return (28.6, 12.7);
        if (idx < 640) return (28.6, 15.9);
        if (idx < 920) return (34.9, 19.1);
        return (41.3, 19.1);
    }

    /// <summary>Магистраль от наружного блока до первого разветвителя; при экв. длине ≥ 90 м — увеличенный размер.</summary>
    public static (double Gas, double Liq, bool Up, double StdGas, double StdLiq) PipeMain(double hp, bool eqLong)
    {
        double gas, liq, upGas, upLiq;
        if (hp <= 8) { gas = 19.1; liq = 9.5; upGas = 22.2; upLiq = 12.7; }
        else if (hp <= 10) { gas = 22.2; liq = 9.5; upGas = 25.4; upLiq = 12.7; }
        else if (hp <= 14) { gas = 28.6; liq = 12.7; upGas = 28.6; upLiq = 15.9; }
        else if (hp <= 16) { gas = 28.6; liq = 12.7; upGas = 31.8; upLiq = 15.9; }
        else { gas = 28.6; liq = 15.9; upGas = 31.8; upLiq = 19.1; }
        return eqLong ? (upGas, upLiq, true, gas, liq) : (gas, liq, false, gas, liq);
    }

    public static string Refnet(double idx, bool first, double hp)
    {
        if (first) return hp <= 10 ? "KHRQ22M29T9" : "KHRQ22M64T";
        if (idx < 200) return "KHRQ22M20T";
        if (idx < 290) return "KHRQ22M29T9";
        if (idx < 640) return "KHRQ22M64T";
        return "KHRQ22M75T";
    }

    public static string Header(double idx, double gasAbove)
    {
        if (idx >= 640 || gasAbove >= 34.9) return "KHRQ22M75H";
        if (idx >= 290) return "KHRQ22M64H";
        return "KHRQ22M29H";
    }

    /// <summary>Параметр A дозаправки, кг.</summary>
    public static double ParamA(double lenFar, double cr, double hp)
    {
        var col = hp <= 8 ? 0 : hp <= 14 ? 1 : 2;
        var c = cr * 100;
        if (lenFar <= 30) return c <= 105 ? new[] { 0.0, 0.0, 0.5 }[col] : new[] { 0.5, 0.5, 1.0 }[col];
        if (c <= 70) return new[] { 0.0, 0.0, 0.5 }[col];
        if (c <= 85) return new[] { 0.3, 0.5, 1.0 }[col];
        if (c <= 105) return new[] { 0.7, 1.0, 1.5 }[col];
        return new[] { 1.2, 1.5, 2.0 }[col];
    }

    /// <summary>Параметр C (кг): при CR ≥ 100 % и числе внутренних блоков N ≥ hp/2 — C = 0,1·N.</summary>
    public static double ParamC(int n, double cr, double hp)
        => cr >= 1 - 1e-9 && n >= hp / 2 ? 0.1 * n : 0;

    public class IuInput
    {
        public string Model;
        public double Q;      // Вт
        public string Name;
        public string Room;
        public double V;      // объём помещения, м³
    }

    public class NodeInput
    {
        public string Id;
        public string Parent; // null — от наружного блока
        public double L;      // длина трубы от родителя, м
        public double Z;      // отметка узла относительно наружного блока, м
        public string Type;   // 'joint' | 'header' | 'iu'
        public IuInput Iu;
    }

    public class SystemInput
    {
        public string Outdoor;    // модель или 'auto'
        public double Load;       // Вт, совпадающий максимум; иначе сумма блоков
        public double Reserve = 1;
        public List<NodeInput> Nodes = new List<NodeInput>();
        public double EquivAdd;   // добавка к фактической длине на фитинги
        public double EquivLength; // заданная эквивалентная длина (если > 0 — используется для проверки ≥ 90 м)
    }

    public class IuResult
    {
        public string Id, Name, Room, Model;
        public double Q, Cls, Index, Units, Qc, V, Z;
    }

    public class SegmentResult
    {
        public string Id, Parent, Kind, To;
        public double L, Index, Gas, Liq;
    }

    public class JointResult
    {
        public string Id, Kind, Kit;
        public int Branches;
        public double Index;
        public bool First;
    }

    public class CheckResult
    {
        public string Name;
        public double Value, Limit;
        public string Unit = "м";
        public bool Ok;
        public string Note;
    }

    public class ConcentrationResult
    {
        public string Id, Room;
        public double V, C;
        public bool Ok;
    }

    public class ChargeResult
    {
        public double Pipes, A, C, R, Factory, Total;
    }

    public class LayoutItem
    {
        public string Id, Parent, Label, Kind;
        public double X, Y;
    }

    public class SystemResult
    {
        public OutdoorBlock Outdoor;
        public double CR, IndexSum, Load;
        public List<IuResult> Indoor = new List<IuResult>();
        public List<SegmentResult> Segments = new List<SegmentResult>();
        public List<JointResult> Joints = new List<JointResult>();
        public List<(double D, double L)> Liquid = new List<(double, double)>();
        public ChargeResult Charge = new ChargeResult();
        public (double Far, string FarId, double Equiv, double Total, double AfterFirst, bool MainUp) Lengths;
        public List<CheckResult> Checks = new List<CheckResult>();
        public List<ConcentrationResult> Concentration = new List<ConcentrationResult>();
        public List<LayoutItem> Layout = new List<LayoutItem>();
        public List<string> Warnings = new List<string>();
        public List<string> Notes = new List<string>
        {
            "Диаметры, разветвители и дозаправка — по руководству по монтажу Daikin 4P546220-1G (п. 14.1.2, 14.1.3, 14.4.3)",
            "Ограничения длин и перепадов — по каталогу Daikin VRV (RXYQ-U)",
            "Индексы классов 32 и 63 приняты 31,25 и 62,5",
            "Производительность с учётом длины трасс и коэффициента подключения проверьте в программе подбора Daikin"
        };
    }

    private class NodeAcc
    {
        public NodeInput N;
        public List<string> Kids = new List<string>();
        public IuResult Iu;
        public double Idx;
        public double Len;
    }

    /// <summary>Расчёт VRF-системы: блоки, трубы, рефнеты, дозаправка, ограничения.</summary>
    public static SystemResult System(SystemInput p)
    {
        var nodes = p.Nodes ?? new List<NodeInput>();
        var byId = new Dictionary<string, NodeAcc>();
        var roots = new List<string>();
        var warn = new List<string>();
        var ius = new List<IuResult>();

        foreach (var n in nodes)
            byId[n.Id] = new NodeAcc { N = n };
        foreach (var n in nodes)
        {
            if (!string.IsNullOrEmpty(n.Parent) && byId.TryGetValue(n.Parent, out var pa))
                pa.Kids.Add(n.Id);
            else roots.Add(n.Id);
        }

        /* внутренние блоки */
        var sumQ = 0.0;
        var sumIdx = 0.0;
        foreach (var nd in nodes)
        {
            if (nd.Type != "iu" && byId[nd.Id].Kids.Count > 0) continue;
            nd.Type = "iu";
            var iu = nd.Iu ?? new IuInput();
            IndoorBlock m = iu.Model != null ? Indoor(iu.Model) : null;
            IndoorSelection sel = null;
            if (m == null)
            {
                sel = SelectIndoor(iu.Q, p.Reserve == 0 ? 1 : p.Reserve);
                m = sel;
            }
            var rec = new IuResult
            {
                Id = nd.Id, Name = iu.Name ?? string.Empty, Room = iu.Room ?? string.Empty,
                Q = iu.Q, Model = m.Model, Cls = m.Cls,
                Index = m.Index * (sel != null ? sel.Units : 1),
                Units = sel != null ? sel.Units : 1,
                Qc = m.Qc * (sel != null ? sel.Units : 1),
                V = iu.V, Z = nd.Z
            };
            if (sel != null && sel.Units > 1)
                warn.Add("Помещение " + (rec.Room != string.Empty ? rec.Room : rec.Name) + ": нагрузка " + OvMath.Round(rec.Q / 1000, 1)
                    + " кВт больше крупнейшего блока — нужно " + sel.Units + " блока (поставьте отдельные блоки в модели)");
            byId[nd.Id].Iu = rec;
            ius.Add(rec);
            sumQ += rec.Q;
            sumIdx += rec.Index;
        }

        /* индексы после узлов и длины трасс */
        double Down(string id)
        {
            var b = byId[id];
            var s = b.Iu != null ? b.Iu.Index : 0;
            foreach (var k in b.Kids) s += Down(k);
            b.Idx = s;
            return s;
        }
        void Path(string id, double acc)
        {
            var b = byId[id];
            b.Len = acc + b.N.L;
            foreach (var k in b.Kids) Path(k, b.Len);
        }
        foreach (var r in roots) { Down(r); Path(r, 0); }

        var load = p.Load > 0 ? p.Load : sumQ;
        var reserve = p.Reserve == 0 ? 1 : p.Reserve;

        /* наружный блок */
        OutdoorBlock ou = p.Outdoor != null && p.Outdoor != "auto" ? Outdoor(p.Outdoor) : null;
        if (ou == null)
        {
            foreach (var o in Outdoors)
            {
                var cr = sumIdx / o.Index;
                if (o.Qc * 1000 >= load * reserve - 1e-6 && cr <= CrMax + 1e-9) { ou = o; break; }
            }
            if (ou == null)
            {
                ou = Outdoors[Outdoors.Count - 1];
                warn.Add("Нагрузка " + OvMath.Round(load / 1000, 1) + " кВт или индекс подключения больше, чем у одного наружного блока RXYQ20U — разделите систему или примите комбинацию модулей");
            }
        }
        var CR = sumIdx / ou.Index;
        if (CR > CrMax + 1e-9) warn.Add("Коэффициент подключения " + OvMath.Round(CR * 100, 0) + " % больше 130 %");
        if (CR < CrMin - 1e-9) warn.Add("Коэффициент подключения " + OvMath.Round(CR * 100, 0) + " % меньше 50 %");
        if (ius.Count > MaxIu) warn.Add("Внутренних блоков " + ius.Count + " — больше 64");
        if (ou.Qc * 1000 < load - 1e-6)
            warn.Add("Холодопроизводительность " + ou.Model + " " + ou.Qc + " кВт меньше нагрузки " + OvMath.Round(load / 1000, 1) + " кВт");

        /* длины */
        IuResult far = null;
        var total = 0.0;
        foreach (var n in nodes) total += n.L;
        foreach (var iu in ius)
            if (far == null || byId[iu.Id].Len > byId[far.Id].Len) far = iu;
        var lenFar = far != null ? byId[far.Id].Len : 0;
        var eq = lenFar + p.EquivAdd;
        var eqLong = p.EquivLength > 0 ? p.EquivLength >= 90 : eq >= 90;

        /* магистраль A */
        var mainSet = new HashSet<string>();
        string firstBranch = null;
        foreach (var r in roots)
        {
            var cur = r;
            var g = 0;
            while (cur != null && g++ < 10000)
            {
                var b = byId[cur];
                if (b.Iu != null) { if (firstBranch == null) mainSet.Add(cur); break; }
                mainSet.Add(cur);
                if (b.Kids.Count >= 2) { if (firstBranch == null) firstBranch = cur; break; }
                cur = b.Kids.Count == 1 ? b.Kids[0] : null;
            }
        }

        IuResult LeafIu(string id)
        {
            var b = byId[id];
            var g = 0;
            while (b != null && b.Iu == null && b.Kids.Count == 1 && g++ < 10000)
                b = byId[b.Kids[0]];
            return b != null ? b.Iu : null;
        }

        var afterFirst = 0.0;
        if (firstBranch != null)
            foreach (var iu in ius)
                afterFirst = Math.Max(afterFirst, byId[iu.Id].Len - byId[firstBranch].Len);

        var main = PipeMain(ou.Hp, eqLong);

        /* участки */
        var segs = new List<SegmentResult>();
        var joints = new List<JointResult>();
        var liq = new List<(double D, double L)>();
        void AddLiq(double d, double l)
        {
            for (var i = 0; i < liq.Count; i++)
                if (Math.Abs(liq[i].D - d) < 0.05) { liq[i] = (liq[i].D, liq[i].L + l); return; }
            liq.Add((d, l));
        }
        foreach (var n in nodes)
        {
            var b = byId[n.Id];
            var isMain = mainSet.Contains(n.Id);
            string kind;
            (double Gas, double Liq) pipe;
            var lf = b.Iu ?? (b.Kids.Count == 1 ? LeafIu(n.Id) : null);
            if (isMain) { kind = "A"; pipe = (main.Gas, main.Liq); }
            else if (lf != null) { kind = "E"; pipe = PipeIu(lf.Cls); }
            else
            {
                kind = "D";
                pipe = PipeBranch(b.Idx);
                if (pipe.Gas > main.Gas) pipe.Gas = main.Gas;
                if (pipe.Liq > main.Liq) pipe.Liq = main.Liq;
            }
            string to;
            if (b.Iu != null)
                to = b.Iu.Model + (b.Iu.Room != string.Empty ? " (" + b.Iu.Room + ")" : string.Empty);
            else if (b.Kids.Count < 2)
                to = "продолжение трассы";
            else
                to = n.Type == "header" || b.Kids.Count > 2 ? "коллектор" : "разветвитель";
            segs.Add(new SegmentResult
            {
                Id = n.Id, Parent = n.Parent, Kind = kind, L = n.L, Index = b.Idx,
                Gas = pipe.Gas, Liq = pipe.Liq, To = to
            });
            AddLiq(pipe.Liq, n.L);
            if (b.Iu == null && b.Kids.Count >= 2)
            {
                var nk = b.Kids.Count;
                var isHeader = n.Type == "header" || nk > 2;
                var gasAbove = kind == "A" ? main.Gas : pipe.Gas;
                var kit = isHeader ? Header(b.Idx, gasAbove) : Refnet(b.Idx, kind == "A", ou.Hp);
                joints.Add(new JointResult
                {
                    Id = n.Id, Kind = isHeader ? "header" : "joint", Branches = nk,
                    Index = b.Idx, Kit = kit, First = kind == "A"
                });
                if (isHeader && nk > 8) warn.Add("К коллектору " + n.Id + " присоединено " + nk + " ветвей — больше 8");
            }
        }

        /* дозаправка */
        var r0 = 0.0;
        foreach (var l in liq)
        {
            var w = LiqW(l.D);
            if (w == null) { warn.Add("Нет удельной заправки для жидкостной трубы Ø" + OvMath.Round(l.D, 1)); continue; }
            r0 += l.L * w.Value;
        }
        var A = ParamA(lenFar, CR, ou.Hp);
        var C = ParamC(ius.Count, CR, ou.Hp);
        var R = Math.Round((r0 + A + C) * 10) / 10;
        var totalCharge = ou.Charge + R;
        if (totalCharge >= 95)
            warn.Add("Общая заправка " + OvMath.Round(totalCharge, 1) + " кг — при 95 кг и более систему нужно разделить (заправка должна быть меньше 100 кг)");

        /* ограничения */
        var checks = new List<CheckResult>();
        void Chk(string name, double val, double lim, string unit = "м", string note = "")
        {
            var ok = val <= lim + 1e-9;
            checks.Add(new CheckResult { Name = name, Value = val, Limit = lim, Unit = unit, Ok = ok, Note = note });
            if (!ok) warn.Add(name + ": " + OvMath.Round(val, 1) + " > " + lim + " " + unit);
        }
        Chk("Фактическая длина до самого удалённого блока", lenFar, Limits.Actual);
        Chk("Эквивалентная длина до самого удалённого блока", eq, Limits.Equiv, "м",
            p.EquivAdd > 0 ? "фактическая + " + p.EquivAdd + " м на фитинги" : "принята равной фактической — добавьте фитинги по Engineering Data Book");
        Chk("Общая длина трубопроводов (в одну линию)", total, Limits.Total);
        if (firstBranch != null)
        {
            var okA = afterFirst <= Limits.AfterFirst + 1e-9;
            checks.Add(new CheckResult
            {
                Name = "Длина от первого разветвителя до самого удалённого блока",
                Value = afterFirst, Limit = Limits.AfterFirst, Unit = "м",
                Ok = okA || afterFirst <= Limits.AfterFirstMax,
                Note = okA ? string.Empty : "больше 40 м допускается до 90 м при выполнении условий каталога (увеличение диаметров и др.)"
            });
            if (afterFirst > Limits.AfterFirstMax)
                warn.Add("Длина от первого разветвителя " + OvMath.Round(afterFirst, 1) + " м > 90 м");
            else if (!okA)
                warn.Add("Длина от первого разветвителя " + OvMath.Round(afterFirst, 1) + " м больше 40 м — проверьте условия удлинения до 90 м по каталогу");
        }
        var zmax = -1e9;
        var zmin = 1e9;
        foreach (var iu in ius)
        {
            if (iu.Z > zmax) zmax = iu.Z;
            if (iu.Z < zmin) zmin = iu.Z;
        }
        if (ius.Count > 0)
        {
            if (zmin < 0) Chk("Перепад высот: наружный блок выше внутренних", -zmin, Limits.H1Up);
            if (zmax > 0) Chk("Перепад высот: наружный блок ниже внутренних", zmax, Limits.H1Down);
            Chk("Перепад высот между внутренними блоками", zmax - zmin, Limits.H2);
        }

        /* концентрация хладагента */
        var conc = new List<ConcentrationResult>();
        foreach (var iu in ius)
        {
            if (iu.V <= 0) continue;
            var cc = totalCharge / iu.V;
            var okc = cc <= LimitR410A + 1e-9;
            conc.Add(new ConcentrationResult
            {
                Id = iu.Id, Room = iu.Room != string.Empty ? iu.Room : iu.Name,
                V = iu.V, C = cc, Ok = okc
            });
            if (!okc)
                warn.Add("Помещение " + (iu.Room != string.Empty ? iu.Room : iu.Name) + ": концентрация R410A при утечке "
                    + OvMath.Round(cc, 2) + " кг/м³ > 0,44 — нужны меры по EN 378 (вентиляция, детектор утечки, разделение системы)");
        }

        /* схема */
        var lay = new Dictionary<string, (double X, double Y)>();
        var xc = 0;
        double Place(string id, int depth)
        {
            var b2 = byId[id];
            if (b2.Kids.Count == 0)
            {
                lay[id] = (xc++, depth);
                return lay[id].X;
            }
            var xs = 0.0;
            foreach (var k2 in b2.Kids) xs += Place(k2, depth + 1);
            lay[id] = (xs / b2.Kids.Count, depth);
            return lay[id].X;
        }
        foreach (var r in roots) Place(r, 1);
        var layout = new List<LayoutItem>();
        double ouX = 0;
        if (roots.Count > 0)
        {
            var s2 = 0.0;
            foreach (var r2 in roots) s2 += lay[r2].X;
            ouX = s2 / roots.Count;
        }
        layout.Add(new LayoutItem { Id = "OU", X = ouX, Y = 0, Label = ou.Model });
        foreach (var n in nodes)
        {
            var bb = byId[n.Id];
            JointResult jt = null;
            foreach (var j in joints) if (j.Id == n.Id) jt = j;
            layout.Add(new LayoutItem
            {
                Id = n.Id,
                Parent = string.IsNullOrEmpty(n.Parent) ? null : n.Parent,
                X = lay[n.Id].X, Y = lay[n.Id].Y,
                Label = bb.Iu != null ? bb.Iu.Model + (bb.Iu.Room != string.Empty ? " / " + bb.Iu.Room : string.Empty) : jt != null ? jt.Kit : string.Empty,
                Kind = bb.Iu != null ? "iu" : jt != null ? jt.Kind : "node"
            });
        }

        return new SystemResult
        {
            Outdoor = ou, CR = CR, IndexSum = sumIdx, Load = load,
            Indoor = ius, Segments = segs, Joints = joints, Liquid = liq,
            Charge = new ChargeResult { Pipes = r0, A = A, C = C, R = R, Factory = ou.Charge, Total = totalCharge },
            Lengths = (lenFar, far?.Id, eq, total, afterFirst, main.Up),
            Checks = checks, Concentration = conc, Layout = layout, Warnings = warn
        };
    }
}
