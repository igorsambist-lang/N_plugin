using System;
using System.Collections.Generic;
using System.Text.Json;

namespace NPlugin.Core.Calc;

/// <summary>
/// Теплоносители и холодоносители: вода и водные растворы этиленгликоля (eg) и пропиленгликоля (pg).
/// Свойства растворов — по таблицам ASHRAE Fundamentals 2017, гл. 31; концентрация — % по объёму.
/// </summary>
public static class HeatTransferFluid
{
    public class FluidKind
    {
        public string Key;
        public string Name;
    }

    public class FluidNorm
    {
        public string Kind;
        public double Conc;
    }

    public class FluidProps
    {
        public double Rho;      // кг/м³
        public double C;        // кДж/(кг·К)
        public double Mu;       // мПа·с
        public double Nu;       // м²/с
        public string Kind;
        public double Conc;
        public double T;
        public double TFreeze;
        public string Warn;
        public string Name;
    }

    private static readonly FluidKind[] KindsList =
    {
        new FluidKind { Key = "water", Name = "Вода" },
        new FluidKind { Key = "eg", Name = "Этиленгликоль (водный раствор)" },
        new FluidKind { Key = "pg", Name = "Пропиленгликоль (водный раствор)" }
    };

    public static IReadOnlyList<FluidKind> Kinds() => KindsList;
    public static FluidNorm Norm(string kind, double conc)
    {
        var k = (kind ?? "water").ToLowerInvariant();
        if (k == "этиленгликоль" || k == "ethylene" || k == "эг") k = "eg";
        if (k == "пропиленгликоль" || k == "propylene" || k == "пг") k = "pg";
        var c0 = conc;
        var c = OvMath.Clamp(c0 > 0 && c0 <= 1 ? c0 * 100 : c0, 0, 60);
        if (k != "eg" && k != "pg") { k = "water"; c = 0; }
        return new FluidNorm { Kind = k, Conc = c };
    }

    /// <summary>Температура замерзания раствора, °C.</summary>
    public static double Freeze(string kind, double conc)
    {
        var n = Norm(kind, conc);
        if (n.Kind == "water" || n.Conc <= 0) return 0;
        var freeze = GlycolTable(n.Kind);
        var xs = new System.Collections.Generic.List<double>();
        var ys = new System.Collections.Generic.List<double>();
        foreach (var row in freeze)
        {
            xs.Add(row[0]);
            ys.Add(row[1]);
        }
        return OvMath.Interp(xs, ys, n.Conc);
    }

    /// <summary>Свойства при температуре t (°C).</summary>
    public static FluidProps Props(string kind, double conc, double t)
    {
        var n = Norm(kind, conc);
        var T = t == 0 ? 10 : t;
        var wRho = WaterProperties.Rho(T);
        var wNu = WaterProperties.Nu(T);
        FluidProps outp;
        if (n.Kind == "water" || n.Conc <= 0)
        {
            outp = new FluidProps { Rho = wRho, C = WaterProperties.C, Mu = wNu * wRho * 1000, Nu = wNu };
        }
        else
        {
            var c10 = Math.Max(n.Conc, 10);
            double? rho = Tab(n.Kind, "rho", T, c10);
            double? c = Tab(n.Kind, "c", T, c10);
            double? mu = Tab(n.Kind, "mu", T, c10);
            if (rho == null || c == null || mu == null)
            {
                var tt = OvMath.Clamp(T, -10, 120);
                rho = rho ?? Tab(n.Kind, "rho", tt, c10) ?? wRho;
                c = c ?? Tab(n.Kind, "c", tt, c10) ?? WaterProperties.C;
                mu = mu ?? Tab(n.Kind, "mu", tt, c10) ?? wNu * wRho * 1000;
            }
            if (n.Conc < 10)
            {
                var f = n.Conc / 10;
                rho = wRho + (rho.Value - wRho) * f;
                c = WaterProperties.C + (c.Value - WaterProperties.C) * f;
                mu = wNu * wRho * 1000 + (mu.Value - wNu * wRho * 1000) * f;
            }
            outp = new FluidProps { Rho = rho.Value, C = c.Value, Mu = mu.Value, Nu = mu.Value / 1000.0 / rho.Value };
        }
        outp.Kind = n.Kind;
        outp.Conc = n.Conc;
        outp.T = T;
        outp.TFreeze = Freeze(n.Kind, n.Conc);
        if (T < outp.TFreeze + 3)
            outp.Warn = "Температура " + OvMath.Round(T, 1) + " °C ближе 3 K к температуре замерзания раствора "
                + OvMath.Round(outp.TFreeze, 1) + " °C — увеличьте концентрацию";
        outp.Name = n.Kind == "water" ? "Вода"
            : (n.Kind == "eg" ? "Этиленгликоль " : "Пропиленгликоль ") + OvMath.Round(n.Conc, 1) + " %";
        return outp;
    }

    /// <summary>Массовый расход, кг/ч: G = 3,6·Q/(c·|Δt|); для воды G = Q/(1,163·Δt). Q — Вт.</summary>
    public static double Flow(double q, double dt, string fluidKind = null, double conc = 0, double tm = 10)
    {
        var d = Math.Abs(dt);
        if (!(d > 0)) return 0;
        var n = Norm(fluidKind, conc);
        if (n.Kind == "water" || n.Conc <= 0) return Math.Abs(q) / (1.163 * d);
        var p = Props(n.Kind, n.Conc, tm);
        return 3.6 * Math.Abs(q) / (p.C * d);
    }

    /// <summary>Удельная теплоёмкость для Q = c·G·Δt в Вт·ч/(кг·К) (для воды 1,163).</summary>
    public static double CWh(string fluidKind, double conc, double tm)
    {
        var n = Norm(fluidKind, conc);
        if (n.Kind == "water" || n.Conc <= 0) return 1.163;
        return Props(n.Kind, n.Conc, tm).C / 3.6;
    }

    public static bool IsWater(string fluidKind, double conc)
    {
        var n = Norm(fluidKind, conc);
        return n.Kind == "water" || n.Conc <= 0;
    }

    /* ---- доступ к таблицам гликолей (JSON-ресурс) ---- */

    private static double?[][] _egRho, _egC, _egMu, _pgRho, _pgC, _pgMu;
    private static double[][] _egFreeze, _pgFreeze;
    private static double[] _temps, _concs;

    private static void EnsureTables()
    {
        if (_egRho != null) return;
        lock (typeof(HeatTransferFluid))
        {
            if (_egRho != null) return;
            var root = CalcData.Glycol.RootElement;
            _temps = ToDoubleArray(root.GetProperty("t"));
            _concs = ToDoubleArray(root.GetProperty("conc"));
            _egRho = ToNullableMatrix(root.GetProperty("eg").GetProperty("rho"));
            _egC = ToNullableMatrix(root.GetProperty("eg").GetProperty("c"));
            _egMu = ToNullableMatrix(root.GetProperty("eg").GetProperty("mu"));
            _pgRho = ToNullableMatrix(root.GetProperty("pg").GetProperty("rho"));
            _pgC = ToNullableMatrix(root.GetProperty("pg").GetProperty("c"));
            _pgMu = ToNullableMatrix(root.GetProperty("pg").GetProperty("mu"));
            _egFreeze = ToMatrix(root.GetProperty("eg").GetProperty("freeze"));
            _pgFreeze = ToMatrix(root.GetProperty("pg").GetProperty("freeze"));
        }
    }

    /// <summary>Значение из таблицы свойств при t и концентрации c; null — вне диапазона.</summary>
    private static double? Tab(string kind, string table, double t, double c)
    {
        EnsureTables();
        var data = kind == "eg"
            ? (table == "rho" ? _egRho : table == "c" ? _egC : _egMu)
            : (table == "rho" ? _pgRho : table == "c" ? _pgC : _pgMu);
        var xs = new System.Collections.Generic.List<double>();
        var col = new System.Collections.Generic.List<double>();
        for (var i = 0; i < _concs.Length; i++)
        {
            var ts = new System.Collections.Generic.List<double>();
            var vs = new System.Collections.Generic.List<double>();
            for (var j = 0; j < _temps.Length; j++)
            {
                var v = data[j][i];
                if (v.HasValue) { ts.Add(_temps[j]); vs.Add(v.Value); }
            }
            if (ts.Count == 0 || t < ts[0] - 1e-9 || t > ts[ts.Count - 1] + 1e-9) continue;
            xs.Add(_concs[i]);
            col.Add(OvMath.Interp(ts, vs, t));
        }
        if (xs.Count == 0) return null;
        return OvMath.Interp(xs, col, c);
    }

    private static double[][] GlycolTable(string kind)
    {
        EnsureTables();
        return kind == "eg" ? _egFreeze : _pgFreeze;
    }

    private static double[] ToDoubleArray(JsonElement el)
    {
        var arr = new double[el.GetArrayLength()];
        for (var i = 0; i < arr.Length; i++) arr[i] = el[i].GetDouble();
        return arr;
    }

    private static double?[][] ToNullableMatrix(JsonElement el)
    {
        var rows = new double?[el.GetArrayLength()][];
        for (var i = 0; i < rows.Length; i++)
        {
            var r = el[i];
            var row = new double?[r.GetArrayLength()];
            for (var j = 0; j < row.Length; j++)
                row[j] = r[j].ValueKind == JsonValueKind.Null ? (double?)null : r[j].GetDouble();
            rows[i] = row;
        }
        return rows;
    }

    private static double[][] ToMatrix(JsonElement el)
    {
        var rows = new double[el.GetArrayLength()][];
        for (var i = 0; i < rows.Length; i++)
        {
            var r = el[i];
            var row = new double[r.GetArrayLength()];
            for (var j = 0; j < row.Length; j++) row[j] = r[j].GetDouble();
            rows[i] = row;
        }
        return rows;
    }
}
