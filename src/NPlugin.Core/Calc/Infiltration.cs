using System;

namespace NPlugin.Core.Calc;

/// <summary>
/// Расход теплоты на нагрев инфильтрующегося и вентиляционного воздуха.
/// Методика СНиП 2.04.05-91* (прил. 10).
/// </summary>
public static class Infiltration
{
    public class InfilInput
    {
        public double TIn;
        public double TOut;
        public double H;            // высота здания от земли до верха карниза/устья шахты
        public double HWindow = 1;  // высота центра окна от земли, м
        public double A;            // площадь окон, м²
        public double Gn = 5;       // нормативная воздухопроницаемость, кг/(м²·ч)
        public double V;            // скорость ветра, м/с
        public double CeN = 0.8;    // аэродин. коэф. наветренной стороны
        public double CeP = -0.6;   // аэродин. коэф. заветренной стороны
        public double KWind = 0.51; // коэф. изменения скоростного давления
        public double? RhoOut;      // плотность наружного воздуха (по умолчанию 353/(273+tн))
        public double C = 1;        // удельная теплоёмкость, кДж/(кг·°C)
        public double KHeat = 0.7;  // коэф. учёта встречного теплового потока
    }

    public class InfilResult
    {
        public double GOut, GIn, DP, Ri, DPi, G, Q;
    }

    /// <summary>Инфильтрация через окна по методике СНиП 2.04.05-91* (прил. 10).</summary>
    public static InfilResult Room(InfilInput p)
    {
        var tIn = p.TIn;
        var tOut = p.TOut;
        var hb = p.H;
        var h = p.HWindow == 0 ? 1 : p.HWindow;
        var v = p.V;
        var A = p.A;
        var gn = p.Gn;
        var ceN = p.CeN;
        var ceP = p.CeP;
        var kWind = p.KWind;
        var rhoOut = p.RhoOut ?? OvMath.RhoAir(tOut);
        var c = p.C;
        var kHeat = p.KHeat;
        var gOut = OvMath.GammaAir(tOut);
        var gIn = OvMath.GammaAir(tIn);
        var dP = 0.55 * hb * (gOut - gIn) + 0.03 * gOut * v * v;
        var Ri = gn > 0 ? 1.0 / gn * Math.Pow(dP / 10, 0.67) : 0;
        var dPi = (hb - h) * (gOut - gIn) + 0.5 * v * v * rhoOut * (ceN - ceP) * kWind;
        var G = Ri > 0 && dPi > 0 ? 0.216 * Math.Pow(dPi, 0.67) * A / Ri : 0;
        var Q = 0.28 * G * c * (tIn - tOut) * kHeat;
        return new InfilResult { GOut = gOut, GIn = gIn, DP = dP, Ri = Ri, DPi = dPi, G = G, Q = Q };
    }

    /// <summary>Нагрев нормативного вентиляционного воздуха: Q = 0,28·L·ρ·c·(tв − tн), L — м³/ч.</summary>
    public static double Vent(double l, double tIn, double tOut, double? rho = null, double c = 1)
    {
        var r = rho ?? OvMath.RhoAir(tOut);
        return 0.28 * l * r * c * (tIn - tOut);
    }
}
