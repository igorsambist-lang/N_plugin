using System;
using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.HeatLoss.Domain;

namespace NPlugin.Core.HeatLoss.Rules;

public static class GroundWallGeometry
{
    private const double Epsilon = 1e-9;

    public static GroundWallGeometryResult Split(GroundWallGeometryInput input)
    {
        var result = new GroundWallGeometryResult();
        if (input == null)
        {
            result.Problems.Add(Problem("InvalidGroundWall", null, null, "Вход стены не задан."));
            return result;
        }

        result.WallId = input.WallId;
        result.ZoneId = input.ZoneId;
        if (string.IsNullOrWhiteSpace(input.WallId) || string.IsNullOrWhiteSpace(input.ZoneId))
        {
            result.Problems.Add(Problem("MissingGroundWallIdentity", input.ZoneId, input.WallId,
                "Стена требует WallId и ZoneId."));
            return result;
        }
        if (!IsFinite(input.LengthM) || input.LengthM <= 0.0
            || !IsFinite(input.BottomElevationM) || !IsFinite(input.TopElevationM)
            || input.TopElevationM <= input.BottomElevationM)
        {
            result.Problems.Add(Problem("InvalidGroundWall", input.ZoneId, input.WallId,
                "Стена должна иметь положительные длину и высоту."));
            return result;
        }

        result.TotalAreaM2 = input.LengthM * (input.TopElevationM - input.BottomElevationM);
        if (!ValidateProfile(input, result))
            return result;

        var chainages = CriticalChainages(input);
        for (var i = 0; i + 1 < chainages.Count; i++)
        {
            var from = chainages[i];
            var to = chainages[i + 1];
            if (to - from <= Epsilon)
                continue;

            var ground0 = GroundAt(input.GroundProfile.Points, from);
            var ground1 = GroundAt(input.GroundProfile.Points, to);
            AddFragment(result, input, BoundaryEnvironment.OutdoorAir, null, from, to,
                Clamp(ground0, input.BottomElevationM, input.TopElevationM), input.TopElevationM,
                Clamp(ground1, input.BottomElevationM, input.TopElevationM), input.TopElevationM);

            for (var zone = 1; zone <= 4; zone++)
            {
                var upperOffset = (zone - 1) * Sp50GroundZones.StripWidth;
                var lowerOffset = zone == 4 ? double.PositiveInfinity : zone * Sp50GroundZones.StripWidth;
                var top0 = Clamp(ground0 - upperOffset, input.BottomElevationM, input.TopElevationM);
                var top1 = Clamp(ground1 - upperOffset, input.BottomElevationM, input.TopElevationM);
                var bottom0 = double.IsPositiveInfinity(lowerOffset)
                    ? input.BottomElevationM
                    : Clamp(ground0 - lowerOffset, input.BottomElevationM, input.TopElevationM);
                var bottom1 = double.IsPositiveInfinity(lowerOffset)
                    ? input.BottomElevationM
                    : Clamp(ground1 - lowerOffset, input.BottomElevationM, input.TopElevationM);
                AddFragment(result, input, BoundaryEnvironment.Ground, zone, from, to,
                    bottom0, top0, bottom1, top1);
            }
        }

        result.OutdoorAirAreaM2 = result.Fragments
            .Where(item => item.Environment == BoundaryEnvironment.OutdoorAir).Sum(item => item.AreaM2);
        result.GroundAreaM2 = result.Fragments
            .Where(item => item.Environment == BoundaryEnvironment.Ground).Sum(item => item.AreaM2);
        for (var zone = 1; zone <= 4; zone++)
        {
            result.Zones.Add(new GroundZoneArea
            {
                Zone = zone,
                AreaM2 = result.Fragments.Where(item => item.GroundZone == zone).Sum(item => item.AreaM2),
            });
        }

        var covered = result.OutdoorAirAreaM2 + result.GroundAreaM2;
        if (Math.Abs(result.TotalAreaM2 - covered) > Math.Max(1e-7, result.TotalAreaM2 * 1e-9))
            result.Problems.Add(Problem("GroundWallAreaMismatch", input.ZoneId, input.WallId,
                "Площади воздушной и грунтовой частей не совпадают с площадью стены."));
        result.IsVerified = result.Problems.Count == 0;
        return result;
    }

    private static bool ValidateProfile(GroundWallGeometryInput input, GroundWallGeometryResult result)
    {
        var profile = input.GroundProfile;
        if (profile == null || profile.Points == null || profile.Points.Count < 2)
        {
            result.Problems.Add(Problem("MissingGroundProfile", input.ZoneId, input.WallId,
                "Не задан локальный рельеф или подтверждённая контрольная плоскость."));
            return false;
        }

        var validKind = profile.SourceKind == GroundElevationSourceKind.TopographyOrToposolid
                        || profile.SourceKind == GroundElevationSourceKind.ConfirmedPlane;
        if (!validKind || string.IsNullOrWhiteSpace(profile.Source) || string.IsNullOrWhiteSpace(profile.Revision))
        {
            result.Problems.Add(Problem("InvalidGroundProfileSource", input.ZoneId, input.WallId,
                "Профиль грунта требует тип, источник и редакцию."));
        }
        if (profile.SourceKind == GroundElevationSourceKind.ConfirmedPlane && !profile.IsConfirmed)
            result.Problems.Add(Problem("UnconfirmedGroundPlane", input.ZoneId, input.WallId,
                "Контрольная плоскость грунта не подтверждена."));

        var points = profile.Points;
        for (var i = 0; i < points.Count; i++)
        {
            if (points[i] == null || !IsFinite(points[i].ChainageM) || !IsFinite(points[i].ElevationM)
                || i > 0 && points[i].ChainageM <= points[i - 1].ChainageM)
            {
                result.Problems.Add(Problem("InvalidGroundProfile", input.ZoneId, input.WallId,
                    "Точки профиля должны быть конечными и строго упорядоченными по длине стены."));
                break;
            }
        }
        if (Math.Abs(points[0].ChainageM) > Epsilon
            || Math.Abs(points[points.Count - 1].ChainageM - input.LengthM) > Epsilon)
        {
            result.Problems.Add(Problem("IncompleteGroundProfile", input.ZoneId, input.WallId,
                "Профиль грунта должен покрывать всю длину стены без экстраполяции."));
        }

        if (profile.SourceKind == GroundElevationSourceKind.ConfirmedPlane)
        {
            var first = points[0];
            var last = points[points.Count - 1];
            var slope = (last.ElevationM - first.ElevationM) / (last.ChainageM - first.ChainageM);
            if (points.Any(point => Math.Abs(point.ElevationM
                    - (first.ElevationM + slope * (point.ChainageM - first.ChainageM))) > 1e-7))
            {
                result.Problems.Add(Problem("NonPlanarGroundConfirmation", input.ZoneId, input.WallId,
                    "Подтверждённая контрольная плоскость должна быть линейной в развёртке стены."));
            }
        }
        return result.Problems.Count == 0;
    }

    private static List<double> CriticalChainages(GroundWallGeometryInput input)
    {
        var values = new List<double> { 0.0, input.LengthM };
        var points = input.GroundProfile.Points;
        foreach (var point in points)
            AddUnique(values, point.ChainageM);

        var targets = new List<double>();
        for (var offset = 0.0; offset <= 6.0; offset += 2.0)
        {
            targets.Add(input.BottomElevationM + offset);
            targets.Add(input.TopElevationM + offset);
        }

        for (var i = 0; i + 1 < points.Count; i++)
        {
            var first = points[i];
            var second = points[i + 1];
            var delta = second.ElevationM - first.ElevationM;
            if (Math.Abs(delta) <= Epsilon)
                continue;
            foreach (var target in targets)
            {
                var chainage = first.ChainageM
                               + (target - first.ElevationM) * (second.ChainageM - first.ChainageM) / delta;
                if (chainage > first.ChainageM && chainage < second.ChainageM)
                    AddUnique(values, chainage);
            }
        }
        values.Sort();
        return values;
    }

    private static void AddFragment(
        GroundWallGeometryResult result,
        GroundWallGeometryInput input,
        BoundaryEnvironment environment,
        int? zone,
        double from,
        double to,
        double bottom0,
        double top0,
        double bottom1,
        double top1)
    {
        var height0 = Math.Max(0.0, top0 - bottom0);
        var height1 = Math.Max(0.0, top1 - bottom1);
        var area = (height0 + height1) * (to - from) / 2.0;
        if (area <= Epsilon)
            return;
        result.Fragments.Add(new GroundWallFragment
        {
            WallId = input.WallId,
            Environment = environment,
            GroundZone = zone,
            FromChainageM = from,
            ToChainageM = to,
            BottomAtStartM = bottom0,
            TopAtStartM = top0,
            BottomAtEndM = bottom1,
            TopAtEndM = top1,
            AreaM2 = area,
        });
    }

    private static double GroundAt(IList<GroundElevationPoint> points, double chainage)
    {
        for (var i = 0; i + 1 < points.Count; i++)
        {
            if (chainage > points[i + 1].ChainageM)
                continue;
            var factor = (chainage - points[i].ChainageM) / (points[i + 1].ChainageM - points[i].ChainageM);
            return points[i].ElevationM + factor * (points[i + 1].ElevationM - points[i].ElevationM);
        }
        return points[points.Count - 1].ElevationM;
    }

    private static double Clamp(double value, double minimum, double maximum) =>
        Math.Max(minimum, Math.Min(maximum, value));

    private static void AddUnique(List<double> values, double value)
    {
        if (!values.Any(existing => Math.Abs(existing - value) <= Epsilon))
            values.Add(value);
    }

    private static GroundProblem Problem(string code, string zoneId, string boundaryId, string message) =>
        new GroundProblem { Code = code, ZoneId = zoneId, BoundaryId = boundaryId, Message = message };

    private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
}
