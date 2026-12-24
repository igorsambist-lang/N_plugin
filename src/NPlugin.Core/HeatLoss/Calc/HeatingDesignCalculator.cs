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
        var result = new HeatingDesignResult();
        if (input == null)
        {
            result.Errors.Add(FormatError("MissingInput", null, null, "Не задан вход расчёта."));
            return result;
        }

        result.InputContractVersion = input.ContractVersion;
        try
        {
            result.InputRevision = CreateInputRevision(input);
        }
        catch (Exception ex)
        {
            result.Errors.Add(FormatError("InputRevisionFailed", null, null, ex.Message));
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
            CopyErrors(errors, result);
            return result;
        }

        var resolvedBoundaries = ResolveProperties(input.Properties, zones, boundaries, errors);
        if (errors.Count > 0)
        {
            CopyErrors(errors, result);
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
        });

        result.IsVerified = calculated.IsVerified;
        result.TransmissionByZoneW = calculated.TransmissionBySpace.ToDictionary(
            pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        CopyErrors(calculated.Errors, result);
        return result;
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
        List<HeatLossValidationError> errors)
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
            if (boundary.Environment == BoundaryEnvironment.SameZone || excludedZones.Contains(boundary.ZoneId ?? ""))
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

    private static void CopyErrors(IEnumerable<HeatLossValidationError> errors, HeatingDesignResult result)
    {
        foreach (var error in errors)
            result.Errors.Add(FormatError(error.Code, error.ZoneId, error.BoundaryId, error.Message));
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

    private static string FormatError(string code, string zoneId, string boundaryId, string message)
    {
        return code + "|" + (zoneId ?? "") + "|" + (boundaryId ?? "") + "|" + message;
    }
}
