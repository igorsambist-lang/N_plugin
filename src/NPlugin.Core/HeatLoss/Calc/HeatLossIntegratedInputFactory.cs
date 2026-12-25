using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using NPlugin.Core.Calc;
using NPlugin.Core.HeatLoss.Domain;

namespace NPlugin.Core.HeatLoss.Calc;

public static class HeatLossIntegratedInputFactory
{
    public static HeatLossIntegratedInput Create(
        HeatLossInput input,
        IReadOnlyList<ThermalPropertySet> properties,
        string climateSource,
        string climateRevision,
        double? outdoorTemperatureC,
        string geometryRevision,
        AirBalanceInput air,
        IReadOnlyList<GroundConstructionInput> ground = null)
    {
        input = input ?? new HeatLossInput();
        var result = new HeatLossIntegratedInput
        {
            Air = air,
            Ground = ground?.ToList() ?? new List<GroundConstructionInput>(),
        };
        var transmission = new HeatingDesignInput
        {
            ClimateSource = climateSource,
            ClimateRevision = climateRevision,
            OutdoorTemperatureC = outdoorTemperatureC,
            GeometryRevision = geometryRevision,
            ExternalGroundCalculation = true,
            Properties = properties?.ToList() ?? new List<ThermalPropertySet>(),
            Zones = input.Zones?.ToList() ?? new List<ThermalZone>(),
            Boundaries = input.Boundaries?.ToList() ?? new List<ThermalBoundary>(),
        };
        result.Transmission = transmission;
        if (transmission.Boundaries.Count > 0 || transmission.Zones.Count > 0)
            return result;

        var rooms = input.Rooms?.ToList() ?? new List<RoomExplication>();
        foreach (var room in rooms)
        {
            transmission.Zones.Add(new ThermalZone
            {
                ZoneId = room.SpaceId,
                SourceUniqueId = room.SpaceId,
                LevelName = room.LevelName,
                Number = room.Number,
                Name = room.Name,
                TemperatureC = room.Temperature,
                FloorAreaM2 = room.RoomArea,
                VolumeM3 = room.Volume,
                VentilationM3PerHour = room.Ventilation,
                Regime = ThermalRegime.Heated,
                Status = room.IsExcluded ? ThermalZoneStatus.Excluded : (room.HasUnconfirmedDecision || (room.RequiresBindingReview || room.BindingStatus == "RequiresReview") && !room.IsStandalone) ? ThermalZoneStatus.RequiresReview : ThermalZoneStatus.Ready,
            });
        }

        var rows = input.GeometryRows?.ToList() ?? new List<ConstructionRow>();
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            var matches = !string.IsNullOrEmpty(row.RoomInstanceId)
                ? rooms.Where(room => string.Equals(room.SpaceId, row.RoomInstanceId, StringComparison.Ordinal)).ToList()
                : rooms.Where(room => string.Equals(room.Number ?? string.Empty, row.RoomNumber ?? string.Empty, StringComparison.Ordinal)).ToList();
            if (matches.Count != 1)
            {
                var code = string.IsNullOrEmpty(row.RoomInstanceId) && matches.Count > 1 ? "AmbiguousRoomNumber" : "MissingZone";
                var message = matches.Count > 1
                    ? "Номер " + row.RoomNumber + " принадлежит нескольким зонам; требуется SpaceId."
                    : "Строка геометрии не сопоставлена единственному SpaceId.";
                result.AdapterProblems.Add(Problem(code, row.RoomInstanceId, row.BoundaryId, message));
                continue;
            }

            if (matches[0].IsExcluded) continue;
            var area = row.F > 0 ? row.F : row.A * row.B;
            area *= row.Count > 0 ? row.Count : 1;
            transmission.Boundaries.Add(new ThermalBoundary
            {
                BoundaryId = row.BoundaryId ?? "legacy:" + index,
                ZoneId = matches[0].SpaceId,
                AdjacentZoneId = row.AdjacentZoneId,
                AdjacentTemperatureC = row.AdjacentTemperature,
                AdjacentRegime = row.AdjacentRegime,
                Environment = LegacyEnvironment(row),
                ConstructionTypeCode = row.TypeCode,
                ThermalPropertySetId = row.TypeCode,
                AreaM2 = area,
                SourceElementId = row.SourceElementId,
            });
        }
        return result;
    }

    public static AirBalanceInput CreateAirInput(
        IReadOnlyList<RoomExplication> rooms,
        string geometryRevision,
        string documentId,
        string documentName,
        double? outdoorTemperatureC,
        string profileRevision,
        string temperatureParameter,
        string ventilationParameter,
        string infiltrationNotApplicableReason = null,
        string confirmedClimateSource = null, double? windSpeedMPerSecond = null)
    {
        var climateSource = confirmedClimateSource ?? "HeatLossProfile.DesignTOut";
        var climateReason = "Ручной климат действующего профиля.";
        return new AirBalanceInput
        {
            GeometryRevision = geometryRevision,
            Climate = new ClimateSelection
            {
                LocationId = string.IsNullOrWhiteSpace(documentId) ? null : documentId + ":design-heating",
                City = documentName,
                Scenario = ClimateScenario.DesignHeating,
                IsConfirmed = outdoorTemperatureC.HasValue,
                ManualOutdoorTemperatureC = outdoorTemperatureC,
                ManualWindSpeedMPerSecond = windSpeedMPerSecond ?? (string.IsNullOrWhiteSpace(infiltrationNotApplicableReason) ? (double?)null : 0.0),
                OverrideSource = climateSource,
                OverrideReason = climateReason,
                IsOverrideConfirmed = outdoorTemperatureC.HasValue,
            },
            AirProperties = new AirPropertiesInput
            {
                DensityKgPerM3 = outdoorTemperatureC.HasValue ? OvMath.RhoAir(outdoorTemperatureC.Value) : (double?)null,
                HeatCapacityKJPerKgK = 1.0,
                Source = "Infiltration.Vent: ρ=353/(273+Tнар), c=1 кДж/(кг·К)",
                Revision = profileRevision,
                IsConfirmed = outdoorTemperatureC.HasValue,
            },
            Zones = (rooms ?? new List<RoomExplication>()).Select(room => new AirZoneInput
            {
                ZoneId = room.SpaceId,
                Status = room.IsExcluded ? AirZoneStatus.Excluded : AirZoneStatus.Ready,
                TemperatureC = room.Temperature,
                TemperatureSource = "Space." + temperatureParameter,
                TemperatureRevision = profileRevision,
                TemperatureReason = "Проектная температура из параметра Space.",
                IsTemperatureConfirmed = room.Temperature.HasValue,
                HeatingSystemId = "local:" + room.SpaceId,
                IsVentilationApplicable = true,
                IsInfiltrationApplicable = string.IsNullOrWhiteSpace(infiltrationNotApplicableReason),
                InfiltrationNotApplicableReason = infiltrationNotApplicableReason,
                InfiltrationBalanceMode = InfiltrationBalanceMode.Independent,
                ModelAirflow = room.ModelAirflow,
                Flows = CreateModelAirFlows(room, ventilationParameter, profileRevision),
            }).ToList(),
        };
    }

    public static List<AirFlowInput> CreateModelAirFlows(RoomExplication room, string ventilationParameter, string revision)
    {
        var model = room.ModelAirflow;
        var result = new List<AirFlowInput>();
        if (model?.HasModelAirflow != true)
        {
            result.Add(new AirFlowInput { FlowId = "ventilation:" + room.SpaceId, Kind = AirFlowKind.NaturalOutdoorSupply,
                VolumeFlowM3PerHour = room.IsVentilationConfirmed ? room.Ventilation : (double?)null,
                Source = room.VentilationSource ?? "Space." + ventilationParameter, Revision = room.VentilationRevision ?? revision,
                IsConfirmed = room.IsVentilationConfirmed });
            return result;
        }
        // The total mechanical supply is not necessarily all outdoor air. Keep the required outdoor value separate.
        if (model.Supply.HasValue)
        {
            var outdoorConfirmed = room.IsVentilationConfirmed && room.Ventilation > 0 && room.Ventilation <= model.Supply.Value + 0.001;
            result.Add(new AirFlowInput { FlowId = "model-supply:" + room.SpaceId,
                Kind = outdoorConfirmed ? AirFlowKind.MechanicalOutdoorSupply : AirFlowKind.Unknown,
                VolumeFlowM3PerHour = outdoorConfirmed ? room.Ventilation : model.Supply,
                Source = outdoorConfirmed ? room.VentilationSource + "; Space mechanical supply" : model.ActualSupplyM3PerHour > 0 ? "Space.ActualSupplyAirflow" : "Space.DesignSupplyAirflow",
                Revision = revision, IsConfirmed = false });
        }
        else if (room.IsVentilationConfirmed || model.RequiredOutdoorM3PerHour > 0)
            result.Add(new AirFlowInput { FlowId = "required-outdoor:" + room.SpaceId, Kind = AirFlowKind.Unknown,
                VolumeFlowM3PerHour = room.IsVentilationConfirmed ? room.Ventilation : model.RequiredOutdoorM3PerHour,
                Source = room.IsVentilationConfirmed ? room.VentilationSource : "Space.OutdoorAirflow (required)", Revision = revision, IsConfirmed = false });
        if (model.Exhaust.HasValue)
            result.Add(new AirFlowInput { FlowId = "model-exhaust:" + room.SpaceId, Kind = AirFlowKind.MechanicalExhaust,
                VolumeFlowM3PerHour = model.Exhaust, Source = model.ActualExhaustM3PerHour > 0 ? "Space.ActualExhaustAirflow" : "Space.DesignExhaustAirflow",
                Revision = revision, IsConfirmed = false });
        return result;
    }
    /// <summary>Создаёт черновые пути утечек из фактических заполнений наружных физических границ.</summary>
    public static void AddModelInfiltrationPaths(AirBalanceInput air, AnalysisSnapshot snapshot)
    {
        var physical = snapshot.PhysicalBoundaries ?? new List<PhysicalBoundarySnapshot>();
        var highestElevation = physical.Where(boundary => boundary.MaxElevationM.HasValue).Select(boundary => boundary.MaxElevationM.Value).DefaultIfEmpty(double.NaN).Max();
        var byZone = air.Zones.Where(zone => zone.IsInfiltrationApplicable && zone.Status != AirZoneStatus.Excluded).ToDictionary(zone => zone.ZoneId, StringComparer.Ordinal);
        foreach (var boundary in physical.Where(boundary => boundary.Environment == BoundaryEnvironment.OutdoorAir))
        {
            if (!byZone.TryGetValue(boundary.ZoneAId ?? "", out var zone)) continue;
            foreach (var fill in boundary.FillingAreas ?? new List<BoundaryFillingArea>())
            {
                if (fill.AreaM2 <= 0) continue;
                var opening = boundary.Openings.FirstOrDefault(item => item.OpeningId == fill.OpeningId);
                var ground = boundary.GroundElevationM;
                zone.InfiltrationPaths.Add(new InfiltrationPathInput
                {
                    PathId = boundary.PhysicalBoundaryId + ":" + fill.OpeningId,
                    AreaM2 = fill.AreaM2,
                    BuildingHeightM = ground.HasValue && highestElevation > ground.Value ? highestElevation - ground.Value : (double?)null,
                    OpeningHeightM = ground.HasValue && fill.ElevationM.HasValue ? fill.ElevationM.Value - ground.Value : (double?)null,
                    WindSpeedMPerSecond = air.Climate?.ManualWindSpeedMPerSecond,
                    Source = "Физическое заполнение: " + (opening?.SourceElementId ?? fill.OpeningId),
                    Revision = air.GeometryRevision, IsConfirmed = false,
                });
            }
        }
    }
    public static List<HeatingDesignProblem> ValidatePhysicalCoverage(AnalysisSnapshot snapshot, IReadOnlyList<RoomExplication> rooms)
    {
        var problems = new List<HeatingDesignProblem>();
        var boundaries = snapshot.PhysicalBoundaries ?? new List<PhysicalBoundarySnapshot>();
        var rows = snapshot.PhysicalRows ?? new List<ConstructionRow>();
        foreach (var room in rooms.Where(item => !item.IsExcluded))
        {
            var relevant = boundaries.Where(boundary => boundary.ZoneAId == room.SpaceId || boundary.ZoneBId == room.SpaceId).ToList();
            if (relevant.Count == 0)
                problems.Add(Problem("MissingPhysicalShell", room.SpaceId, null, "Для пространства отсутствует физическая 3D-оболочка."));
            foreach (var boundary in relevant)
            {
                if (boundary.Environment == BoundaryEnvironment.SameZone && boundary.IsComplete && boundary.UnfilledOpeningAreaM2 <= 0.0001)
                    continue;
                if (!boundary.IsComplete || boundary.UnfilledOpeningAreaM2 > 0.0001)
                {
                    problems.Add(Problem("IncompletePhysicalBoundary", room.SpaceId, boundary.PhysicalBoundaryId,
                        boundary.DiagnosticMessage ?? "Не подтверждена геометрия или заполнение проёма."));
                    continue;
                }
                var area = rows.Where(row => row.RoomInstanceId == room.SpaceId && row.BoundaryId != null
                    && row.BoundaryId.StartsWith(boundary.PhysicalBoundaryId + "|side:", StringComparison.Ordinal))
                    .Sum(row => row.F * Math.Max(1, row.Count));
                var expected = boundary.OpaqueNetAreaM2 + boundary.FillingAreaM2;
                if (Math.Abs(area - expected) > Math.Max(0.01, expected * 0.001))
                    problems.Add(Problem("PhysicalBoundaryNotAccounted", room.SpaceId, boundary.PhysicalBoundaryId,
                        "Площадь расчётных строк не соответствует физической границе. Проверьте типы и проёмы."));
            }
        }
        return problems;
    }

    public static string CreateGeometryRevision(AnalysisSnapshot snapshot)
    {
        if (snapshot == null)
            return null;
        var value = new
        {
            Rows = (snapshot.PhysicalRows != null && snapshot.PhysicalRows.Count > 0 ? snapshot.PhysicalRows : snapshot.Rows ?? new List<ConstructionRow>())
                .OrderBy(row => row.BoundaryId, StringComparer.Ordinal)
                .ThenBy(row => row.RoomInstanceId, StringComparer.Ordinal)
                .ThenBy(row => row.SourceElementId, StringComparer.Ordinal)
                .Select(row => new { row.BoundaryId, row.RoomInstanceId, row.SourceElementId, row.TypeCode, row.FamilyType, row.A, row.B, row.F, row.Count, row.AdjacentZoneId })
                .ToList(),
            Boundaries = (snapshot.PhysicalBoundaries ?? new List<PhysicalBoundarySnapshot>())
                .OrderBy(boundary => boundary.PhysicalBoundaryId, StringComparer.Ordinal)
                .Select(boundary => new { boundary.PhysicalBoundaryId, boundary.ZoneAId, boundary.ZoneBId, boundary.GeometryRevision, boundary.TransformRevision, boundary.Environment, boundary.FaceKind, boundary.GrossAreaM2, boundary.OpaqueNetAreaM2, boundary.OpeningUnionAreaM2, boundary.FillingAreaM2 })
                .ToList(),
        };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        using (var sha = SHA256.Create())
            return "sha256:" + string.Concat(sha.ComputeHash(bytes).Select(item => item.ToString("x2")));
    }

    private static BoundaryEnvironment LegacyEnvironment(ConstructionRow row)
    {
        if (row.BoundaryEnvironment.HasValue)
            return row.BoundaryEnvironment.Value;
        if (row.AdjacentTemperature.HasValue || !string.IsNullOrEmpty(row.AdjacentZoneId)
            || string.Equals(row.ClassName, "внутренняя", StringComparison.OrdinalIgnoreCase))
            return BoundaryEnvironment.AdjacentZone;
        var prefix = row.TypeCode == null ? string.Empty : row.TypeCode.Length >= 2 ? row.TypeCode.Substring(0, 2) : row.TypeCode;
        if (prefix == "ПЛ" || prefix == "НСГ")
            return BoundaryEnvironment.Ground;
        if (string.Equals(row.ClassName, "наружная", StringComparison.OrdinalIgnoreCase) || row.Orientation.HasValue)
            return BoundaryEnvironment.OutdoorAir;
        return BoundaryEnvironment.Unknown;
    }

    private static HeatingDesignProblem Problem(string code, string zoneId, string boundaryId, string message) => new HeatingDesignProblem
    {
        Code = code,
        ZoneId = zoneId,
        BoundaryId = boundaryId,
        Message = message,
        Source = nameof(HeatLossIntegratedInputFactory),
        Revision = "legacy-adapter-v1",
    };
}
