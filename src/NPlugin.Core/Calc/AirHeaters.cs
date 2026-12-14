using System;
using System.Collections.Generic;
using System.Text.Json;

namespace NPlugin.Core.Calc;

/// <summary>
/// Подбор воздушно-отопительных агрегатов: мощность по температуре воздуха на входе, расходу воздуха
/// и графику теплоносителя. Потребная мощность нагрева приточного воздуха: Q = L·ρ·c·(tк − tн)/3600, кВт.
/// Каталог (например VOLCANO) подключается через Catalog.
/// </summary>
public static class AirHeaters
{
    /// <summary>Строка каталога: мощность и параметры при температуре воздуха на входе tAir, расходе L и графике [tS, tR, Q кВт, t выхода, G воды м³/ч, dp кПа].</summary>
    public class CatalogRow
    {
        public double TAir;
        public double L;         // м³/ч
        public double[][] Reg;   // [tS, tR, Q кВт, t выхода, G м³/ч, dp кПа]
    }

    /// <summary>Каталоги агрегатов: ключ — модель (например "VR Mini"). По умолчанию загружен каталог VOLCANO.</summary>
    public static readonly Dictionary<string, List<CatalogRow>> Catalog = LoadVolcano();

    private static Dictionary<string, List<CatalogRow>> LoadVolcano()
    {
        var outp = new Dictionary<string, List<CatalogRow>>();
        foreach (var model in CalcData.AirheatVolcano.RootElement.EnumerateObject())
        {
            var rows = new List<CatalogRow>();
            foreach (var r in model.Value.EnumerateArray())
            {
                var reg = new List<double[]>();
                foreach (var g in r.GetProperty("reg").EnumerateArray())
                {
                    var arr = new double[g.GetArrayLength()];
                    for (var i = 0; i < arr.Length; i++) arr[i] = g[i].GetDouble();
                    reg.Add(arr);
                }
                rows.Add(new CatalogRow { TAir = r.GetProperty("tAir").GetDouble(), L = r.GetProperty("L").GetDouble(), Reg = reg.ToArray() });
            }
            outp[model.Name] = rows;
        }
        return outp;
    }

    public static double Need(double l, double tIn, double tOut, double rho = 1.2, double c = 1.005)
        => l * rho * c * (tOut - tIn) / 3600;

    public static List<string> Models()
    {
        var outp = new List<string>();
        foreach (var k in Catalog.Keys) outp.Add(k);
        return outp;
    }

    public class PointResult
    {
        public string Model;
        public double L, TAir, TS, TR, P, TOut, Qw, Dp;
        public bool Scaled, Extrap;
    }

    /// <summary>Параметры модели при заданном расходе воздуха, температуре на входе и графике теплоносителя.</summary>
    public static PointResult Point(string model, double l, double tAir, double tS, double tR)
    {
        if (!Catalog.TryGetValue(model, out var rows)) return null;
        var pts = new List<(double TAir, double[] Reg, bool Scaled)>();
        foreach (var row in rows)
        {
            if (Math.Abs(row.L - l) > 0.5) continue;
            double[] reg = null;
            double[] near = null;
            var nearD = 1e9;
            foreach (var g in row.Reg)
            {
                if (g[0] == tS && g[1] == tR) reg = g;
                var dd = Math.Abs((g[0] + g[1]) / 2 - (tS + tR) / 2);
                if (dd < nearD) { nearD = dd; near = g; }
            }
            var scaled = false;
            if (reg == null && near != null)
            {
                /* График вне каталога: пересчёт пропорционально среднему температурному напору */
                var k = ((tS + tR) / 2 - row.TAir) / ((near[0] + near[1]) / 2 - row.TAir);
                reg = new[]
                {
                    tS, tR,
                    near[2] * k,
                    row.TAir + (near[3] - row.TAir) * k,
                    near[4] * k * (near[0] - near[1]) / (tS - tR),
                    near[5] * k * k
                };
                scaled = true;
            }
            if (reg != null) pts.Add((row.TAir, reg, scaled));
        }
        if (pts.Count == 0) return null;
        pts.Sort((a, b) => a.TAir.CompareTo(b.TAir));
        var xs = new List<double>();
        var P = new List<double>();
        var To = new List<double>();
        var Qw = new List<double>();
        var dp = new List<double>();
        foreach (var p in pts)
        {
            xs.Add(p.TAir);
            P.Add(p.Reg[2]);
            To.Add(p.Reg[3]);
            Qw.Add(p.Reg[4]);
            dp.Add(p.Reg[5]);
        }
        return new PointResult
        {
            Model = model, L = l, TAir = tAir, TS = tS, TR = tR,
            P = OvMath.Interp(xs, P, tAir),
            TOut = OvMath.Interp(xs, To, tAir),
            Qw = OvMath.Interp(xs, Qw, tAir),
            Dp = OvMath.Interp(xs, dp, tAir),
            Scaled = pts[0].Scaled,
            Extrap = tAir < xs[0] || tAir > xs[xs.Count - 1]
        };
    }

    public static List<double> Speeds(string model)
    {
        var outp = new List<double>();
        if (!Catalog.TryGetValue(model, out var rows)) return outp;
        var seen = new HashSet<double>();
        foreach (var r in rows)
            if (seen.Add(r.L)) outp.Add(r.L);
        outp.Sort((a, b) => b.CompareTo(a));
        return outp;
    }

    public class SelectOption : PointResult
    {
        public int Units;
        public double Total, Reserve;
        public int SpeedIndex;
        public string Name;
    }

    public class SelectResult
    {
        public double Q;
        public List<SelectOption> Options = new List<SelectOption>();
        public SelectOption Best;
    }

    /// <summary>Подбор агрегата: Q кВт; speed — 'max' | 'mid' | 'min' | 'any'.</summary>
    public static SelectResult Select(double q, double tAir = 15, double tS = 90, double tR = 70,
        string[] models = null, string speed = null, int maxUnits = 0)
    {
        var modelList = models != null && models.Length > 0 ? new List<string>(models) : Models();
        var sp = speed ?? "any";
        var outp = new List<SelectOption>();
        foreach (var model in modelList)
        {
            var ls = Speeds(model);
            for (var j = 0; j < ls.Count; j++)
            {
                if (sp == "max" && j != 0) continue;
                if (sp == "mid" && j != 1) continue;
                if (sp == "min" && j != ls.Count - 1) continue;
                var pt = Point(model, ls[j], tAir, tS, tR);
                if (pt == null || pt.P <= 0) continue;
                var n = Math.Max(1, (int)Math.Ceiling(q / pt.P - 1e-9));
                if (maxUnits != 0 && n > maxUnits) continue;
                outp.Add(new SelectOption
                {
                    Model = pt.Model, L = pt.L, TAir = pt.TAir, TS = pt.TS, TR = pt.TR,
                    P = pt.P, TOut = pt.TOut, Qw = pt.Qw, Dp = pt.Dp, Scaled = pt.Scaled, Extrap = pt.Extrap,
                    Units = n, Total = n * pt.P,
                    Reserve = q > 0 ? n * pt.P / q - 1 : 0,
                    SpeedIndex = j,
                    Name = "Воздухонагреватель " + model + ", L = " + ls[j] + " м³/ч"
                });
            }
        }
        outp.Sort((a, b) => a.Units != b.Units ? a.Units - b.Units : a.Reserve.CompareTo(b.Reserve));
        return new SelectResult { Q = q, Options = outp, Best = outp.Count > 0 ? outp[0] : null };
    }
}
