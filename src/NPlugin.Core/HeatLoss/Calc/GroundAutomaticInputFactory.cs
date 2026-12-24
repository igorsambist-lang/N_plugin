using System;
using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Rules;

namespace NPlugin.Core.HeatLoss.Calc;

/// <summary>Формирует черновые входы Г.7 по фактическим физическим границам.</summary>
public static class GroundAutomaticInputFactory
{
    public static List<GroundConstructionInput> Create(AnalysisSnapshot snapshot, HeatingDesignInput transmission)
    {
        var result = new List<GroundConstructionInput>();
        var physical = (snapshot.PhysicalBoundaries ?? new List<PhysicalBoundarySnapshot>())
            .Where(item => item.Environment == BoundaryEnvironment.Ground).ToList();
        var floors = physical.Where(item => item.FaceKind == BoundaryFaceKind.Bottom).ToList();
        var floorZones = CalculateFloors(floors, transmission.GeometryRevision);
        foreach (var boundary in transmission.Boundaries.Where(item => item.Environment == BoundaryEnvironment.Ground))
        {
            var fragment = physical.FirstOrDefault(item => boundary.BoundaryId == item.PhysicalBoundaryId
                || boundary.BoundaryId != null && boundary.BoundaryId.StartsWith(item.PhysicalBoundaryId + "|side:", StringComparison.Ordinal));
            if (fragment == null || string.IsNullOrEmpty(boundary.BoundaryId) || boundary.BoundaryId.Contains("|fill:")) continue;
            var geometry = fragment.GroundGeometry;
            var isWall = fragment.FaceKind == BoundaryFaceKind.Side;
            var areas = isWall ? geometry?.Zones : floorZones.TryGetValue(fragment.PhysicalBoundaryId, out var floor) ? floor : null;
            if (areas?.Count > 0 && Math.Abs(areas.Sum(item => item.AreaM2) - boundary.AreaM2) > Math.Max(0.01, boundary.AreaM2 * 0.001)) areas = null;
            var zone = transmission.Zones.FirstOrDefault(item => item.ZoneId == boundary.ZoneId);
            result.Add(new GroundConstructionInput
            {
                BoundaryId = boundary.BoundaryId,
                ZoneId = boundary.ZoneId,
                Kind = isWall ? GroundConstructionKind.Wall : GroundConstructionKind.Floor,
                IsAutomaticGeometry = true,
                IsGeometryConfirmed = false,
                InsulationThicknessM = geometry?.InsulationThicknessM ?? 0,
                InsulationConductivityWPerMK = geometry?.InsulationConductivityWPerMK,
                InsulationSource = geometry?.InsulationSource,
                InsulationRevision = transmission.GeometryRevision,
                GeometrySource = areas?.Count > 0 ? geometry?.Source + (isWall ? "" : "; зоны вдоль наружного контура плиты")
                    : "Не удалось установить все исходные данные Г.7 по физической границе.",
                TemperatureDeltaK = zone?.TemperatureC - transmission.OutdoorTemperatureC,
                Zones = areas?.Select(item => new GroundZoneArea { Zone = item.Zone, AreaM2 = item.AreaM2 }).ToList() ?? new List<GroundZoneArea>(),
            });
        }
        return result;
    }

    private static Dictionary<string, List<GroundZoneArea>> CalculateFloors(List<PhysicalBoundarySnapshot> floors, string revision)
    {
        var result = new Dictionary<string, List<GroundZoneArea>>(StringComparer.Ordinal);
        if (floors.Count == 0 || floors.Any(item => item.GroundGeometry?.FloorFootprint == null
            || item.GroundGeometry.SlabOutline == null || !item.GroundGeometry.BuriedDepthM.HasValue)) return result;
        var depth = floors[0].GroundGeometry.BuriedDepthM.Value;
        if (floors.Any(item => Math.Abs(item.GroundGeometry.BuriedDepthM.Value - depth) > 0.01)) return result;
        var outlines = floors.GroupBy(item => new { item.SourceDocumentKey, item.LinkInstanceId, item.SourceElementId })
            .Select(group => group.First().GroundGeometry.SlabOutline).ToList();
        var exterior = GroundFloorOutline.Create(outlines);
        if (exterior == null) return result;
        var layout = new GroundFloorLayoutInput { BuildingId = "confirmed-slab-candidate", GeometryRevision = revision,
            BuildingExterior = exterior, AverageBuriedWallHeightM = depth,
            Floors = floors.Select(item => new GroundFloorSurface { FloorId = item.PhysicalBoundaryId,
                ZoneId = item.ZoneAId, Footprint = item.GroundGeometry.FloorFootprint }).ToList() };
        var calculated = GroundFloorGeometry.Calculate(layout);
        if (!calculated.IsVerified) return result;
        foreach (var floor in calculated.Floors) result[floor.FloorId] = floor.Zones;
        return result;
    }
}
