using System;

namespace NPlugin.Core.Calc;

/// <summary>
/// Влажный воздух (I-d): давление насыщенного пара по формулам Хайланда — Векслера
/// (ASHRAE Fundamentals, гл. 1), влагосодержание, энтальпия, точка росы, плотность.
/// </summary>
public static class Psychrometrics
{
    /// <summary>Давление насыщенного пара, Па.</summary>
    public static double Ps(double t)
    {
        var T = t + 273.15;
        if (t >= 0)
            return Math.Exp(-5.8002206e3 / T + 1.3914993 - 4.8640239e-2 * T + 4.1764768e-5 * T * T
                - 1.4452093e-8 * T * T * T + 6.5459673 * Math.Log(T));
        return Math.Exp(-5.6745359e3 / T + 6.3925247 - 9.677843e-3 * T + 6.2215701e-7 * T * T
            + 2.0747825e-9 * T * T * T - 9.484024e-13 * T * T * T * T + 4.1635019 * Math.Log(T));
    }

    /// <summary>Влагосодержание, г/кг; t °C, phi %, p Па (по умолчанию 101325).</summary>
    public static double D(double t, double phi, double p = 101325)
    {
        var pv = phi / 100.0 * Ps(t);
        return 622.0 * pv / (p - pv);
    }

    /// <summary>Энтальпия, кДж/кг сух. возд.</summary>
    public static double I(double t, double d) => 1.006 * t + d * (2501.0 + 1.86 * t) / 1000.0;

    public static double IByPhi(double t, double phi, double p = 101325) => I(t, D(t, phi, p));

    /// <summary>Температура по энтальпии и влагосодержанию, °C.</summary>
    public static double TByI(double i, double d) => (i - 2.501 * d) / (1.006 + 0.00186 * d);

    /// <summary>Относительная влажность, %.</summary>
    public static double Phi(double t, double d, double p = 101325)
    {
        var pv = d * p / (622.0 + d);
        return pv / Ps(t) * 100.0;
    }

    /// <summary>Точка росы по влагосодержанию (метод деления пополам), °C.</summary>
    public static double Dew(double d, double p = 101325)
    {
        var pv = d * p / (622.0 + d);
        var a = -60.0; var b = 60.0;
        for (var k = 0; k < 80; k++)
        {
            var m = (a + b) / 2;
            if (Ps(m) > pv) b = m; else a = m;
        }
        return (a + b) / 2;
    }

    /// <summary>Плотность влажного воздуха, кг/м³.</summary>
    public static double Rho(double t, double p = 101325) => p / (287.05 * (t + 273.15));
}
