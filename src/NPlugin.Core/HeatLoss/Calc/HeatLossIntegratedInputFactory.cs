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
                Status = ThermalZoneStatus.Ready,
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
        string ventilationParameter)
    {
        var climateSource = "HeatLossProfile.DesignTOut";
        var climateReason = "Ручной климат действующего профиля. Ветер не используется: самостоятельные пути инфильтрации не заданы.";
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
                ManualWindSpeedMPerSecond = 0.0,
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
                Status = AirZoneStatus.Ready,
                TemperatureC = room.Temperature,
                TemperatureSource = "Space." + temperatureParameter,
                TemperatureRevision = profileRevision,
                TemperatureReason = "Проектная температура из параметра Space.",
                IsTemperatureConfirmed = room.Temperature.HasValue,
                HeatingSystemId = "local:" + room.SpaceId,
                IsVentilationApplicable = true,
                IsInfiltrationApplicable = false,
                InfiltrationNotApplicableReason = "Самостоятельная инфильтрация не рассчитывается: пути, проницаемость и ветер не переданы в текущем профиле.",
                InfiltrationBalanceMode = InfiltrationBalanceMode.Independent,
                Flows = new List<AirFlowInput>
                {
                    new AirFlowInput
                    {
                        FlowId = "ventilation:" + room.SpaceId,
                        Kind = AirFlowKind.NaturalOutdoorSupply,
                        VolumeFlowM3PerHour = room.IsVentilationConfirmed ? room.Ventilation : (double?)null,
                        Source = room.VentilationSource ?? "Space." + ventilationParameter,
                        Revision = room.VentilationRevision ?? profileRevision,
                        IsConfirmed = room.IsVentilationConfirmed,
                    },
                },
            }).ToList(),
        };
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
                .ToList(),
            Boundaries = (snapshot.PhysicalBoundaries ?? new List<PhysicalBoundarySnapshot>())
                .OrderBy(boundary => boundary.PhysicalBoundaryId, StringComparer.Ordinal)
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
