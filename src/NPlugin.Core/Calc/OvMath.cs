using System;

namespace NPlugin.Core.Calc;

/// <summary>Базовая математика расчётного ядра: парсинг, округления, интерполяции, свойства воздуха.</summary>
public static class OvMath
{
    /// <summary>Плотность сухого воздуха по температуре, кг/м³: ρ = 353/(273 + t).</summary>
    public static double RhoAir(double t) => 353.0 / (273.0 + t);

    /// <summary>Удельный вес воздуха, Н/м³ (СНиП 2.04.05-91, прил. 10): γ = 3463/(273 + t).</summary>
    public static double GammaAir(double t) => 3463.0 / (273.0 + t);

    public const double G = 9.81;

    /// <summary>Округление как в Excel ROUND (половина от нуля).</summary>
    public static double XRound(double x, int d = 0)
    {
        var k = Math.Pow(10, d);
        var y = Math.Abs(x) * k;
        var r = Math.Floor(y + 0.5 + 1e-9);
        return (x < 0 ? -r : r) / k;
    }

    public static double Round(double x, int d = 0)
    {
        var k = Math.Pow(10, d);
        return Math.Round(x * k) / k;
    }

    public static double Clamp(double x, double a, double b) => x < a ? a : (x > b ? b : x);

    /// <summary>Линейная интерполяция по таблице xs → ys (с экстраполяцией по крайним значениям).</summary>
    public static double Interp(double[] xs, double[] ys, double x)
    {
        var n = xs.Length;
        if (n == 0) return double.NaN;
        if (n == 1) return ys[0];
        if (xs[0] > xs[n - 1])
        {
            var rx = new double[n];
            var ry = new double[n];
            for (var i = 0; i < n; i++) { rx[i] = xs[n - 1 - i]; ry[i] = ys[n - 1 - i]; }
            xs = rx; ys = ry;
        }
        if (x <= xs[0]) return ys[0];
        if (x >= xs[n - 1]) return ys[n - 1];
        for (var i = 0; i < n - 1; i++)
        {
            if (x >= xs[i] && x <= xs[i + 1])
            {
                if (xs[i + 1] == xs[i]) return ys[i];
                return ys[i] + (ys[i + 1] - ys[i]) * (x - xs[i]) / (xs[i + 1] - xs[i]);
            }
        }
        return ys[n - 1];
    }

    /// <summary>Интерполяция по спискам (пропуски null обрабатываются вызывающим кодом).</summary>
    public static double Interp(System.Collections.Generic.List<double> xs, System.Collections.Generic.List<double> ys, double x)
        => Interp(xs.ToArray(), ys.ToArray(), x);

    /// <summary>
    /// Двумерная интерполяция по таблице с пропусками (null): строки — значения по x, столбцы — по y.
    /// </summary>
    public static double Interp2(double[] xs, double[] ys, double?[][] table, double x, double y)
    {
        var colVals = new double?[xs.Length];
        for (var i = 0; i < xs.Length; i++)
        {
            var yy = new System.Collections.Generic.List<double>();
            var vv = new System.Collections.Generic.List<double>();
            for (var j = 0; j < ys.Length; j++)
            {
                var v = table[i][j];
                if (v.HasValue) { yy.Add(ys[j]); vv.Add(v.Value); }
            }
            colVals[i] = yy.Count > 0 ? Interp(yy, vv, y) : (double?)null;
        }
        var xx = new System.Collections.Generic.List<double>();
        var ww = new System.Collections.Generic.List<double>();
        for (var i = 0; i < xs.Length; i++)
            if (colVals[i].HasValue) { xx.Add(xs[i]); ww.Add(colVals[i].Value); }
        return xx.Count > 0 ? Interp(xx, ww, x) : double.NaN;
    }

    /// <summary>Регистронезависимый поиск строки в списке (индекс или -1).</summary>
    public static int LowerIndex(string[] arr, string v)
    {
        var s = (v ?? string.Empty).ToLowerInvariant();
        for (var i = 0; i < arr.Length; i++)
            if (string.Equals(arr[i], s, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    /// <summary>Как Excel LOOKUP: значение ys при наибольшем xs ≤ x.</summary>
    public static double Lookup(double[] xs, double[] ys, double x)
    {
        var r = ys[0];
        for (var i = 0; i < xs.Length; i++)
            if (xs[i] <= x) r = ys[i];
        return r;
    }
}
