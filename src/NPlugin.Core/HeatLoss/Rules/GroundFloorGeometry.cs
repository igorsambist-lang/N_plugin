using System;
using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.HeatLoss.Domain;

namespace NPlugin.Core.HeatLoss.Rules;

public static class GroundFloorGeometry
{
    private const double Epsilon = 1e-9;
    private const int MaximumRefinementDepth = 18;

    public static GroundFloorLayoutResult Calculate(GroundFloorLayoutInput input)
    {
        var result = new GroundFloorLayoutResult();
        if (input == null)
        {
            result.Problems.Add(Problem("InvalidFloorLayout", null, null, "Вход разбивки пола не задан."));
            return result;
        }

        result.BuildingId = input.BuildingId;
        result.GeometryRevision = input.GeometryRevision;
        result.AverageBuriedWallHeightM = input.AverageBuriedWallHeightM;
        if (string.IsNullOrWhiteSpace(input.BuildingId) || string.IsNullOrWhiteSpace(input.GeometryRevision))
            result.Problems.Add(Problem("MissingFloorGeometryIdentity", null, null,
                "Контур здания требует BuildingId и GeometryRevision."));
        if (!IsFinite(input.AverageBuriedWallHeightM) || input.AverageBuriedWallHeightM < 0.0)
            result.Problems.Add(Problem("InvalidBuriedWallHeight", null, null,
                "Средняя высота стен в грунте должна быть конечной и неотрицательной."));
        if (!IsFinite(input.IntegrationToleranceM2) || input.IntegrationToleranceM2 <= 0.0)
            result.Problems.Add(Problem("InvalidGeometryTolerance", null, null,
                "Допуск интегрирования площади должен быть больше нуля."));
        if (!ValidatePolygon(input.BuildingExterior))
            result.Problems.Add(Problem("InvalidBuildingExterior", null, null,
                "Наружный контур должен содержать один внешний полигон и корректные внутренние контуры."));
        if (input.Floors == null || input.Floors.Count == 0)
            result.Problems.Add(Problem("EmptyFloorInput", null, null, "Не заданы полы по грунту."));
        if (result.Problems.Count > 0)
            return result;

        var buildingEdges = EdgesOf(input.BuildingExterior);
        result.ExteriorPerimeterM = buildingEdges.Sum(item => item.Length);
        var floorIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var floor in input.Floors)
        {
            if (!string.IsNullOrWhiteSpace(floor?.FloorId) && !floorIds.Add(floor.FloorId))
                result.Problems.Add(Problem("DuplicateGroundFloorId", floor.ZoneId, floor.FloorId,
                    "FloorId повторяется в разбивке пола."));
            var floorResult = CalculateFloor(input, floor, buildingEdges);
            result.Floors.Add(floorResult);
            result.Problems.AddRange(floorResult.Problems);
        }

        for (var i = 0; i < input.Floors.Count; i++)
        {
            for (var j = i + 1; j < input.Floors.Count; j++)
            {
                var first = input.Floors[i];
                var second = input.Floors[j];
                if (first?.Footprint == null || second?.Footprint == null)
                    continue;
                var overlap = PlanarPolygonGeometry.IntersectionArea(first.Footprint, second.Footprint);
                if (overlap > input.IntegrationToleranceM2)
                {
                    result.Problems.Add(Problem("OverlappingGroundFloors", first.ZoneId, first.FloorId,
                        "Пересечение полов " + first.FloorId + " и " + second.FloorId + ": " + overlap + " м²."));
                }
            }
        }

        result.IsVerified = result.Problems.Count == 0 && result.Floors.Count > 0;
        return result;
    }

    private static GroundFloorAreaResult CalculateFloor(
        GroundFloorLayoutInput input,
        GroundFloorSurface floor,
        List<Edge> buildingEdges)
    {
        var result = new GroundFloorAreaResult
        {
            FloorId = floor?.FloorId,
            ZoneId = floor?.ZoneId,
            AverageBuriedWallHeightM = input.AverageBuriedWallHeightM,
            AreaToleranceM2 = input.IntegrationToleranceM2,
        };
        if (floor == null || string.IsNullOrWhiteSpace(floor.FloorId) || string.IsNullOrWhiteSpace(floor.ZoneId))
        {
            result.Problems.Add(Problem("InvalidGroundFloorId", floor?.ZoneId, floor?.FloorId,
                "Пол требует FloorId и ZoneId."));
            return result;
        }
        if (!ValidatePolygon(floor.Footprint))
        {
            result.Problems.Add(Problem("InvalidGroundFloor", floor.ZoneId, floor.FloorId,
                "Пол должен содержать один внешний полигон и корректные внутренние контуры."));
            return result;
        }

        result.FloorAreaM2 = PlanarPolygonGeometry.Area(floor.Footprint);
        var floorEdges = EdgesOf(floor.Footprint);
        var xs = CriticalXs(floorEdges, buildingEdges, input.AverageBuriedWallHeightM / 2.0);
        var totalWidth = xs.Count > 1 ? xs[xs.Count - 1] - xs[0] : 0.0;
        var zoneAreas = new double[4];
        var converged = true;
        for (var i = 0; i + 1 < xs.Count; i++)
        {
            var x0 = xs[i];
            var x1 = xs[i + 1];
            if (x1 - x0 <= Epsilon)
                continue;
            var bands = CommonBands(floorEdges, buildingEdges, (x0 + x1) / 2.0);
            if (bands.Count == 0)
                continue;
            var tolerance = input.IntegrationToleranceM2 * (x1 - x0) / totalWidth;
            var slab = IntegrateSlab(x0, x1, bands, buildingEdges,
                input.AverageBuriedWallHeightM / 2.0, Math.Max(tolerance, 1e-10), ref converged);
            for (var zone = 0; zone < 4; zone++)
                zoneAreas[zone] += slab[zone];
        }

        for (var zone = 0; zone < 4; zone++)
        {
            result.Zones.Add(new GroundZoneArea { Zone = zone + 1, AreaM2 = Math.Max(0.0, zoneAreas[zone]) });
            result.InsideBuildingAreaM2 += Math.Max(0.0, zoneAreas[zone]);
        }
        if (!converged)
            result.Problems.Add(Problem("GeometryToleranceNotAchieved", floor.ZoneId, floor.FloorId,
                "Не достигнут заданный допуск интегрирования площадей зон."));
        if (result.InsideBuildingAreaM2 <= input.IntegrationToleranceM2)
            result.Problems.Add(Problem("FloorOutsideBuilding", floor.ZoneId, floor.FloorId,
                "Пол не пересекается с наружным контуром здания."));
        else if (result.FloorAreaM2 - result.InsideBuildingAreaM2
                 > Math.Max(input.IntegrationToleranceM2 * 4.0, 0.0001))
            result.Problems.Add(Problem("FloorOutsideBuilding", floor.ZoneId, floor.FloorId,
                "Часть пола находится вне контура здания; в расчёт зон включено только пересечение."));
        return result;
    }

    private static double[] IntegrateSlab(
        double x0,
        double x1,
        List<Band> bands,
        List<Edge> buildingEdges,
        double pathOffset,
        double tolerance,
        ref bool converged)
    {
        var middle = (x0 + x1) / 2.0;
        var margin = (x1 - x0) * 1e-7;
        var first = Measure(x0 + margin, bands, buildingEdges, pathOffset);
        var center = Measure(middle, bands, buildingEdges, pathOffset);
        var last = Measure(x1 - margin, bands, buildingEdges, pathOffset);
        var whole = Simpson(x0, x1, first, center, last);
        return Refine(x0, middle, x1, first, center, last, whole, bands, buildingEdges,
            pathOffset, tolerance, MaximumRefinementDepth, ref converged);
    }

    private static double[] Refine(
        double x0,
        double middle,
        double x1,
        double[] first,
        double[] center,
        double[] last,
        double[] whole,
        List<Band> bands,
        List<Edge> buildingEdges,
        double pathOffset,
        double tolerance,
        int depth,
        ref bool converged)
    {
        var leftMiddle = (x0 + middle) / 2.0;
        var rightMiddle = (middle + x1) / 2.0;
        var leftValue = Measure(leftMiddle, bands, buildingEdges, pathOffset);
        var rightValue = Measure(rightMiddle, bands, buildingEdges, pathOffset);
        var left = Simpson(x0, middle, first, leftValue, center);
        var right = Simpson(middle, x1, center, rightValue, last);
        var delta = Subtract(Add(left, right), whole);
        if (Norm(delta) <= 15.0 * tolerance)
            return Add(Add(left, right), Scale(delta, 1.0 / 15.0));
        if (depth <= 0)
        {
            converged = false;
            return Add(left, right);
        }
        var leftResult = Refine(x0, leftMiddle, middle, first, leftValue, center, left,
            bands, buildingEdges, pathOffset, tolerance / 2.0, depth - 1, ref converged);
        var rightResult = Refine(middle, rightMiddle, x1, center, rightValue, last, right,
            bands, buildingEdges, pathOffset, tolerance / 2.0, depth - 1, ref converged);
        return Add(leftResult, rightResult);
    }

    private static double[] Measure(double x, List<Band> bands, List<Edge> buildingEdges, double pathOffset)
    {
        var result = new double[4];
        foreach (var band in bands)
        {
            var low = band.Low.YAt(x);
            var high = band.High.YAt(x);
            if (high - low <= Epsilon)
                continue;
            var cuts = DistanceCuts(x, low, high, buildingEdges, pathOffset);
            for (var i = 0; i + 1 < cuts.Count; i++)
            {
                var y0 = cuts[i];
                var y1 = cuts[i + 1];
                if (y1 - y0 <= Epsilon)
                    continue;
                var distance = DistanceToExterior(x, (y0 + y1) / 2.0, buildingEdges) + pathOffset;
                var zone = distance < 2.0 ? 0 : distance < 4.0 ? 1 : distance < 6.0 ? 2 : 3;
                result[zone] += y1 - y0;
            }
        }
        return result;
    }

    private static List<double> DistanceCuts(
        double x,
        double low,
        double high,
        List<Edge> buildingEdges,
        double pathOffset)
    {
        var cuts = new List<double> { low, high };
        for (var boundary = 2.0; boundary <= 6.0; boundary += 2.0)
        {
            var radius = boundary - pathOffset;
            if (radius <= Epsilon)
                continue;
            foreach (var edge in buildingEdges)
            {
                AddCircleCuts(cuts, x, edge.X0, edge.Y0, radius, low, high);
                AddCircleCuts(cuts, x, edge.X1, edge.Y1, radius, low, high);
                var dx = edge.X1 - edge.X0;
                var dy = edge.Y1 - edge.Y0;
                if (Math.Abs(dx) <= Epsilon)
                    continue;
                var constant = (x - edge.X0) * dy + edge.Y0 * dx;
                var scaledRadius = radius * edge.Length;
                AddCut(cuts, (constant - scaledRadius) / dx, low, high);
                AddCut(cuts, (constant + scaledRadius) / dx, low, high);
            }
        }
        cuts.Sort();
        var ordered = new List<double>();
        foreach (var cut in cuts)
        {
            if (ordered.Count == 0 || Math.Abs(cut - ordered[ordered.Count - 1]) > Epsilon)
                ordered.Add(cut);
        }
        return ordered;
    }

    private static void AddCircleCuts(List<double> cuts, double x, double centerX, double centerY,
        double radius, double low, double high)
    {
        var dx = x - centerX;
        if (Math.Abs(dx) >= radius)
            return;
        var offset = Math.Sqrt(Math.Max(0.0, radius * radius - dx * dx));
        AddCut(cuts, centerY - offset, low, high);
        AddCut(cuts, centerY + offset, low, high);
    }

    private static void AddCut(List<double> cuts, double value, double low, double high)
    {
        if (IsFinite(value) && value > low + Epsilon && value < high - Epsilon)
            cuts.Add(value);
    }

    private static double DistanceToExterior(double x, double y, List<Edge> edges)
    {
        var minimum = double.PositiveInfinity;
        foreach (var edge in edges)
        {
            var dx = edge.X1 - edge.X0;
            var dy = edge.Y1 - edge.Y0;
            var lengthSquared = dx * dx + dy * dy;
            var factor = ((x - edge.X0) * dx + (y - edge.Y0) * dy) / lengthSquared;
            factor = Math.Max(0.0, Math.Min(1.0, factor));
            var px = edge.X0 + factor * dx - x;
            var py = edge.Y0 + factor * dy - y;
            minimum = Math.Min(minimum, Math.Sqrt(px * px + py * py));
        }
        return minimum;
    }

    private static List<Band> CommonBands(List<Edge> floorEdges, List<Edge> buildingEdges, double x)
    {
        var floors = BandsAt(floorEdges, x);
        var building = BandsAt(buildingEdges, x);
        var result = new List<Band>();
        foreach (var floor in floors)
        {
            foreach (var exterior in building)
            {
                var low = floor.Low.YAt(x) >= exterior.Low.YAt(x) ? floor.Low : exterior.Low;
                var high = floor.High.YAt(x) <= exterior.High.YAt(x) ? floor.High : exterior.High;
                if (high.YAt(x) - low.YAt(x) > Epsilon)
                    result.Add(new Band(low, high));
            }
        }
        return result;
    }

    private static List<Band> BandsAt(List<Edge> edges, double x)
    {
        var crossings = new List<Crossing>();
        foreach (var edge in edges)
        {
            if (Math.Abs(edge.X1 - edge.X0) <= Epsilon
                || x < Math.Min(edge.X0, edge.X1) || x > Math.Max(edge.X0, edge.X1))
                continue;
            crossings.Add(new Crossing(edge, edge.YAt(x)));
        }
        crossings.Sort((first, second) => first.Y.CompareTo(second.Y));
        var result = new List<Band>();
        for (var i = 0; i + 1 < crossings.Count; i += 2)
            result.Add(new Band(crossings[i].Edge, crossings[i + 1].Edge));
        return result;
    }

    private static List<double> CriticalXs(List<Edge> floorEdges, List<Edge> buildingEdges, double pathOffset)
    {
        var values = new List<double>();
        foreach (var edge in floorEdges.Concat(buildingEdges))
        {
            AddUnique(values, edge.X0);
            AddUnique(values, edge.X1);
        }
        var minimum = values.Min();
        var maximum = values.Max();
        for (var boundary = 2.0; boundary <= 6.0; boundary += 2.0)
        {
            var radius = boundary - pathOffset;
            if (radius <= Epsilon)
                continue;
            foreach (var edge in buildingEdges)
            {
                AddInRange(values, edge.X0 - radius, minimum, maximum);
                AddInRange(values, edge.X0 + radius, minimum, maximum);
                AddInRange(values, edge.X1 - radius, minimum, maximum);
                AddInRange(values, edge.X1 + radius, minimum, maximum);
            }
        }
        foreach (var floor in floorEdges)
        {
            foreach (var building in buildingEdges)
            {
                var rx = floor.X1 - floor.X0;
                var ry = floor.Y1 - floor.Y0;
                var sx = building.X1 - building.X0;
                var sy = building.Y1 - building.Y0;
                var denominator = rx * sy - ry * sx;
                if (Math.Abs(denominator) <= Epsilon)
                    continue;
                var qx = building.X0 - floor.X0;
                var qy = building.Y0 - floor.Y0;
                var factor = (qx * sy - qy * sx) / denominator;
                var other = (qx * ry - qy * rx) / denominator;
                if (factor < -Epsilon || factor > 1.0 + Epsilon || other < -Epsilon || other > 1.0 + Epsilon)
                    continue;
                AddUnique(values, floor.X0 + factor * rx);
            }
        }
        values.Sort();
        return values;
    }

    private static bool ValidatePolygon(PlanarPolygon polygon)
    {
        if (polygon?.Loops == null || polygon.Loops.Count == 0
            || polygon.Loops.Count(loop => !loop.IsHole) != 1)
            return false;
        foreach (var loop in polygon.Loops)
        {
            if (loop?.Points == null || loop.Points.Count < 3)
                return false;
            if (loop.Points.Any(point => point == null || !IsFinite(point.X) || !IsFinite(point.Y)))
                return false;
        }
        return PlanarPolygonGeometry.Area(polygon) > Epsilon;
    }

    private static List<Edge> EdgesOf(PlanarPolygon polygon)
    {
        var result = new List<Edge>();
        foreach (var loop in polygon.Loops)
        {
            for (var i = 0; i < loop.Points.Count; i++)
            {
                var start = loop.Points[i];
                var end = loop.Points[(i + 1) % loop.Points.Count];
                if (Math.Abs(start.X - end.X) <= Epsilon && Math.Abs(start.Y - end.Y) <= Epsilon)
                    continue;
                result.Add(new Edge(start, end));
            }
        }
        return result;
    }

    private static double[] Simpson(double x0, double x1, double[] first, double[] center, double[] last)
    {
        var result = new double[4];
        for (var i = 0; i < 4; i++)
            result[i] = (x1 - x0) * (first[i] + 4.0 * center[i] + last[i]) / 6.0;
        return result;
    }

    private static double[] Add(double[] first, double[] second)
    {
        var result = new double[4];
        for (var i = 0; i < 4; i++)
            result[i] = first[i] + second[i];
        return result;
    }

    private static double[] Subtract(double[] first, double[] second)
    {
        var result = new double[4];
        for (var i = 0; i < 4; i++)
            result[i] = first[i] - second[i];
        return result;
    }

    private static double[] Scale(double[] value, double factor)
    {
        var result = new double[4];
        for (var i = 0; i < 4; i++)
            result[i] = value[i] * factor;
        return result;
    }

    private static double Norm(double[] value) => value.Sum(item => Math.Abs(item));

    private static void AddUnique(List<double> values, double value)
    {
        if (IsFinite(value) && !values.Any(existing => Math.Abs(existing - value) <= Epsilon))
            values.Add(value);
    }

    private static void AddInRange(List<double> values, double value, double minimum, double maximum)
    {
        if (value > minimum + Epsilon && value < maximum - Epsilon)
            AddUnique(values, value);
    }

    private static GroundProblem Problem(string code, string zoneId, string boundaryId, string message) =>
        new GroundProblem { Code = code, ZoneId = zoneId, BoundaryId = boundaryId, Message = message };

    private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

    private sealed class Crossing
    {
        public Crossing(Edge edge, double y) { Edge = edge; Y = y; }
        public Edge Edge { get; }
        public double Y { get; }
    }

    private sealed class Band
    {
        public Band(Edge low, Edge high) { Low = low; High = high; }
        public Edge Low { get; }
        public Edge High { get; }
    }

    private sealed class Edge
    {
        public Edge(PlanarPoint start, PlanarPoint end)
        {
            X0 = start.X;
            Y0 = start.Y;
            X1 = end.X;
            Y1 = end.Y;
            Length = Math.Sqrt((X1 - X0) * (X1 - X0) + (Y1 - Y0) * (Y1 - Y0));
        }

        public double X0 { get; }
        public double Y0 { get; }
        public double X1 { get; }
        public double Y1 { get; }
        public double Length { get; }

        public double YAt(double x)
        {
            if (Math.Abs(X1 - X0) <= Epsilon)
                return (Y0 + Y1) / 2.0;
            return Y0 + (Y1 - Y0) * (x - X0) / (X1 - X0);
        }
    }
}
