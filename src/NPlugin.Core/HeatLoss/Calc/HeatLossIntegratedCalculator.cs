using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using NPlugin.Core.HeatLoss.Domain;

namespace NPlugin.Core.HeatLoss.Calc;

public sealed class HeatLossIntegratedCalculator
{
    public HeatLossIntegratedResult Calculate(HeatLossIntegratedInput input)
    {
        var result = new HeatLossIntegratedResult
        {
            NormativeProfile = input?.Transmission?.NormativeProfile ?? HeatingDesignCalculator.CurrentNormativeProfile,
            GeometryRevision = input?.Transmission?.GeometryRevision,
        };
        if (input == null)
        {
            result.Transmission = new HeatingDesignCalculator().Calculate(null);
            AddProblem(result, "MissingIntegratedInput", null, null, "Не задан вход сквозного расчёта.");
            return Complete(result);
        }

        result.Problems.AddRange(input.AdapterProblems ?? new List<HeatingDesignProblem>());
        var transmissionInput = Clone(input.Transmission) ?? new HeatingDesignInput();
        transmissionInput.Zones = transmissionInput.Zones ?? new List<ThermalZone>();
        transmissionInput.Boundaries = transmissionInput.Boundaries ?? new List<ThermalBoundary>();
        transmissionInput.Properties = transmissionInput.Properties ?? new List<ThermalPropertySet>();
        transmissionInput.ExternalGroundCalculation = true;
        result.Transmission = new HeatingDesignCalculator().Calculate(transmissionInput);
        result.Problems.AddRange(result.Transmission.Problems);

        if (!transmissionInput.Zones.Any(zone => zone != null && zone.Status != ThermalZoneStatus.Excluded))
            AddProblem(result, "MissingCalculationZones", null, null, "Не осталось ни одной зоны для расчёта.");
        var excludedZoneIds = new HashSet<string>(transmissionInput.Zones.Where(zone => zone != null && zone.Status == ThermalZoneStatus.Excluded).Select(zone => zone.ZoneId), StringComparer.Ordinal);
        var expectedGroundIds = new HashSet<string>(transmissionInput.Boundaries
            .Where(boundary => boundary != null && boundary.Environment == BoundaryEnvironment.Ground && !excludedZoneIds.Contains(boundary.ZoneId))
            .Select(boundary => boundary.BoundaryId ?? string.Empty), StringComparer.Ordinal);
        var groundInputs = (input.Ground ?? new List<GroundConstructionInput>()).Where(item => item == null || !excludedZoneIds.Contains(item.ZoneId)).ToList();
        var suppliedGroundIds = new HashSet<string>(groundInputs.Where(item => item != null)
            .Select(item => item.BoundaryId ?? string.Empty), StringComparer.Ordinal);
        foreach (var boundaryId in expectedGroundIds.Where(id => !suppliedGroundIds.Contains(id)))
            AddProblem(result, "MissingGroundInput", FindZone(transmissionInput, boundaryId), boundaryId,
                "Для грунтовой границы не переданы подтверждённые зоны I–IV и свойства Г.7.");
        foreach (var groundInput in groundInputs.Where(item => item != null && !expectedGroundIds.Contains(item.BoundaryId ?? string.Empty)))
            AddProblem(result, "UnreferencedGroundInput", groundInput.ZoneId, groundInput.BoundaryId,
                "Грунтовой вход не связан с физической границей текущего снимка.");

        var zoneById = transmissionInput.Zones.Where(zone => zone != null && !string.IsNullOrWhiteSpace(zone.ZoneId))
            .GroupBy(zone => zone.ZoneId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        foreach (var groundInput in groundInputs.Where(item => item != null))
        {
            var boundary = transmissionInput.Boundaries.FirstOrDefault(item => item != null
                && item.Environment == BoundaryEnvironment.Ground && item.BoundaryId == groundInput.BoundaryId);
            if (boundary == null)
                continue;
            if (!string.Equals(boundary.ZoneId, groundInput.ZoneId, StringComparison.Ordinal))
                AddProblem(result, "GroundZoneMismatch", boundary.ZoneId, boundary.BoundaryId,
                    "Грунтовой вход относится к другой тепловой зоне.");
            var area = (groundInput.Zones ?? new List<GroundZoneArea>()).Where(item => item != null).Sum(item => item.AreaM2);
            if (double.IsNaN(area) || double.IsInfinity(area) || Math.Abs(boundary.AreaM2 - area) > Math.Max(0.01, boundary.AreaM2 * 0.001))
                AddProblem(result, "GroundAreaMismatch", boundary.ZoneId, boundary.BoundaryId,
                    "Площадь зон Г.7 не совпадает с площадью физической границы.");
            if (zoneById.TryGetValue(boundary.ZoneId ?? string.Empty, out var zone) && zone.TemperatureC.HasValue
                && transmissionInput.OutdoorTemperatureC.HasValue
                && (!groundInput.TemperatureDeltaK.HasValue || Math.Abs(groundInput.TemperatureDeltaK.Value -
                    (zone.TemperatureC.Value - transmissionInput.OutdoorTemperatureC.Value)) > 0.000001))
                AddProblem(result, "GroundTemperatureMismatch", boundary.ZoneId, boundary.BoundaryId,
                    "Перепад температур Г.7 не совпадает с текущим тепловым входом.");
        }

        result.Ground = groundInputs.Count > 0
            ? new Sp50GroundCalculator().CalculateAssembly(groundInputs)
            : new GroundAssemblyResult();
        foreach (var problem in result.Ground.Problems)
        {
            result.Problems.Add(new HeatingDesignProblem
            {
                Code = problem.Code,
                ZoneId = problem.ZoneId,
                BoundaryId = problem.BoundaryId,
                Message = problem.Message,
                Source = nameof(Sp50GroundCalculator),
                Revision = HeatingDesignCalculator.CurrentSp50Revision,
            });
        }

        var groundByZone = result.Ground.Constructions.Where(item => item != null)
            .GroupBy(item => item.ZoneId ?? string.Empty, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
        var transmissionByZone = new Dictionary<string, double?>(StringComparer.Ordinal);
        foreach (var zone in result.Transmission.ZoneResults)
        {
            if (zone.Status == HeatingDesignZoneStatus.Excluded)
                continue;
            double? value = zone.TransmissionW;
            if (groundByZone.TryGetValue(zone.ZoneId ?? string.Empty, out var constructions))
            {
                if (value.HasValue && constructions.All(item => item.HeatFlowW.HasValue))
                    value += constructions.Sum(item => item.HeatFlowW.Value);
                else
                    value = null;
            }
            if (result.Problems.Any(problem => problem.IsBlocking &&
                string.Equals(problem.ZoneId, zone.ZoneId, StringComparison.Ordinal)))
                value = null;
            transmissionByZone[zone.ZoneId ?? string.Empty] = value;
        }

        if (input.Air == null)
        {
            AddProblem(result, "MissingAirBalanceInput", null, null, "Не задан вход климатического и воздушного расчёта.");
        }
        else
        {
            var airInput = Clone(input.Air);
            airInput.Zones = airInput.Zones ?? new List<AirZoneInput>();
            if (!string.Equals(airInput.GeometryRevision, result.GeometryRevision, StringComparison.Ordinal))
                AddProblem(result, "GeometryRevisionMismatch", null, null,
                    "Ревизия геометрии воздушного расчёта не совпадает с версионированным входом.");
            var thermalZones = transmissionInput.Zones.Where(zone => zone != null)
                .GroupBy(zone => zone.ZoneId ?? string.Empty, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
            var airZoneIds = new HashSet<string>(airInput.Zones.Where(zone => zone != null)
                .Select(zone => zone.ZoneId ?? string.Empty), StringComparer.Ordinal);
            foreach (var airZone in airInput.Zones.Where(zone => zone != null))
            {
                if (!thermalZones.ContainsKey(airZone.ZoneId ?? string.Empty))
                {
                    AddProblem(result, "UnknownAirZone", airZone.ZoneId, null,
                        "Воздушный вход ссылается на зону вне теплового снимка.");
                    continue;
                }
                var thermalZone = thermalZones[airZone.ZoneId ?? string.Empty];
                if ((thermalZone.Status == ThermalZoneStatus.Excluded) != (airZone.Status == AirZoneStatus.Excluded))
                    AddProblem(result, "AirZoneStatusMismatch", airZone.ZoneId, null, "Режим исключения зоны отличается в тепловом и воздушном входах.");
                if (airZone.TemperatureC.HasValue && thermalZone.TemperatureC.HasValue
                    && Math.Abs(airZone.TemperatureC.Value - thermalZone.TemperatureC.Value) > 0.000001)
                    AddProblem(result, "AirTemperatureMismatch", airZone.ZoneId, null,
                        "Температура зоны в воздушном и тепловом входах различается.");
                airZone.TransmissionW = transmissionByZone.TryGetValue(airZone.ZoneId ?? string.Empty, out var value)
                    ? value : null;
            }
            foreach (var zone in transmissionInput.Zones.Where(zone => zone != null
                         && zone.Status != ThermalZoneStatus.Excluded && !airZoneIds.Contains(zone.ZoneId ?? string.Empty)))
                AddProblem(result, "MissingAirZone", zone.ZoneId, null, "Для тепловой зоны не передан воздушный режим.");

            result.Air = new Sp60AirBalanceCalculator().Calculate(airInput);
            if (result.Air.Climate?.OutdoorTemperatureC.HasValue == true && transmissionInput.OutdoorTemperatureC.HasValue
                && Math.Abs(result.Air.Climate.OutdoorTemperatureC.Value - transmissionInput.OutdoorTemperatureC.Value) > 0.000001)
                AddProblem(result, "AirClimateMismatch", null, null,
                    "Расчётные наружные температуры воздушного и теплового входов различаются.");
            foreach (var problem in result.Air.Problems)
            {
                result.Problems.Add(new HeatingDesignProblem
                {
                    Code = problem.Code,
                    ZoneId = problem.ZoneId,
                    BoundaryId = problem.ComponentId,
                    Message = problem.Message,
                    Source = nameof(Sp60AirBalanceCalculator),
                    Revision = result.Air.Sp60Revision,
                    IsBlocking = problem.Severity == AirProblemSeverity.Error,
                });
            }
        }

        PopulateZones(result, transmissionInput.Zones, groundByZone, transmissionByZone);
        PopulateBoundaries(result, groundInputs);
        result.InputRevision = CreateRevision(result.Transmission.InputRevision, groundInputs, result.Air?.InputRevision);
        return Complete(result);
    }

    public static HeatLossResult ToLegacyResult(HeatLossIntegratedResult integrated)
    {
        if (integrated == null)
            return new HeatLossResult();
        var zones = integrated.Zones.Where(zone => zone.Status != HeatingDesignZoneStatus.Excluded)
            .GroupBy(zone => zone.ZoneId ?? string.Empty, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToList();
        var losses = zones.Where(zone => zone.LocalHeatingW.HasValue)
            .ToDictionary(zone => zone.ZoneId, zone => zone.LocalHeatingW.Value, StringComparer.Ordinal);
        return new HeatLossResult
        {
            HasCalculation = integrated.IsVerified,
            LossesBySpace = losses,
            LossesByRoom = losses.GroupBy(pair => zones.First(zone => zone.ZoneId == pair.Key).Number ?? string.Empty, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Sum(pair => pair.Value), StringComparer.Ordinal),
            TransmissionBySpace = Values(zones, zone => zone.TransmissionW),
            VentilationBySpace = Values(zones, zone => zone.VentilationW),
            InfiltrationBySpace = Values(zones, zone => zone.InfiltrationW),
            BoundaryFlows = integrated.Boundaries.Select(boundary => new BoundaryHeatFlow
            {
                BoundaryId = boundary.BoundaryId,
                ZoneId = boundary.ZoneId,
                AdjacentZoneId = boundary.AdjacentZoneId,
                TemperatureDifferenceK = boundary.TemperatureDifferenceK,
                HeatFlowW = boundary.HeatFlowW,
                Formula = boundary.Formula,
            }).ToList(),
            Errors = integrated.Problems.Where(problem => problem.IsBlocking).Select(problem => new HeatLossValidationError
            {
                Code = problem.Code,
                ZoneId = problem.ZoneId,
                BoundaryId = problem.BoundaryId,
                Message = problem.Message,
            }).ToList(),
        };
    }

    private static void PopulateZones(
        HeatLossIntegratedResult result,
        IEnumerable<ThermalZone> thermalZones,
        IReadOnlyDictionary<string, List<GroundConstructionResult>> groundByZone,
        IReadOnlyDictionary<string, double?> transmissionByZone)
    {
        var airByZone = (result.Air?.Zones ?? new List<AirZoneResult>()).Where(zone => zone != null)
            .GroupBy(zone => zone.ZoneId ?? string.Empty, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        foreach (var thermal in thermalZones.Where(zone => zone != null))
        {
            airByZone.TryGetValue(thermal.ZoneId ?? string.Empty, out var air);
            transmissionByZone.TryGetValue(thermal.ZoneId ?? string.Empty, out var transmission);
            groundByZone.TryGetValue(thermal.ZoneId ?? string.Empty, out var ground);
            var groundW = ground == null || ground.Count == 0 || ground.Any(item => !item.HeatFlowW.HasValue)
                ? (double?)null : ground.Sum(item => item.HeatFlowW.Value);
            var hasProblem = result.Problems.Any(problem => problem.IsBlocking
                && string.Equals(problem.ZoneId, thermal.ZoneId, StringComparison.Ordinal));
            result.Zones.Add(new HeatLossIntegratedZoneResult
            {
                ZoneId = thermal.ZoneId,
                Number = thermal.Number,
                Status = thermal.Status == ThermalZoneStatus.Excluded ? HeatingDesignZoneStatus.Excluded
                    : thermal.Status == ThermalZoneStatus.RequiresReview ? HeatingDesignZoneStatus.RequiresReview
                    : hasProblem || air == null || air.Status == AirCalculationStatus.Blocked || !air.TotalDesignLoadW.HasValue
                        ? HeatingDesignZoneStatus.Blocked : HeatingDesignZoneStatus.Verified,
                TransmissionW = transmission,
                GroundW = groundW,
                VentilationW = air?.VentilationW,
                InfiltrationW = air?.InfiltrationW,
                MaterialsW = air?.MaterialsW,
                GainsW = air?.RegularGainsW,
                LocalHeatingW = air?.LocalHeatingW,
                VentilationSystemW = air?.VentilationSystemW,
                TotalDesignLoadW = air?.TotalDesignLoadW,
            });
        }
    }

    private static void PopulateBoundaries(HeatLossIntegratedResult result, IEnumerable<GroundConstructionInput> groundInputs)
    {
        result.Boundaries.AddRange(result.Transmission.Boundaries.Where(boundary => boundary.Environment != BoundaryEnvironment.Ground));
        var kinds = (groundInputs ?? new List<GroundConstructionInput>()).Where(item => item != null)
            .GroupBy(item => item.BoundaryId ?? string.Empty, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Kind, StringComparer.Ordinal);
        foreach (var ground in result.Ground.Constructions)
        {
            kinds.TryGetValue(ground.BoundaryId ?? string.Empty, out var kind);
            result.Boundaries.Add(new HeatingDesignBoundaryResult
            {
                BoundaryId = ground.BoundaryId,
                ZoneId = ground.ZoneId,
                Environment = BoundaryEnvironment.Ground,
                AreaM2 = ground.AreaM2,
                ResistanceM2KW = ground.ReducedResistanceM2KW,
                HeatFlowW = ground.HeatFlowW,
                Formula = ground.Formula,
                SourceElementId = ground.BoundaryId,
                ThermalSource = ground.SoilSource,
                ThermalRevision = ground.SoilRevision,
                IsVerified = ground.IsVerified,
            });
        }
    }

    private static IReadOnlyDictionary<string, double> Values(
        IEnumerable<HeatLossIntegratedZoneResult> zones,
        Func<HeatLossIntegratedZoneResult, double?> selector)
    {
        return zones.Select(zone => new { zone.ZoneId, Value = selector(zone) })
            .Where(item => item.Value.HasValue)
            .ToDictionary(item => item.ZoneId, item => item.Value.Value, StringComparer.Ordinal);
    }

    private static string FindZone(HeatingDesignInput input, string boundaryId)
    {
        return input.Boundaries.FirstOrDefault(boundary => boundary != null && boundary.BoundaryId == boundaryId)?.ZoneId;
    }

    private static HeatLossIntegratedResult Complete(HeatLossIntegratedResult result)
    {
        result.IsVerified = result.Transmission?.IsVerified == true
                            && result.Air?.IsVerified == true
                            && (result.Ground == null || result.Ground.Constructions.Count == 0 || result.Ground.IsVerified)
                            && !result.Problems.Any(problem => problem.IsBlocking);
        return result;
    }

    private static string CreateRevision(string transmissionRevision, IEnumerable<GroundConstructionInput> ground, string airRevision)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { Transmission = transmissionRevision, Ground = ground, Air = airRevision });
        using (var sha = SHA256.Create())
            return "sha256:" + string.Concat(sha.ComputeHash(bytes).Select(item => item.ToString("x2")));
    }

    private static T Clone<T>(T value)
    {
        return value == null ? default(T) : JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value));
    }

    private static void AddProblem(
        HeatLossIntegratedResult result,
        string code,
        string zoneId,
        string boundaryId,
        string message)
    {
        result.Problems.Add(new HeatingDesignProblem
        {
            Code = code,
            ZoneId = zoneId,
            BoundaryId = boundaryId,
            Message = message,
            Source = nameof(HeatLossIntegratedCalculator),
            Revision = "integrated-v1",
        });
    }
}
