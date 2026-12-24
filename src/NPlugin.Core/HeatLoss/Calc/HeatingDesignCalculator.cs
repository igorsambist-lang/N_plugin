using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Rules;

namespace NPlugin.Core.HeatLoss.Calc;

public sealed class HeatingDesignCalculator
{
    public const string CurrentNormativeProfile = "SP60.13330.2020+SP50.13330.2024+SP131.13330.2025";
    public const string CurrentSp60Revision = "СП 60.13330.2020, изменения №1–6";
    public const string CurrentSp50Revision = "СП 50.13330.2024";

    private static readonly JsonSerializerOptions RevisionJsonOptions = new JsonSerializerOptions
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    public HeatingDesignResult Calculate(HeatingDesignInput input)
    {
        var result = new HeatingDesignResult
        {
            NormativeProfile = CurrentNormativeProfile,
            Sp60Revision = CurrentSp60Revision,
            Sp50Revision = CurrentSp50Revision,
        };
        if (input == null)
        {
            AddResultError(result, "MissingInput", null, null, "Не задан вход расчёта.");
            return result;
        }

        result.InputContractVersion = input.ContractVersion;
        result.GeometryRevision = input.GeometryRevision;
        try
        {
            result.InputRevision = CreateInputRevision(input);
        }
        catch (Exception ex)
        {
            AddResultError(result, "InputRevisionFailed", null, null, ex.Message);
            return result;
        }

        var errors = new List<HeatLossValidationError>();
        if (input.ContractVersion != HeatingDesignInput.CurrentContractVersion)
        {
            AddError(errors, null, null, "UnsupportedContractVersion",
                "Поддерживается только версия контракта " + HeatingDesignInput.CurrentContractVersion + ".");
        }
        if (!string.Equals(input.NormativeProfile, CurrentNormativeProfile, StringComparison.Ordinal))
        {
            AddError(errors, null, null, "UnsupportedNormativeProfile",
                "Текущий расчёт требует явно выбранный профиль " + CurrentNormativeProfile + ".");
        }
        if (string.IsNullOrWhiteSpace(input.ClimateSource))
            AddError(errors, null, null, "MissingClimateSource", "Не задан источник расчётного климата.");
        if (string.IsNullOrWhiteSpace(input.ClimateRevision))
            AddError(errors, null, null, "MissingClimateRevision", "Не задана ревизия расчётного климата.");

        var zones = input.Zones?.ToList() ?? new List<ThermalZone>();
        var boundaries = input.Boundaries?.ToList() ?? new List<ThermalBoundary>();
        if (zones.Any(zone => zone == null))
            AddError(errors, null, null, "MissingZone", "Список зон содержит пустую запись.");
        if (boundaries.Any(boundary => boundary == null))
            AddError(errors, null, null, "MissingBoundary", "Список границ содержит пустую запись.");
        if (zones.Count == 0)
            AddError(errors, null, null, "MissingCalculationZones", "Не переданы зоны для расчёта.");
        foreach (var zone in zones.Where(zone => zone != null && zone.Status == ThermalZoneStatus.Ready))
        {
            if (!boundaries.Any(boundary => boundary != null && boundary.ZoneId == zone.ZoneId))
            {
                AddError(errors, zone.ZoneId, null, "MissingZoneBoundaries",
                    "Для готовой зоны не переданы физические границы; нулевые потери не подтверждены.");
            }
        }
        if (errors.Count > 0)
        {
            CopyErrors(errors, result, zones);
            return result;
        }

        var resolvedBoundaries = ResolveProperties(input.Properties, zones, boundaries, errors, input.ExternalGroundCalculation);
        if (errors.Count > 0)
        {
            CopyErrors(errors, result, zones);
            return result;
        }

        var calculated = new Sp50HeatLossCalculator
        {
            TOut = input.OutdoorTemperatureC,
            InternalDeltaThresholdK = TemperatureDeltaClassifier.DefaultThreshold,
        }.Calculate(new HeatLossInput
        {
            Zones = zones,
            Boundaries = resolvedBoundaries,
            ExternalGroundCalculation = input.ExternalGroundCalculation,
        });

        result.IsVerified = calculated.IsVerified;
        result.TransmissionByZoneW = calculated.TransmissionBySpace.ToDictionary(
            pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        CopyErrors(calculated.Errors, result, zones);
        PopulateBoundaries(result, resolvedBoundaries, calculated, input.Properties);
        return result;
    }

    private static void PopulateZones(HeatingDesignResult result, IEnumerable<ThermalZone> zones)
    {
        result.ZoneResults.Clear();
        foreach (var zone in zones ?? Enumerable.Empty<ThermalZone>())
        {
            if (zone == null)
                continue;
            double transmission;
            var hasTransmission = result.TransmissionByZoneW.TryGetValue(zone.ZoneId ?? string.Empty, out transmission);
            var hasProblem = result.Problems.Any(problem => problem.IsBlocking
                && string.Equals(problem.ZoneId, zone.ZoneId, StringComparison.Ordinal));
            result.ZoneResults.Add(new HeatingDesignZoneResult
            {
                ZoneId = zone.ZoneId,
                Number = zone.Number,
                Status = zone.Status == ThermalZoneStatus.Excluded ? HeatingDesignZoneStatus.Excluded
                    : zone.Status == ThermalZoneStatus.RequiresReview ? HeatingDesignZoneStatus.RequiresReview
                    : hasProblem || !hasTransmission ? HeatingDesignZoneStatus.Blocked
                    : HeatingDesignZoneStatus.Verified,
                TransmissionW = hasTransmission ? transmission : (double?)null,
            });
        }
    }

    private static void PopulateBoundaries(
        HeatingDesignResult result,
        IEnumerable<ThermalBoundary> boundaries,
        HeatLossResult calculated,
        IEnumerable<ThermalPropertySet> properties)
    {
        var propertyById = (properties ?? Enumerable.Empty<ThermalPropertySet>())
            .Where(property => property != null && !string.IsNullOrWhiteSpace(property.PropertySetId))
            .GroupBy(property => property.PropertySetId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        foreach (var boundary in boundaries ?? Enumerable.Empty<ThermalBoundary>())
        {
            var flow = calculated.BoundaryFlows.FirstOrDefault(item => item.BoundaryId == boundary.BoundaryId
                && item.ZoneId == boundary.ZoneId);
            propertyById.TryGetValue(boundary.ThermalPropertySetId ?? string.Empty, out var property);
            result.Boundaries.Add(new HeatingDesignBoundaryResult
            {
                BoundaryId = boundary.BoundaryId,
                ZoneId = boundary.ZoneId,
                AdjacentZoneId = boundary.AdjacentZoneId,
                Environment = boundary.Environment,
                AreaM2 = boundary.AreaM2,
                ResistanceM2KW = boundary.ResistanceM2KW,
                TemperatureDifferenceK = flow?.TemperatureDifferenceK,
                HeatFlowW = flow?.HeatFlowW,
                Formula = flow?.Formula,
                SourceElementId = boundary.SourceElementId,
                ThermalSource = property?.Source ?? (boundary.IsManuallyConfirmed ? boundary.ConfirmationReason : null),
                ThermalRevision = property?.Revision,
                IsVerified = flow?.HeatFlowW.HasValue == true && !result.Problems.Any(problem => problem.IsBlocking
                    && string.Equals(problem.ZoneId, boundary.ZoneId, StringComparison.Ordinal)
                    && string.Equals(problem.BoundaryId, boundary.BoundaryId, StringComparison.Ordinal)),
            });
        }
    }

    public static string CreateInputRevision(HeatingDesignInput input)
    {
        if (input == null)
            throw new ArgumentNullException(nameof(input));
        var bytes = JsonSerializer.SerializeToUtf8Bytes(input, RevisionJsonOptions);
        using (var sha = SHA256.Create())
        {
            return "sha256:" + string.Concat(sha.ComputeHash(bytes).Select(value => value.ToString("x2")));
        }
    }

    private static List<ThermalBoundary> ResolveProperties(
        IEnumerable<ThermalPropertySet> propertySets,
        List<ThermalZone> zones,
        List<ThermalBoundary> boundaries,
        List<HeatLossValidationError> errors,
        bool externalGroundCalculation)
    {
        var properties = new Dictionary<string, ThermalPropertySet>(StringComparer.Ordinal);
        foreach (var property in propertySets ?? Enumerable.Empty<ThermalPropertySet>())
        {
            if (property == null || string.IsNullOrWhiteSpace(property.PropertySetId))
            {
                AddError(errors, null, null, "MissingThermalPropertySetId", "У набора тепловых свойств отсутствует PropertySetId.");
                continue;
            }
            if (properties.ContainsKey(property.PropertySetId))
            {
                AddError(errors, null, null, "DuplicateThermalPropertySetId",
                    "PropertySetId повторяется: " + property.PropertySetId);
                continue;
            }
            properties.Add(property.PropertySetId, property);
        }

        var excludedZones = new HashSet<string>(zones
            .Where(zone => zone.Status == ThermalZoneStatus.Excluded)
            .Select(zone => zone.ZoneId), StringComparer.Ordinal);
        var resolved = new List<ThermalBoundary>();
        foreach (var source in boundaries)
        {
            var boundary = Copy(source);
            resolved.Add(boundary);
            if (boundary.Environment == BoundaryEnvironment.SameZone || excludedZones.Contains(boundary.ZoneId ?? "")
                || externalGroundCalculation && boundary.Environment == BoundaryEnvironment.Ground)
                continue;

            if (string.IsNullOrWhiteSpace(boundary.ThermalPropertySetId))
            {
                if (!boundary.IsManuallyConfirmed || string.IsNullOrWhiteSpace(boundary.ConfirmationReason))
                {
                    AddError(errors, boundary.ZoneId, boundary.BoundaryId, "UnconfirmedThermalProperty",
                        "Тепловые свойства границы не подтверждены и не имеют источника.");
                }
                continue;
            }

            ThermalPropertySet property;
            if (!properties.TryGetValue(boundary.ThermalPropertySetId, out property))
            {
                AddError(errors, boundary.ZoneId, boundary.BoundaryId, "MissingThermalPropertySet",
                    "Не найден набор тепловых свойств " + boundary.ThermalPropertySetId + ".");
                continue;
            }
            if (!property.IsConfirmed || string.IsNullOrWhiteSpace(property.ConstructionTypeKey)
                || string.IsNullOrWhiteSpace(property.Source) || string.IsNullOrWhiteSpace(property.Revision))
            {
                AddError(errors, boundary.ZoneId, boundary.BoundaryId, "UnconfirmedThermalProperty",
                    "Набор тепловых свойств должен быть подтверждён и содержать тип, источник и ревизию.");
                continue;
            }
            if (boundary.CalculationMethod != ThermalCalculationMethod.ReducedResistance)
            {
                AddError(errors, boundary.ZoneId, boundary.BoundaryId, "InvalidThermalPropertyMethod",
                    "ThermalPropertySet задаёт Rпр и не сочетается с элементным методом U·A+ψ·L+χ·N.");
                continue;
            }
            if (boundary.ResistanceM2KW.HasValue && property.ResistanceM2KW.HasValue
                && boundary.ResistanceM2KW.Value != property.ResistanceM2KW.Value)
            {
                AddError(errors, boundary.ZoneId, boundary.BoundaryId, "ConflictingThermalProperty",
                    "Rпр границы не совпадает с выбранным ThermalPropertySet.");
                continue;
            }
            boundary.ResistanceM2KW = property.ResistanceM2KW;
        }
        return resolved;
    }

    private static ThermalBoundary Copy(ThermalBoundary source)
    {
        return new ThermalBoundary
        {
            ContractVersion = source.ContractVersion,
            BoundaryId = source.BoundaryId,
            ZoneId = source.ZoneId,
            AdjacentZoneId = source.AdjacentZoneId,
            Environment = source.Environment,
            AdjacentRegime = source.AdjacentRegime,
            AdjacentTemperatureC = source.AdjacentTemperatureC,
            ConstructionTypeCode = source.ConstructionTypeCode,
            ThermalPropertySetId = source.ThermalPropertySetId,
            ResistanceM2KW = source.ResistanceM2KW,
            AreaM2 = source.AreaM2,
            CalculationMethod = source.CalculationMethod,
            LinearPsiWPerMK = source.LinearPsiWPerMK,
            LinearLengthM = source.LinearLengthM,
            PointChiWPerK = source.PointChiWPerK,
            PointCount = source.PointCount,
            AzimuthDegrees = source.AzimuthDegrees,
            SourceElementId = source.SourceElementId,
            LinkInstanceId = source.LinkInstanceId,
            PhaseId = source.PhaseId,
            IsManuallyConfirmed = source.IsManuallyConfirmed,
            ConfirmationReason = source.ConfirmationReason,
        };
    }

    private static void CopyErrors(
        IEnumerable<HeatLossValidationError> errors,
        HeatingDesignResult result,
        IEnumerable<ThermalZone> zones)
    {
        foreach (var error in errors)
        {
            result.Errors.Add(FormatError(error.Code, error.ZoneId, error.BoundaryId, error.Message));
            result.Problems.Add(new HeatingDesignProblem
            {
                Code = error.Code,
                ZoneId = error.ZoneId,
                BoundaryId = error.BoundaryId,
                Message = error.Message,
                Source = "Sp50HeatLossCalculator",
                Revision = CurrentSp50Revision,
            });
        }
        PopulateZones(result, zones);
    }

    private static void AddError(List<HeatLossValidationError> errors, string zoneId, string boundaryId,
        string code, string message)
    {
        errors.Add(new HeatLossValidationError
        {
            ZoneId = zoneId,
            BoundaryId = boundaryId,
            Code = code,
            Message = message,
        });
    }

    private static void AddResultError(HeatingDesignResult result, string code, string zoneId, string boundaryId, string message)
    {
        result.Errors.Add(FormatError(code, zoneId, boundaryId, message));
        result.Problems.Add(new HeatingDesignProblem
        {
            Code = code,
            ZoneId = zoneId,
            BoundaryId = boundaryId,
            Message = message,
            Source = nameof(HeatingDesignCalculator),
            Revision = CurrentSp50Revision,
        });
    }

    private static string FormatError(string code, string zoneId, string boundaryId, string message)
    {
        return code + "|" + (zoneId ?? "") + "|" + (boundaryId ?? "") + "|" + message;
    }
}
