using System;
using System.Collections.Generic;
using System.Linq;
using HlInfil = NPlugin.Core.Calc.Infiltration;
using HlClimate = NPlugin.Core.Calc.Climate;
using NPlugin.Core.HeatLoss.Domain;

namespace NPlugin.Core.HeatLoss.Calc;

/// <summary>Трансмиссия по СП 60 приложению А: Q = A/Rпр × (Tзоны − Tсреды), без скрытых добавок.</summary>
public sealed class Sp50HeatLossCalculator : IHeatLossCalculator
{
    public class TypeParams
    {
        public double R = 1.0;
        public double? N;
        public string Door;
        public string Kind;
        [Obsolete("Температура задаётся физической границей, а не типом конструкции.")]
        public double? TAdj;
    }

    public double? TOut { get; set; }
    public string City { get; set; }
    public double BuildingH { get; set; } = 10;
    public string CornerMethod { get; set; } = "template";
    public double Household { get; set; }
    public bool InfiltrationFromVentilation { get; set; }
    public double? AirDensityKgPerM3 { get; set; }
    public double AirHeatCapacityKJPerKgK { get; set; } = 1.0;
    public double InternalDeltaThresholdK { get; set; } = 4.0;
    public Dictionary<string, double> ManualInfiltration { get; } = new Dictionary<string, double>();
    public Dictionary<string, TypeParams> TypeParamsByCode { get; } = new Dictionary<string, TypeParams>();

    public HeatLossResult Calculate(HeatLossInput input)
    {
        input = input ?? new HeatLossInput();
        var result = new HeatLossResult();
        var zones = input.Zones?.ToList() ?? new List<ThermalZone>();
        var boundaries = input.Boundaries?.ToList() ?? new List<ThermalBoundary>();
        if (boundaries.Count == 0 && ((input.GeometryRows?.Count ?? 0) > 0 || (input.Rooms?.Count ?? 0) > 0))
            AdaptLegacyInput(input, zones, boundaries, result);

        var zonesById = new Dictionary<string, ThermalZone>(StringComparer.Ordinal);
        var numbersByZone = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var zone in zones)
        {
            if (string.IsNullOrWhiteSpace(zone.ZoneId))
            {
                AddError(result, null, null, "MissingZoneId", "У тепловой зоны отсутствует устойчивый ZoneId.");
                continue;
            }
            if (zonesById.ContainsKey(zone.ZoneId))
            {
                AddError(result, zone.ZoneId, null, "DuplicateZoneId", "ZoneId повторяется: " + zone.ZoneId);
                continue;
            }
            zonesById.Add(zone.ZoneId, zone);
            numbersByZone[zone.ZoneId] = zone.Number ?? "";
        }

        var losses = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var zone in zones)
        {
            if (!zonesById.TryGetValue(zone.ZoneId ?? "", out var unique) || !ReferenceEquals(zone, unique) || zone.Status == ThermalZoneStatus.Excluded)
                continue;
            if (zone.Status == ThermalZoneStatus.RequiresReview)
            {
                AddError(result, zone.ZoneId, null, "ZoneRequiresReview", "Тепловая зона не подтверждена инженером.");
                continue;
            }
            if (!IsFinite(zone.TemperatureC))
                AddError(result, zone.ZoneId, null, "MissingZoneTemperature", "Не задана температура зоны " + zone.ZoneId + ".");
            else
                losses[zone.ZoneId] = 0.0;
        }

        var tOut = ResolveTOut();
        var ventilation = new Dictionary<string, double>(StringComparer.Ordinal);
        var infiltration = new Dictionary<string, double>(StringComparer.Ordinal);
        var seenBoundaries = new HashSet<string>(StringComparer.Ordinal);
        foreach (var boundary in boundaries)
        {
            if (string.IsNullOrWhiteSpace(boundary.BoundaryId))
            {
                AddError(result, boundary.ZoneId, null, "MissingBoundaryId", "У границы отсутствует BoundaryId.");
                continue;
            }
            if (!seenBoundaries.Add(boundary.BoundaryId))
            {
                AddError(result, boundary.ZoneId, boundary.BoundaryId, "DuplicateBoundaryId", "BoundaryId повторяется: " + boundary.BoundaryId);
                continue;
            }
            if (!zonesById.TryGetValue(boundary.ZoneId ?? "", out var zone))
            {
                AddError(result, boundary.ZoneId, boundary.BoundaryId, "MissingZone", "Граница ссылается на неизвестную зону.");
                continue;
            }
            if (zone.Status == ThermalZoneStatus.Excluded)
                continue;

            var flow = new BoundaryHeatFlow
            {
                BoundaryId = boundary.BoundaryId,
                ZoneId = zone.ZoneId,
                AdjacentZoneId = boundary.AdjacentZoneId,
            };
            ((List<BoundaryHeatFlow>)result.BoundaryFlows).Add(flow);

            if (!IsPositive(boundary.AreaM2))
            {
                AddError(result, zone.ZoneId, boundary.BoundaryId, "InvalidArea", "Площадь границы должна быть конечной и больше нуля.");
                continue;
            }
            if (!IsFinite(zone.TemperatureC))
                continue;
            if (boundary.Environment == BoundaryEnvironment.Unknown)
            {
                AddError(result, zone.ZoneId, boundary.BoundaryId, "UnknownEnvironment", "Среда границы не подтверждена.");
                continue;
            }
            if (boundary.Environment == BoundaryEnvironment.SameZone)
            {
                flow.TemperatureDifferenceK = 0.0;
                flow.HeatFlowW = 0.0;
                flow.Formula = "Внутри одной тепловой зоны";
                continue;
            }
            if (boundary.Environment == BoundaryEnvironment.Ground)
            {
                if (input.ExternalGroundCalculation)
                {
                    flow.Formula = "Отдельный расчёт по СП 50, приложение Г.7";
                    continue;
                }
                AddError(result, zone.ZoneId, boundary.BoundaryId, "GroundModuleRequired",
                    "Грунтовая граница требует отдельного подтверждённого расчёта по СП 50, приложение Г.7.");
                continue;
            }
            if (!IsPositive(boundary.ResistanceM2KW))
            {
                AddError(result, zone.ZoneId, boundary.BoundaryId, "InvalidResistance", "Требуется подтверждённое Rпр > 0 м²·К/Вт.");
                continue;
            }
            if (!IsNonNegativeFinite(boundary.LinearPsiWPerMK) || !IsNonNegativeFinite(boundary.LinearLengthM)
                || !IsNonNegativeFinite(boundary.PointChiWPerK) || !IsNonNegativeFinite(boundary.PointCount))
            {
                AddError(result, zone.ZoneId, boundary.BoundaryId, "InvalidThermalInclusion", "ψ, χ, длины и количество включений должны быть конечными и неотрицательными.");
                continue;
            }
            var linearCoefficient = boundary.LinearPsiWPerMK * boundary.LinearLengthM;
            var pointCoefficient = boundary.PointChiWPerK * boundary.PointCount;
            if (boundary.CalculationMethod == ThermalCalculationMethod.ReducedResistance
                && (linearCoefficient > 0.0 || pointCoefficient > 0.0))
            {
                AddError(result, zone.ZoneId, boundary.BoundaryId, "DuplicateThermalInclusion",
                    "Rпр уже приведённое; те же ψ/χ нельзя добавлять повторно. Выберите элементный метод с однородным R.");
                continue;
            }

            double? adjacentTemperature;
            if (boundary.Environment == BoundaryEnvironment.AdjacentZone)
            {
                ThermalZone adjacentZone = null;
                var isAdjacentInSnapshot = !string.IsNullOrEmpty(boundary.AdjacentZoneId)
                    && zonesById.TryGetValue(boundary.AdjacentZoneId, out adjacentZone);
                adjacentTemperature = isAdjacentInSnapshot
                    ? adjacentZone.TemperatureC
                    : boundary.AdjacentTemperatureC;
                if (!IsFinite(adjacentTemperature))
                {
                    AddError(result, zone.ZoneId, boundary.BoundaryId, "MissingAdjacentTemperature", "Не задана температура смежной зоны.");
                    continue;
                }
            }
            else
            {
                adjacentTemperature = tOut;
                if (!IsFinite(adjacentTemperature))
                {
                    AddError(result, zone.ZoneId, boundary.BoundaryId, "MissingOutdoorTemperature", "Не задана расчётная температура наружного воздуха.");
                    continue;
                }
            }

            var delta = zone.TemperatureC.Value - adjacentTemperature.Value;
            flow.TemperatureDifferenceK = delta;
            if (boundary.Environment == BoundaryEnvironment.AdjacentZone && Math.Abs(delta) <= InternalDeltaThresholdK)
            {
                flow.HeatFlowW = 0.0;
                flow.Formula = "СП 60: |ΔT| ≤ 4 K";
                continue;
            }

            var coefficient = boundary.AreaM2 / boundary.ResistanceM2KW.Value + linearCoefficient + pointCoefficient;
            var q = coefficient * delta;
            if (!IsFinite(q))
            {
                AddError(result, zone.ZoneId, boundary.BoundaryId, "NonFiniteHeatFlow", "Результат теплового потока не является конечным числом.");
                continue;
            }
            flow.HeatFlowW = q;
            flow.Formula = boundary.CalculationMethod == ThermalCalculationMethod.Elemental
                ? "Q = (A / R + ΣψL + ΣχN) × ΔT"
                : "Q = A / Rпр × ΔT";
            if (losses.ContainsKey(zone.ZoneId))
                losses[zone.ZoneId] += q;
        }

        result.TransmissionBySpace = new Dictionary<string, double>(losses, StringComparer.Ordinal);
        foreach (var zone in zones)
        {
            if (!losses.TryGetValue(zone.ZoneId ?? "", out var q))
                continue;
            AirHeat(zone, tOut, result, out var qVent, out var qInf);
            ventilation[zone.ZoneId] = qVent;
            infiltration[zone.ZoneId] = qInf;
            q += qVent + qInf;
            if (Household != 0.0)
                q -= Household * zone.FloorAreaM2;
            losses[zone.ZoneId] = q;
        }

        result.HasCalculation = result.Errors.Count == 0;
        result.LossesBySpace = losses;
        result.VentilationBySpace = ventilation;
        result.InfiltrationBySpace = infiltration;
        result.LossesByRoom = losses.GroupBy(pair => numbersByZone.TryGetValue(pair.Key, out var number) ? number : "", StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Sum(pair => pair.Value), StringComparer.Ordinal);
        return result;
    }

    private void AirHeat(ThermalZone zone, double? tOut, HeatLossResult result, out double qVent, out double qInf)
    {
        qVent = 0.0;
        qInf = 0.0;
        if (ManualInfiltration.TryGetValue(zone.ZoneId, out var byId))
            qInf = byId;
        else if (ManualInfiltration.TryGetValue(zone.Number ?? "", out var byNumber))
            qInf = byNumber;
        if (!InfiltrationFromVentilation)
            return;
        if (!IsFinite(zone.TemperatureC) || !IsFinite(tOut))
        {
            AddError(result, zone.ZoneId, null, "MissingVentilationTemperature", "Для нагрева наружного воздуха нужны температуры зоны и наружного воздуха.");
            return;
        }
        qVent = HlInfil.Vent(zone.VentilationM3PerHour, zone.TemperatureC.Value, tOut.Value,
            AirDensityKgPerM3, AirHeatCapacityKJPerKgK);
    }

    private double? ResolveTOut()
    {
        if (!string.IsNullOrEmpty(City))
            return HlClimate.Find(City)?.TOut;
        return IsFinite(TOut) ? TOut : null;
    }

    private void AdaptLegacyInput(
        HeatLossInput input,
        List<ThermalZone> zones,
        List<ThermalBoundary> boundaries,
        HeatLossResult result)
    {
        var rooms = input.Rooms?.ToList() ?? new List<RoomExplication>();
        foreach (var room in rooms)
        {
            zones.Add(new ThermalZone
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
                Status = ThermalZoneStatus.Ready,
            });
        }

        var rows = input.GeometryRows?.ToList() ?? new List<ConstructionRow>();
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            RoomExplication room = null;
            if (!string.IsNullOrEmpty(row.RoomInstanceId))
            {
                var matches = rooms.Where(candidate => string.Equals(candidate.SpaceId, row.RoomInstanceId, StringComparison.Ordinal)).ToList();
                if (matches.Count == 1)
                    room = matches[0];
            }
            else
            {
                var matches = rooms.Where(candidate => string.Equals(candidate.Number ?? "", row.RoomNumber ?? "", StringComparison.Ordinal)).ToList();
                if (matches.Count == 1)
                    room = matches[0];
                else if (matches.Count > 1)
                    AddError(result, null, row.BoundaryId, "AmbiguousRoomNumber", "Номер " + row.RoomNumber + " принадлежит нескольким зонам; требуется SpaceId.");
            }
            if (room == null)
            {
                AddError(result, row.RoomInstanceId, row.BoundaryId, "MissingZone", "Строка геометрии не сопоставлена единственному SpaceId.");
                continue;
            }

            TypeParams parameters = null;
            if (row.TypeCode != null)
                TypeParamsByCode.TryGetValue(row.TypeCode, out parameters);
            var area = row.F > 0 ? row.F : row.A * row.B;
            area *= row.Count > 0 ? row.Count : 1;
            boundaries.Add(new ThermalBoundary
            {
                BoundaryId = row.BoundaryId ?? "legacy:" + index,
                ZoneId = room.SpaceId,
                AdjacentZoneId = row.AdjacentZoneId,
                AdjacentTemperatureC = row.AdjacentTemperature,
                AdjacentRegime = row.AdjacentRegime,
                Environment = LegacyEnvironment(row),
                ConstructionTypeCode = row.TypeCode,
                ResistanceM2KW = parameters?.R,
                AreaM2 = area,
                SourceElementId = row.SourceElementId,
            });
        }
    }

    private static BoundaryEnvironment LegacyEnvironment(ConstructionRow row)
    {
        if (row.BoundaryEnvironment.HasValue)
            return row.BoundaryEnvironment.Value;
        if (row.AdjacentTemperature.HasValue || !string.IsNullOrEmpty(row.AdjacentZoneId)
            || string.Equals(row.ClassName, "внутренняя", StringComparison.OrdinalIgnoreCase))
            return BoundaryEnvironment.AdjacentZone;
        var prefix = row.TypeCode == null ? "" : row.TypeCode.Length >= 2 ? row.TypeCode.Substring(0, 2) : row.TypeCode;
        if (prefix == "ПЛ" || prefix == "НСГ")
            return BoundaryEnvironment.Ground;
        if (string.Equals(row.ClassName, "наружная", StringComparison.OrdinalIgnoreCase) || row.Orientation.HasValue)
            return BoundaryEnvironment.OutdoorAir;
        return BoundaryEnvironment.Unknown;
    }

    private static bool IsFinite(double? value) => value.HasValue && !double.IsNaN(value.Value) && !double.IsInfinity(value.Value);
    private static bool IsPositive(double value) => !double.IsNaN(value) && !double.IsInfinity(value) && value > 0.0;
    private static bool IsPositive(double? value) => IsFinite(value) && value.Value > 0.0;
    private static bool IsNonNegativeFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value) && value >= 0.0;

    private static void AddError(HeatLossResult result, string zoneId, string boundaryId, string code, string message)
    {
        ((List<HeatLossValidationError>)result.Errors).Add(new HeatLossValidationError
        {
            ZoneId = zoneId,
            BoundaryId = boundaryId,
            Code = code,
            Message = message,
        });
    }
}
