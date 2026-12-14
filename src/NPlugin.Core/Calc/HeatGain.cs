using System;

namespace NPlugin.Core.Calc;

/// <summary>
/// Теплопоступления помещений (для подбора охлаждения: сплит-системы, VRF) — упрощённая методика
/// (окна/стены по объёму, покрытие по площади, люди, оборудование, освещение). Результаты в кВт.
/// </summary>
public static class HeatGain
{
    public class HeatGainInput
    {
        public double F;            // площадь помещения, м²
        public double H;            // высота, м
        public double? FAdd;        // доп. площадь окна сверх 2 м² (иначе max(0, Fwin − 2))
        public double Fwin;         // площадь окон, м²
        public double? K1;          // кВт/м³, коэф. для окон и стен
        public double? K11;         // кВт/м² на м² окна сверх 2 м²
        public double? K2;          // покрытие, Вт/м²
        public double? People;
        public double? KPerson;     // кВт/чел
        public double? Comp;
        public double? KComp;
        public double? Tv;
        public double? KTv;
        public double? Other;
        public double? KOther;
        public double? Light;       // Вт/м²
        public double? Reserve;     // коэф. запаса
    }

    public class HeatGainResult
    {
        public double V, FAdd, QWin, QRoof, QPeople, QEquip, QLight, Sum, Q;
    }

    private static double N(double? v, double def) => v ?? def;

    /// <summary>Теплопоступления помещения, кВт.</summary>
    public static HeatGainResult Room(HeatGainInput r)
    {
        var F = r.F;
        var h = r.H;
        var v = OvMath.XRound(h * F, 1);
        var fAdd = r.FAdd ?? Math.Max(0, r.Fwin - 2);
        var qWin = OvMath.XRound(v * N(r.K1, 0) + N(r.K11, 0) * fAdd, 1);
        var qRoof = OvMath.XRound(F * N(r.K2, 0) * 0.001, 2);
        var qPeople = N(r.People, 0) * N(r.KPerson, 0.1);
        var qEquip = OvMath.XRound(N(r.Comp, 0) * N(r.KComp, 0.3) + N(r.Tv, 0) * N(r.KTv, 0.1) + N(r.Other, 0) * N(r.KOther, 0.5), 1);
        var qLight = OvMath.XRound(F * N(r.Light, 0) * 0.001, 1);
        var sum = qWin + qRoof + qPeople + qEquip + qLight;
        var res = N(r.Reserve, 1);
        if (res == 0) res = 1;
        return new HeatGainResult { V = v, FAdd = fAdd, QWin = qWin, QRoof = qRoof, QPeople = qPeople, QEquip = qEquip, QLight = qLight, Sum = sum, Q = sum * res };
    }
}
