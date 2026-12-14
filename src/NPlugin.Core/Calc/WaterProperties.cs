using System;

namespace NPlugin.Core.Calc;

/// <summary>
/// Вода: плотность и кинематическая вязкость по справочным таблицам (0…150 °C),
/// плюс таблицы методики курса для сверки с шаблонными расчётами.
/// </summary>
public static class WaterProperties
{
    private static readonly double[] T = { 0, 10, 20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 120, 130, 140, 150 };
    private static readonly double[] RhoTable =
        { 999.84, 999.70, 998.21, 995.65, 992.22, 988.04, 983.20, 977.76, 971.79, 965.31, 958.35, 950.95, 943.11, 934.84, 926.13, 917.00 };
    private static readonly double[] NuTable =
        { 1.789, 1.306, 1.004, 0.801, 0.658, 0.553, 0.474, 0.413, 0.365, 0.326, 0.295, 0.272, 0.252, 0.233, 0.217, 0.203 };

    /// <summary>Теплоёмкость, кДж/(кг·К); в формуле G = Q/(1,163·Δt) 1,163 = 4,187/3,6.</summary>
    public const double C = 4.187;

    /* Таблицы шаблона эксперта (mode = 'course') */
    private static readonly double[] CourseT = { 35, 40, 45, 50, 55, 60, 65, 70, 80, 90, 100 };
    private static readonly double[] CourseNu = { 0.73, 0.66, 0.6, 0.55, 0.51, 0.47, 0.43, 0.41, 0.36, 0.32, 0.282 };
    private static readonly double[] CourseRhoT = { 30, 35, 40, 50, 60, 70, 80, 90 };
    private static readonly double[] CourseRho = { 995.61, 993.5, 991.18, 988.04, 983.18, 977.71, 972.69, 965.34 };

    /// <summary>Плотность воды, кг/м³.</summary>
    public static double Rho(double t, bool course = false)
        => course ? OvMath.Lookup(CourseRhoT, CourseRho, t) : OvMath.Interp(T, RhoTable, t);

    /// <summary>Кинематическая вязкость, м²/с.</summary>
    public static double Nu(double t, bool course = false)
        => (course ? OvMath.Lookup(CourseT, CourseNu, t) : OvMath.Interp(T, NuTable, t)) * 1e-6;
}
