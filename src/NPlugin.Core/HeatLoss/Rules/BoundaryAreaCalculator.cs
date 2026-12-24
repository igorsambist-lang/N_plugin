using System;
using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.HeatLoss.Domain;

namespace NPlugin.Core.HeatLoss.Rules;

/// <summary>Единый контроль gross = opaque net + union(openings) и неповторяющегося учёта заполнений.</summary>
public static class BoundaryAreaCalculator
{
    private const double Epsilon = 1e-9;

    /// <summary>Проверяет, что участки смежности не выходят за исходную грань и не учитываются повторно.</summary>
    public static bool HasDisjointCoverage(PlanarPolygon face, IReadOnlyList<PlanarPolygon> contacts)
    {
        if (contacts == null || contacts.Count == 0) return true;
        var faceArea = PlanarPolygonGeometry.Area(face);
        var sum = contacts.Sum(PlanarPolygonGeometry.Area);
        var common = PlanarPolygonSetGeometry.CommonArea(new[] { face }, contacts.ToList());
        var tolerance = Math.Max(0.0001, faceArea * 0.000001);
        return Math.Abs(sum - common) <= tolerance && sum <= faceArea + tolerance;
    }

    public static BoundaryAreaSnapshot Calculate(PlanarPolygon gross, IEnumerable<BoundaryOpeningSnapshot> openings)
    {
        var grossArea = PlanarPolygonGeometry.Area(gross);
        var openingList = openings?.Where(item => item != null).ToList() ?? new List<BoundaryOpeningSnapshot>();
        var cuts = openingList.Select(item => item.Cut).Where(HasArea).ToList();
        var fills = openingList.Where(item => HasArea(item.Filling)).ToList();
        var openingUnion = cuts.Count == 0
            ? 0.0
            : PlanarPolygonSetGeometry.CommonArea(new[] { gross }, cuts);
        openingUnion = Clamp(openingUnion, 0.0, grossArea);

        var result = new BoundaryAreaSnapshot
        {
            GrossAreaM2 = grossArea,
            OpeningUnionAreaM2 = openingUnion,
            OpaqueNetAreaM2 = Math.Max(0.0, grossArea - openingUnion),
        };

        var previousFills = new List<PlanarPolygon>();
        foreach (var fill in fills)
        {
            var current = CommonFilledArea(gross, cuts, fill.Filling);
            var alreadyAssigned = previousFills.Count == 0
                ? 0.0
                : PlanarPolygonSetGeometry.CommonArea(new[] { gross }, cuts, new[] { fill.Filling }, previousFills);
            var area = Clamp(current - alreadyAssigned, 0.0, current);
            if (area > Epsilon)
            {
                result.Fillings.Add(new BoundaryFillingArea
                {
                    OpeningId = fill.OpeningId,
                    AreaM2 = area,
                });
            }
            previousFills.Add(fill.Filling);
        }

        result.FillingAreaM2 = Clamp(result.Fillings.Sum(item => item.AreaM2), 0.0, openingUnion);
        result.UnfilledOpeningAreaM2 = Math.Max(0.0, openingUnion - result.FillingAreaM2);
        return result;
    }

    public static double FilledArea(PlanarPolygon fragment, IEnumerable<PlanarPolygon> cuts, PlanarPolygon filling)
    {
        return CommonFilledArea(fragment, cuts?.Where(HasArea).ToList() ?? new List<PlanarPolygon>(), filling);
    }

    private static double CommonFilledArea(PlanarPolygon gross, List<PlanarPolygon> cuts, PlanarPolygon filling)
    {
        if (!HasArea(gross) || !HasArea(filling) || cuts.Count == 0)
            return 0.0;
        return PlanarPolygonSetGeometry.CommonArea(new[] { gross }, cuts, new[] { filling });
    }

    private static bool HasArea(PlanarPolygon polygon) => polygon != null && PlanarPolygonGeometry.Area(polygon) > Epsilon;

    private static double Clamp(double value, double minimum, double maximum)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
            return 0.0;
        return Math.Max(minimum, Math.Min(maximum, value));
    }
}
