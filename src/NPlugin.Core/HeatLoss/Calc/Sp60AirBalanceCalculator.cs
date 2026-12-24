using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Rules;
using HlInfiltration = NPlugin.Core.Calc.Infiltration;

namespace NPlugin.Core.HeatLoss.Calc;

public sealed class Sp60AirBalanceCalculator
{
    public const string CurrentNormativeProfile = "SP60.13330.2020+SP131.13330.2025";
    public const string CurrentSp60Revision = "СП 60.13330.2020, изменения №1–6";

    private static readonly JsonSerializerOptions RevisionJsonOptions = new JsonSerializerOptions
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    private readonly ClimateProfileResolver _climateResolver;

    public Sp60AirBalanceCalculator()
        : this(new ClimateProfileResolver())
    {
    }

    public Sp60AirBalanceCalculator(ClimateProfileResolver climateResolver)
    {
        _climateResolver = climateResolver ?? throw new ArgumentNullException(nameof(climateResolver));
    }

    public AirBalanceResult Calculate(AirBalanceInput input)
    {
        var result = new AirBalanceResult();
        if (input == null)
        {
            AddError(result, "MissingInput", null, null, "Не задан вход воздушного баланса.");
            return result;
        }

        result.InputContractVersion = input.ContractVersion;
        result.GeometryRevision = input.GeometryRevision;
        result.NormativeProfile = input.NormativeProfile;
        result.Sp60Revision = input.Sp60Revision;
        try
        {
            result.InputRevision = CreateInputRevision(input);
        }
        catch (Exception ex)
        {
            AddError(result, "InputRevisionFailed", null, null, ex.Message);
            return result;
        }

        if (input.ContractVersion != AirBalanceInput.CurrentContractVersion)
            AddError(result, "UnsupportedContractVersion", null, null,
                "Поддерживается только версия контракта " + AirBalanceInput.CurrentContractVersion + ".");
        if (!string.Equals(input.NormativeProfile, CurrentNormativeProfile, StringComparison.Ordinal))
            AddError(result, "UnsupportedNormativeProfile", null, null,
                "Требуется профиль " + CurrentNormativeProfile + ".");
        if (!string.Equals(input.Sp60Revision, CurrentSp60Revision, StringComparison.Ordinal))
            AddError(result, "UnsupportedSp60Revision", null, null,
                "Требуется редакция " + CurrentSp60Revision + ".");
        if (string.IsNullOrWhiteSpace(input.GeometryRevision))
            AddError(result, "MissingGeometryRevision", null, null,
                "Воздушный расчёт должен ссылаться на ревизию сохранённой геометрии.");

        result.Climate = _climateResolver.Resolve(input.Climate, result.Problems);
        var properties = ValidateAirProperties(input.AirProperties, result);
        var templates = BuildTemplateIndex(input.TemperatureTemplates, result);
        var zones = input.Zones ?? new List<AirZoneInput>();
        if (zones.Count == 0)
            AddError(result, "MissingCalculationZones", null, null, "Не переданы зоны для расчёта.");
        ValidateZoneIds(zones, result);
        if (result.Problems.Any(problem => problem.Severity == AirProblemSeverity.Error))
            return result;

        var flowIds = new HashSet<string>(StringComparer.Ordinal);
        var pathIds = new HashSet<string>(StringComparer.Ordinal);
        var componentIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var zone in zones)
        {
            result.Zones.Add(CalculateZone(zone, templates, result.Climate, properties,
                flowIds, pathIds, componentIds, result));
        }

        result.IsVerified = !result.Problems.Any(problem => problem.Severity == AirProblemSeverity.Error);
        if (result.IsVerified)
            Aggregate(result, zones);
        else
            BlockInvalidZones(result);
        return result;
    }

    public static string CreateInputRevision(AirBalanceInput input)
    {
        if (input == null) throw new ArgumentNullException(nameof(input));
        var bytes = JsonSerializer.SerializeToUtf8Bytes(input, RevisionJsonOptions);
        using (var sha = SHA256.Create())
        {
            return "sha256:" + string.Concat(sha.ComputeHash(bytes).Select(value => value.ToString("x2")));
        }
    }

    private static AirPropertiesInput ValidateAirProperties(AirPropertiesInput properties, AirBalanceResult result)
    {
        if (properties == null)
        {
            AddError(result, "MissingAirProperties", null, null, "Не заданы плотность и теплоёмкость воздуха.");
            return null;
        }
        ValidateConfirmation(properties, null, "AirProperties", result);
        if (!IsPositive(properties.DensityKgPerM3))
            AddError(result, "InvalidAirDensity", null, "AirProperties", "Плотность воздуха должна быть конечной и больше нуля.");
        if (!IsPositive(properties.HeatCapacityKJPerKgK))
            AddError(result, "InvalidAirHeatCapacity", null, "AirProperties", "Теплоёмкость воздуха должна быть конечной и больше нуля.");
        return properties;
    }

    private static Dictionary<string, TemperatureTemplateInput> BuildTemplateIndex(
        IEnumerable<TemperatureTemplateInput> source,
        AirBalanceResult result)
    {
        var templates = new Dictionary<string, TemperatureTemplateInput>(StringComparer.Ordinal);
        foreach (var template in source ?? Enumerable.Empty<TemperatureTemplateInput>())
        {
            if (template == null)
            {
                AddError(result, "MissingTemperatureTemplate", null, null, "Список температурных шаблонов содержит пустую запись.");
                continue;
            }
            if (string.IsNullOrWhiteSpace(template.TemplateId))
            {
                AddError(result, "MissingTemperatureTemplateId", null, null, "У температурного шаблона отсутствует TemplateId.");
                continue;
            }
            if (templates.ContainsKey(template.TemplateId))
            {
                AddError(result, "DuplicateTemperatureTemplateId", null, template.TemplateId,
                    "TemplateId повторяется: " + template.TemplateId);
                continue;
            }
            templates.Add(template.TemplateId, template);
            ValidateConfirmation(template, null, template.TemplateId, result);
            if (string.IsNullOrWhiteSpace(template.PurposeKey))
                AddError(result, "MissingTemplatePurpose", null, template.TemplateId, "У шаблона не задано назначение помещения.");
            if (template.Scenario != ClimateScenario.DesignHeating
                && template.Scenario != ClimateScenario.AverageHeatingPeriod)
                AddError(result, "UnknownTemplateScenario", null, template.TemplateId, "У шаблона не задан сценарий применения.");
            if (!IsFinite(template.TemperatureC))
                AddError(result, "InvalidTemplateTemperature", null, template.TemplateId, "Температура шаблона должна быть конечной.");
        }
        return templates;
    }

    private static void ValidateZoneIds(IEnumerable<AirZoneInput> zones, AirBalanceResult result)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var zone in zones)
        {
            if (zone == null)
            {
                AddError(result, "MissingZone", null, null, "Список зон содержит пустую запись.");
                continue;
            }
            if (string.IsNullOrWhiteSpace(zone.ZoneId))
            {
                AddError(result, "MissingZoneId", null, null, "У зоны отсутствует устойчивый ZoneId.");
                continue;
            }
            if (!ids.Add(zone.ZoneId))
                AddError(result, "DuplicateZoneId", zone.ZoneId, null, "ZoneId повторяется: " + zone.ZoneId);
        }
    }

    private static AirZoneResult CalculateZone(
        AirZoneInput zone,
        IReadOnlyDictionary<string, TemperatureTemplateInput> templates,
        ResolvedClimateProfile climate,
        AirPropertiesInput properties,
        ISet<string> flowIds,
        ISet<string> pathIds,
        ISet<string> componentIds,
        AirBalanceResult result)
    {
        var zoneResult = new AirZoneResult
        {
            ZoneId = zone.ZoneId,
            Status = AirCalculationStatus.NotCalculated,
            TransmissionW = zone.TransmissionW,
        };
        if (zone.Status == AirZoneStatus.Excluded)
        {
            zoneResult.Status = AirCalculationStatus.Excluded;
            zoneResult.VentilationStatus = AirCalculationStatus.Excluded;
            zoneResult.InfiltrationStatus = AirCalculationStatus.Excluded;
            zoneResult.MaterialsStatus = AirCalculationStatus.Excluded;
            zoneResult.RegularGainsStatus = AirCalculationStatus.Excluded;
            return zoneResult;
        }
        if (zone.Status != AirZoneStatus.Ready)
        {
            AddError(result, "ZoneRequiresReview", zone.ZoneId, null, "Воздушный режим зоны не подтверждён.");
            zoneResult.Status = AirCalculationStatus.Blocked;
            return zoneResult;
        }
        if (!IsFinite(zone.TransmissionW))
            AddError(result, "MissingTransmission", zone.ZoneId, null, "Передайте рассчитанную трансмиссию в Вт; физический ноль задаётся значением 0.");
        if (string.IsNullOrWhiteSpace(zone.HeatingSystemId))
            AddError(result, "MissingHeatingSystem", zone.ZoneId, null, "Не задана система местного отопления зоны.");
        zoneResult.TemperatureC = ResolveTemperature(zone, templates, climate.Scenario, result);

        var flows = zone.Flows ?? new List<AirFlowInput>();
        var flowById = new Dictionary<string, AirFlowInput>(StringComparer.Ordinal);
        foreach (var flow in flows)
        {
            if (flow == null)
            {
                AddError(result, "MissingAirFlow", zone.ZoneId, null, "Список воздушных потоков содержит пустую запись.");
                continue;
            }
            if (string.IsNullOrWhiteSpace(flow.FlowId))
            {
                AddError(result, "MissingAirFlowId", zone.ZoneId, null, "У воздушного потока отсутствует FlowId.");
                continue;
            }
            if (!flowIds.Add(flow.FlowId) || flowById.ContainsKey(flow.FlowId))
            {
                AddError(result, "DuplicateAirFlowId", zone.ZoneId, flow.FlowId, "FlowId повторяется: " + flow.FlowId);
                continue;
            }
            flowById.Add(flow.FlowId, flow);
            var flowResult = CalculateFlow(flow, zone.ZoneId, zoneResult.TemperatureC,
                climate.OutdoorTemperatureC.Value, properties, result);
            zoneResult.Flows.Add(flowResult);
        }

        if (!zone.IsVentilationApplicable)
        {
            if (string.IsNullOrWhiteSpace(zone.VentilationNotApplicableReason))
                AddError(result, "MissingVentilationNotApplicableReason", zone.ZoneId, null,
                    "Для неприменимой вентиляции требуется основание.");
            if (flows.Count > 0)
                AddError(result, "ConflictingVentilationApplicability", zone.ZoneId, null,
                    "Вентиляция отмечена неприменимой, но переданы воздушные потоки.");
            zoneResult.VentilationStatus = AirCalculationStatus.NotApplicable;
            zoneResult.VentilationReason = zone.VentilationNotApplicableReason;
        }
        else
        {
            if (flows.Count == 0)
                AddError(result, "MissingAirFlows", zone.ZoneId, null,
                    "Вентиляция применима, но расходы и режимы воздушных потоков не переданы.");
            var outdoorFlows = zoneResult.Flows.Where(flow => flow.VentilationHeatW.HasValue).ToList();
            zoneResult.VentilationW = outdoorFlows.Sum(flow => flow.VentilationHeatW.Value);
            zoneResult.LocalVentilationW = outdoorFlows.Sum(flow => flow.LocalHeatingW ?? 0.0);
            zoneResult.VentilationSystemW = outdoorFlows.Sum(flow => flow.SystemHeatingW ?? 0.0);
            zoneResult.VentilationStatus = zoneResult.VentilationW.Value == 0.0
                ? AirCalculationStatus.Zero : AirCalculationStatus.Calculated;
        }

        CalculateInfiltration(zone, zoneResult, flowById, climate, properties, pathIds, result);
        CalculateHeatComponents(zone, zoneResult, componentIds, result);

        var hasZoneError = result.Problems.Any(problem => problem.Severity == AirProblemSeverity.Error
            && string.Equals(problem.ZoneId, zone.ZoneId, StringComparison.Ordinal));
        if (hasZoneError)
        {
            BlockZone(zoneResult);
            return zoneResult;
        }

        var localVentilation = zoneResult.LocalVentilationW ?? 0.0;
        var infiltration = zoneResult.InfiltrationW ?? 0.0;
        var materials = zoneResult.MaterialsW ?? 0.0;
        var gains = zoneResult.RegularGainsW ?? 0.0;
        var ventilationSystem = zoneResult.VentilationSystemW ?? 0.0;
        zoneResult.LocalHeatingW = zone.TransmissionW.Value + localVentilation + infiltration + materials - gains;
        zoneResult.VentilationSystemW = ventilationSystem;
        zoneResult.TotalDesignLoadW = zoneResult.LocalHeatingW.Value + ventilationSystem;
        zoneResult.Status = AirCalculationStatus.Calculated;
        return zoneResult;
    }

    private static double? ResolveTemperature(
        AirZoneInput zone,
        IReadOnlyDictionary<string, TemperatureTemplateInput> templates,
        ClimateScenario climateScenario,
        AirBalanceResult result)
    {
        var hasManual = zone.TemperatureC.HasValue;
        var hasTemplate = !string.IsNullOrWhiteSpace(zone.TemperatureTemplateId);
        if (hasManual == hasTemplate)
        {
            AddError(result, "ConflictingTemperatureSource", zone.ZoneId, null,
                "Задайте либо один подтверждённый шаблон, либо одну ручную температуру с источником и причиной.");
            return null;
        }
        if (hasManual)
        {
            if (!IsFinite(zone.TemperatureC))
                AddError(result, "InvalidZoneTemperature", zone.ZoneId, null, "Температура зоны должна быть конечной.");
            if (!zone.IsTemperatureConfirmed || string.IsNullOrWhiteSpace(zone.TemperatureSource)
                || string.IsNullOrWhiteSpace(zone.TemperatureRevision) || string.IsNullOrWhiteSpace(zone.TemperatureReason))
                AddError(result, "UnconfirmedZoneTemperature", zone.ZoneId, null,
                    "Ручная температура требует подтверждения, источника, редакции и причины.");
            return zone.TemperatureC;
        }

        TemperatureTemplateInput template;
        if (!templates.TryGetValue(zone.TemperatureTemplateId, out template))
        {
            AddError(result, "MissingTemperatureTemplate", zone.ZoneId, zone.TemperatureTemplateId,
                "Температурный шаблон не найден.");
            return null;
        }
        if (!string.Equals(zone.PurposeKey, template.PurposeKey, StringComparison.Ordinal))
        {
            AddError(result, "TemperaturePurposeMismatch", zone.ZoneId, template.TemplateId,
                "Назначение зоны не совпадает с назначением температурного шаблона.");
            return null;
        }
        if (template.Scenario != climateScenario)
        {
            AddError(result, "TemperatureScenarioMismatch", zone.ZoneId, template.TemplateId,
                "Сценарий температурного шаблона не совпадает со сценарием климата.");
            return null;
        }
        return template.TemperatureC;
    }

    private static AirFlowResult CalculateFlow(
        AirFlowInput flow,
        string zoneId,
        double? indoorTemperature,
        double outdoorTemperature,
        AirPropertiesInput properties,
        AirBalanceResult result)
    {
        var flowResult = new AirFlowResult
        {
            FlowId = flow.FlowId,
            Kind = flow.Kind,
            Status = AirCalculationStatus.NotCalculated,
            VolumeFlowM3PerHour = flow.VolumeFlowM3PerHour,
            SystemId = flow.SystemId,
        };
        ValidateConfirmation(flow, zoneId, flow.FlowId, result);
        if (flow.Kind == AirFlowKind.Unknown)
            AddError(result, "UnknownAirFlowKind", zoneId, flow.FlowId, "Не задан тип воздушного потока.");
        if (!IsFinite(flow.VolumeFlowM3PerHour) || flow.VolumeFlowM3PerHour.Value < 0.0)
        {
            AddError(result, "InvalidAirFlow", zoneId, flow.FlowId,
                "Расход должен быть задан в м³/ч конечным неотрицательным числом; отсутствие значения не равно нулю.");
            flowResult.Status = AirCalculationStatus.Blocked;
            return flowResult;
        }
        if (!IsOutdoorSupply(flow.Kind))
        {
            if (flow.HeatingMode == AirHeatingMode.LocalHeating || flow.HeatingMode == AirHeatingMode.SupplySystem
                || flow.SupplyTemperatureC.HasValue || !string.IsNullOrWhiteSpace(flow.SystemId))
                AddError(result, "ConflictingAirFlowHeating", zoneId, flow.FlowId,
                    "Нагрев и система допустимы только для наружного притока.");
            flowResult.Status = AirCalculationStatus.NotApplicable;
            flowResult.Reason = IsExhaust(flow.Kind)
                ? "Вытяжной поток учитывается в воздушном балансе без нагрева."
                : "Переток и рециркуляция не являются наружным притоком.";
            return flowResult;
        }
        if (indoorTemperature == null)
        {
            flowResult.Status = AirCalculationStatus.Blocked;
            return flowResult;
        }

        var localHeating = flow.Kind == AirFlowKind.NaturalOutdoorSupply;
        if (flow.Kind == AirFlowKind.MechanicalOutdoorSupply)
        {
            if (flow.HeatingMode == AirHeatingMode.LocalHeating)
                localHeating = true;
            else if (flow.HeatingMode == AirHeatingMode.SupplySystem)
                localHeating = false;
            else
            {
                AddError(result, "UnknownAirHeatingMode", zoneId, flow.FlowId,
                    "Для механического притока выберите местный нагрев или нагрев приточной системой.");
                flowResult.Status = AirCalculationStatus.Blocked;
                return flowResult;
            }
        }
        else if (flow.HeatingMode == AirHeatingMode.SupplySystem)
        {
            AddError(result, "ConflictingAirFlowHeating", zoneId, flow.FlowId,
                "Естественный приток нельзя отнести к механической приточной системе.");
        }

        var heat = 0.28 * flow.VolumeFlowM3PerHour.Value * properties.DensityKgPerM3.Value
            * properties.HeatCapacityKJPerKgK.Value;
        var ventilation = heat * (indoorTemperature.Value - outdoorTemperature);
        var system = 0.0;
        var local = ventilation;
        if (!localHeating)
        {
            if (!IsFinite(flow.SupplyTemperatureC) || string.IsNullOrWhiteSpace(flow.SystemId))
            {
                AddError(result, "MissingSupplyHeatingData", zoneId, flow.FlowId,
                    "Для нагрева приточной системой требуются температура притока и SystemId.");
                flowResult.Status = AirCalculationStatus.Blocked;
                return flowResult;
            }
            if (flow.SupplyTemperatureC.Value < outdoorTemperature
                || flow.SupplyTemperatureC.Value > indoorTemperature.Value)
            {
                AddError(result, "InvalidSupplyTemperature", zoneId, flow.FlowId,
                    "В расчётном режиме температура притока должна находиться между наружной и внутренней температурами.");
                flowResult.Status = AirCalculationStatus.Blocked;
                return flowResult;
            }
            system = heat * (flow.SupplyTemperatureC.Value - outdoorTemperature);
            local = ventilation - system;
        }
        else if (flow.SupplyTemperatureC.HasValue || !string.IsNullOrWhiteSpace(flow.SystemId))
        {
            AddError(result, "ConflictingAirFlowHeating", zoneId, flow.FlowId,
                "При местном нагреве не задаются температура приточной системы и её SystemId.");
        }
        if (!IsFinite(ventilation) || !IsFinite(system) || !IsFinite(local))
        {
            AddError(result, "NonFiniteAirHeatFlow", zoneId, flow.FlowId, "Тепловой поток наружного воздуха не является конечным числом.");
            flowResult.Status = AirCalculationStatus.Blocked;
            return flowResult;
        }

        flowResult.VentilationHeatW = ventilation;
        flowResult.LocalHeatingW = local;
        flowResult.SystemHeatingW = system;
        flowResult.Formula = localHeating
            ? "Qvent = 0,28·L·ρ·c·(Tзоны−Tнаружного)"
            : "Qvent = Qсистемы + Qместного догрева; Qсистемы = 0,28·L·ρ·c·(Tпритока−Tнаружного)";
        flowResult.Status = ventilation == 0.0 ? AirCalculationStatus.Zero : AirCalculationStatus.Calculated;
        return flowResult;
    }

    private static void CalculateInfiltration(
        AirZoneInput zone,
        AirZoneResult zoneResult,
        IReadOnlyDictionary<string, AirFlowInput> flowById,
        ResolvedClimateProfile climate,
        AirPropertiesInput properties,
        ISet<string> pathIds,
        AirBalanceResult result)
    {
        var paths = zone.InfiltrationPaths ?? new List<InfiltrationPathInput>();
        if (!zone.IsInfiltrationApplicable)
        {
            if (string.IsNullOrWhiteSpace(zone.InfiltrationNotApplicableReason))
                AddError(result, "MissingInfiltrationNotApplicableReason", zone.ZoneId, null,
                    "Для неприменимой инфильтрации требуется основание.");
            if (paths.Count > 0)
                AddError(result, "ConflictingInfiltrationApplicability", zone.ZoneId, null,
                    "Инфильтрация отмечена неприменимой, но переданы пути утечек.");
            zoneResult.InfiltrationStatus = AirCalculationStatus.NotApplicable;
            zoneResult.InfiltrationReason = zone.InfiltrationNotApplicableReason;
            return;
        }
        if (paths.Count == 0)
        {
            AddError(result, "MissingInfiltrationPaths", zone.ZoneId, null,
                "Инфильтрация применима, но пути утечек не переданы.");
            zoneResult.InfiltrationStatus = AirCalculationStatus.Blocked;
            return;
        }
        if (zone.InfiltrationBalanceMode != InfiltrationBalanceMode.Independent
            && zone.InfiltrationBalanceMode != InfiltrationBalanceMode.MakeUpAir)
            AddError(result, "UnknownInfiltrationBalance", zone.ZoneId, null,
                "Выберите независимую инфильтрацию или компенсацию вытяжки.");

        foreach (var path in paths)
        {
            if (path == null)
            {
                AddError(result, "MissingInfiltrationPath", zone.ZoneId, null, "Список путей инфильтрации содержит пустую запись.");
                continue;
            }
            if (string.IsNullOrWhiteSpace(path.PathId))
            {
                AddError(result, "MissingInfiltrationPathId", zone.ZoneId, null, "У пути инфильтрации отсутствует PathId.");
                continue;
            }
            if (!pathIds.Add(path.PathId))
            {
                AddError(result, "DuplicateInfiltrationPathId", zone.ZoneId, path.PathId,
                    "PathId повторяется: " + path.PathId);
                continue;
            }
            zoneResult.InfiltrationPaths.Add(CalculateInfiltrationPath(path, zone.ZoneId,
                zoneResult.TemperatureC, climate, properties, flowById, zoneResult.Flows, result));
        }

        if (zone.InfiltrationBalanceMode == InfiltrationBalanceMode.MakeUpAir)
            ApplyInfiltrationBalance(zone, zoneResult, result);
        zoneResult.InfiltrationW = zoneResult.InfiltrationPaths.Sum(path => path.HeatFlowW ?? 0.0);
        zoneResult.InfiltrationStatus = zoneResult.InfiltrationPaths.Any(path => path.Status == AirCalculationStatus.BalanceLimited)
            ? AirCalculationStatus.BalanceLimited
            : zoneResult.InfiltrationW.Value == 0.0 ? AirCalculationStatus.Zero : AirCalculationStatus.Calculated;
    }

    private static InfiltrationPathResult CalculateInfiltrationPath(
        InfiltrationPathInput path,
        string zoneId,
        double? indoorTemperature,
        ResolvedClimateProfile climate,
        AirPropertiesInput properties,
        IReadOnlyDictionary<string, AirFlowInput> flowById,
        IEnumerable<AirFlowResult> flowResults,
        AirBalanceResult result)
    {
        var pathResult = new InfiltrationPathResult
        {
            PathId = path.PathId,
            SharedSupplyFlowId = path.SharedSupplyFlowId,
            Status = AirCalculationStatus.NotCalculated,
        };
        ValidateConfirmation(path, zoneId, path.PathId, result);
        if (!string.IsNullOrWhiteSpace(path.SharedSupplyFlowId))
        {
            AirFlowInput shared;
            if (!flowById.TryGetValue(path.SharedSupplyFlowId, out shared) || !IsOutdoorSupply(shared.Kind))
            {
                AddError(result, "MissingSharedSupplyFlow", zoneId, path.PathId,
                    "Связанный приток не найден или не является наружным притоком.");
                pathResult.Status = AirCalculationStatus.Blocked;
                return pathResult;
            }
            var sharedResult = flowResults.FirstOrDefault(flow => flow.FlowId == path.SharedSupplyFlowId);
            if (sharedResult == null || sharedResult.Status == AirCalculationStatus.Blocked)
            {
                pathResult.Status = AirCalculationStatus.Blocked;
                return pathResult;
            }
            if (path.ManualVolumeFlowM3PerHour.HasValue || HasGeometry(path))
                AddError(result, "ConflictingSharedInfiltration", zoneId, path.PathId,
                    "Связанный путь не должен повторно задавать расход или геометрию утечки.");
            pathResult.Status = AirCalculationStatus.IncludedInVentilation;
            pathResult.VolumeFlowM3PerHour = shared.VolumeFlowM3PerHour;
            pathResult.Reason = "Тот же наружный поток уже учтён в Qvent; независимый Qinf не добавляется.";
            return pathResult;
        }
        if (indoorTemperature == null)
        {
            pathResult.Status = AirCalculationStatus.Blocked;
            return pathResult;
        }
        if (!IsFinite(path.CounterflowHeatFactor) || path.CounterflowHeatFactor.Value < 0.0
            || path.CounterflowHeatFactor.Value > 1.0)
        {
            AddError(result, "InvalidCounterflowHeatFactor", zoneId, path.PathId,
                "Коэффициент встречного теплового потока должен быть в диапазоне от 0 до 1.");
            pathResult.Status = AirCalculationStatus.Blocked;
            return pathResult;
        }

        var heat = 0.28 * properties.DensityKgPerM3.Value * properties.HeatCapacityKJPerKgK.Value
            * (indoorTemperature.Value - climate.OutdoorTemperatureC.Value) * path.CounterflowHeatFactor.Value;
        if (path.ManualVolumeFlowM3PerHour.HasValue)
        {
            if (HasGeometry(path))
                AddError(result, "ConflictingInfiltrationInput", zoneId, path.PathId,
                    "Ручной расход нельзя одновременно задавать с геометрией и воздухопроницаемостью.");
            if (!IsFinite(path.ManualVolumeFlowM3PerHour) || path.ManualVolumeFlowM3PerHour.Value < 0.0)
            {
                AddError(result, "InvalidInfiltrationFlow", zoneId, path.PathId,
                    "Расход инфильтрации должен быть конечным и неотрицательным.");
                pathResult.Status = AirCalculationStatus.Blocked;
                return pathResult;
            }
            pathResult.VolumeFlowM3PerHour = path.ManualVolumeFlowM3PerHour;
            pathResult.MassFlowKgPerHour = path.ManualVolumeFlowM3PerHour.Value * properties.DensityKgPerM3.Value;
            pathResult.HeatFlowW = heat * path.ManualVolumeFlowM3PerHour.Value;
            pathResult.Formula = "Qinf = 0,28·Linf·ρ·c·ΔT·k";
        }
        else
        {
            if (!ValidateInfiltrationGeometry(path, zoneId, climate, result))
            {
                pathResult.Status = AirCalculationStatus.Blocked;
                return pathResult;
            }
            var calculated = HlInfiltration.Room(new HlInfiltration.InfilInput
            {
                TIn = indoorTemperature.Value,
                TOut = climate.OutdoorTemperatureC.Value,
                H = path.BuildingHeightM.Value,
                HWindow = path.OpeningHeightM.Value,
                A = path.AreaM2.Value,
                Gn = path.AirPermeabilityKgPerM2Hour.Value,
                V = path.WindSpeedMPerSecond ?? climate.WindSpeedMPerSecond.Value,
                CeN = path.WindwardCoefficient.Value,
                CeP = path.LeewardCoefficient.Value,
                KWind = path.WindPressureCoefficient.Value,
                RhoOut = properties.DensityKgPerM3,
                C = properties.HeatCapacityKJPerKgK.Value,
                KHeat = path.CounterflowHeatFactor.Value,
            });
            if (!IsFinite(calculated.G) || !IsFinite(calculated.Q) || !IsFinite(calculated.DPi))
            {
                AddError(result, "NonFiniteInfiltration", zoneId, path.PathId, "Результат инфильтрации не является конечным числом.");
                pathResult.Status = AirCalculationStatus.Blocked;
                return pathResult;
            }
            pathResult.VolumeFlowM3PerHour = calculated.G / properties.DensityKgPerM3.Value;
            pathResult.MassFlowKgPerHour = calculated.G;
            pathResult.PressureDifferencePa = calculated.DPi;
            pathResult.HeatFlowW = calculated.Q;
            pathResult.Formula = "СП 60.13330.2020, А.5: G = 0,216·A·Δp^0,67/Rи; Qinf = 0,28·G·c·ΔT·k";
        }
        pathResult.Status = pathResult.HeatFlowW.Value == 0.0
            ? AirCalculationStatus.Zero : AirCalculationStatus.Calculated;
        return pathResult;
    }

    private static bool ValidateInfiltrationGeometry(
        InfiltrationPathInput path,
        string zoneId,
        ResolvedClimateProfile climate,
        AirBalanceResult result)
    {
        var valid = true;
        if (!IsPositive(path.AreaM2))
        {
            AddError(result, "InvalidInfiltrationArea", zoneId, path.PathId, "Площадь пути утечки должна быть больше нуля.");
            valid = false;
        }
        if (!IsPositive(path.AirPermeabilityKgPerM2Hour))
        {
            AddError(result, "MissingAirPermeability", zoneId, path.PathId,
                "Воздухопроницаемость неизвестна или некорректна; нулевой расход не подставляется.");
            valid = false;
        }
        if (!IsPositive(path.BuildingHeightM) || !IsPositive(path.OpeningHeightM))
        {
            AddError(result, "InvalidInfiltrationHeight", zoneId, path.PathId,
                "Высоты здания и центра проёма должны быть конечными и больше нуля.");
            valid = false;
        }
        var wind = path.WindSpeedMPerSecond ?? climate.WindSpeedMPerSecond;
        if (!IsFinite(wind) || wind.Value < 0.0)
        {
            AddError(result, "MissingInfiltrationWind", zoneId, path.PathId,
                "Для инфильтрации требуется расчётная скорость ветра.");
            valid = false;
        }
        if (!IsFinite(path.WindwardCoefficient) || !IsFinite(path.LeewardCoefficient)
            || !IsPositive(path.WindPressureCoefficient))
        {
            AddError(result, "InvalidWindPressureCoefficients", zoneId, path.PathId,
                "Аэродинамические коэффициенты и коэффициент ветрового давления должны быть заданы.");
            valid = false;
        }
        return valid;
    }

    private static void ApplyInfiltrationBalance(
        AirZoneInput zone,
        AirZoneResult zoneResult,
        AirBalanceResult result)
    {
        var exhaust = zoneResult.Flows.Where(flow => IsExhaust(flow.Kind) && flow.VolumeFlowM3PerHour.HasValue)
            .Sum(flow => flow.VolumeFlowM3PerHour.Value);
        if (!zoneResult.Flows.Any(flow => IsExhaust(flow.Kind)))
        {
            AddError(result, "MissingAirBalance", zone.ZoneId, null,
                "Режим компенсации вытяжки требует хотя бы один подтверждённый вытяжной поток.");
            return;
        }
        var outdoorSupply = zoneResult.Flows.Where(flow => IsOutdoorSupply(flow.Kind) && flow.VolumeFlowM3PerHour.HasValue)
            .Sum(flow => flow.VolumeFlowM3PerHour.Value);
        var remaining = Math.Max(0.0, exhaust - outdoorSupply);
        foreach (var path in zoneResult.InfiltrationPaths)
        {
            if (!path.HeatFlowW.HasValue || !path.VolumeFlowM3PerHour.HasValue
                || path.Status == AirCalculationStatus.Blocked)
                continue;
            var originalVolume = path.VolumeFlowM3PerHour.Value;
            var accepted = Math.Min(originalVolume, remaining);
            if (accepted < originalVolume)
            {
                var scale = originalVolume == 0.0 ? 0.0 : accepted / originalVolume;
                path.VolumeFlowM3PerHour = accepted;
                path.MassFlowKgPerHour = (path.MassFlowKgPerHour ?? 0.0) * scale;
                path.HeatFlowW = path.HeatFlowW.Value * scale;
                path.Status = AirCalculationStatus.BalanceLimited;
                path.Reason = "Расход ограничен подтверждённым дефицитом воздушного баланса.";
            }
            remaining -= accepted;
        }
    }

    private static void CalculateHeatComponents(
        AirZoneInput zone,
        AirZoneResult zoneResult,
        ISet<string> componentIds,
        AirBalanceResult result)
    {
        var components = zone.HeatComponents ?? new List<ZoneHeatComponentInput>();
        foreach (var component in components)
        {
            if (component == null)
            {
                AddError(result, "MissingHeatComponent", zone.ZoneId, null, "Список дополнительных составляющих содержит пустую запись.");
                continue;
            }
            if (string.IsNullOrWhiteSpace(component.ComponentId))
            {
                AddError(result, "MissingHeatComponentId", zone.ZoneId, null, "У дополнительной составляющей отсутствует ComponentId.");
                continue;
            }
            if (!componentIds.Add(component.ComponentId))
            {
                AddError(result, "DuplicateHeatComponentId", zone.ZoneId, component.ComponentId,
                    "ComponentId повторяется: " + component.ComponentId);
            }
        }
        SumHeatComponents(zone.ZoneId, components.Where(component => component != null
            && component.Kind == HeatComponentKind.Materials), true, zoneResult, result);
        SumHeatComponents(zone.ZoneId, components.Where(component => component != null
            && component.Kind == HeatComponentKind.RegularGains), false, zoneResult, result);
        foreach (var component in components.Where(component => component != null && component.Kind == HeatComponentKind.Unknown))
            AddError(result, "UnknownHeatComponent", zone.ZoneId, component.ComponentId,
                "Выберите нагрев материалов или регулярные теплопоступления.");
    }

    private static void SumHeatComponents(
        string zoneId,
        IEnumerable<ZoneHeatComponentInput> source,
        bool materials,
        AirZoneResult zoneResult,
        AirBalanceResult result)
    {
        var components = source.ToList();
        double? sum = null;
        var reasons = new List<string>();
        foreach (var component in components)
        {
            ValidateConfirmation(component, zoneId, component.ComponentId, result);
            if (!component.IsApplicable)
            {
                if (string.IsNullOrWhiteSpace(component.NotApplicableReason))
                    AddError(result, "MissingComponentNotApplicableReason", zoneId, component.ComponentId,
                        "Для неприменимой составляющей требуется основание.");
                if (component.HeatFlowW.HasValue)
                    AddError(result, "ConflictingComponentApplicability", zoneId, component.ComponentId,
                        "Неприменимая составляющая не должна содержать тепловой поток.");
                reasons.Add(component.NotApplicableReason);
                continue;
            }
            if (!IsFinite(component.HeatFlowW) || component.HeatFlowW.Value < 0.0)
            {
                AddError(result, "InvalidHeatComponent", zoneId, component.ComponentId,
                    "Тепловой поток должен быть конечным и неотрицательным; физический ноль задаётся значением 0.");
                continue;
            }
            sum = (sum ?? 0.0) + component.HeatFlowW.Value;
        }
        var status = !sum.HasValue ? AirCalculationStatus.NotApplicable
            : sum.Value == 0.0 ? AirCalculationStatus.Zero : AirCalculationStatus.Calculated;
        var reason = reasons.Count > 0 ? string.Join("; ", reasons)
            : components.Count == 0 ? "Составляющая не передана и в баланс не включена." : null;
        if (materials)
        {
            zoneResult.MaterialsW = sum;
            zoneResult.MaterialsStatus = status;
            zoneResult.MaterialsReason = reason;
        }
        else
        {
            zoneResult.RegularGainsW = sum;
            zoneResult.RegularGainsStatus = status;
            zoneResult.RegularGainsReason = reason;
        }
    }

    private static void Aggregate(AirBalanceResult result, IReadOnlyList<AirZoneInput> inputs)
    {
        var zones = result.Zones.Where(zone => zone.Status != AirCalculationStatus.Excluded).ToList();
        result.Building = new AirBuildingResult
        {
            TransmissionW = zones.Sum(zone => zone.TransmissionW ?? 0.0),
            VentilationW = SumNullable(zones.Select(zone => zone.VentilationW)),
            InfiltrationW = SumNullable(zones.Select(zone => zone.InfiltrationW)),
            MaterialsW = SumNullable(zones.Select(zone => zone.MaterialsW)),
            RegularGainsW = SumNullable(zones.Select(zone => zone.RegularGainsW)),
            LocalHeatingW = zones.Sum(zone => zone.LocalHeatingW ?? 0.0),
            VentilationSystemW = zones.Sum(zone => zone.VentilationSystemW ?? 0.0),
            TotalDesignLoadW = zones.Sum(zone => zone.TotalDesignLoadW ?? 0.0),
        };

        var inputById = inputs.Where(zone => zone != null).ToDictionary(zone => zone.ZoneId, StringComparer.Ordinal);
        var systemRows = new Dictionary<string, AirSystemResult>(StringComparer.Ordinal);
        foreach (var zone in zones)
        {
            var heatingSystemId = inputById[zone.ZoneId].HeatingSystemId;
            var localKey = "local:" + heatingSystemId;
            AirSystemResult local;
            if (!systemRows.TryGetValue(localKey, out local))
            {
                local = new AirSystemResult
                {
                    SystemId = heatingSystemId,
                    SystemKind = AirHeatingMode.LocalHeating,
                };
                systemRows.Add(localKey, local);
            }
            local.HeatFlowW += zone.LocalHeatingW ?? 0.0;
            local.ZoneIds.Add(zone.ZoneId);

            foreach (var flow in zone.Flows.Where(flow => flow.SystemHeatingW.HasValue
                && !string.IsNullOrWhiteSpace(flow.SystemId)))
            {
                var key = "supply:" + flow.SystemId;
                AirSystemResult system;
                if (!systemRows.TryGetValue(key, out system))
                {
                    system = new AirSystemResult
                    {
                        SystemId = flow.SystemId,
                        SystemKind = AirHeatingMode.SupplySystem,
                    };
                    systemRows.Add(key, system);
                }
                system.HeatFlowW += flow.SystemHeatingW.Value;
                if (!system.ZoneIds.Contains(zone.ZoneId))
                    system.ZoneIds.Add(zone.ZoneId);
            }
        }
        result.Systems = systemRows.Values.ToList();
    }

    private static double? SumNullable(IEnumerable<double?> values)
    {
        var materialized = values.ToList();
        return materialized.All(value => !value.HasValue) ? null : materialized.Sum(value => value ?? 0.0);
    }

    private static void BlockInvalidZones(AirBalanceResult result)
    {
        foreach (var zone in result.Zones)
        {
            if (zone.Status == AirCalculationStatus.Excluded)
                continue;
            if (result.Problems.Any(problem => problem.Severity == AirProblemSeverity.Error
                && string.Equals(problem.ZoneId, zone.ZoneId, StringComparison.Ordinal)))
                BlockZone(zone);
        }
    }

    private static void BlockZone(AirZoneResult zone)
    {
        zone.Status = AirCalculationStatus.Blocked;
        zone.LocalHeatingW = null;
        zone.TotalDesignLoadW = null;
    }

    private static bool HasGeometry(InfiltrationPathInput path)
    {
        return path.AreaM2.HasValue || path.AirPermeabilityKgPerM2Hour.HasValue
            || path.BuildingHeightM.HasValue || path.OpeningHeightM.HasValue
            || path.WindSpeedMPerSecond.HasValue || path.WindwardCoefficient.HasValue
            || path.LeewardCoefficient.HasValue || path.WindPressureCoefficient.HasValue;
    }

    private static bool IsOutdoorSupply(AirFlowKind kind)
        => kind == AirFlowKind.MechanicalOutdoorSupply || kind == AirFlowKind.NaturalOutdoorSupply;

    private static bool IsExhaust(AirFlowKind kind)
        => kind == AirFlowKind.MechanicalExhaust || kind == AirFlowKind.NaturalExhaust;

    private static void ValidateConfirmation(
        ConfirmedAirInput input,
        string zoneId,
        string componentId,
        AirBalanceResult result)
    {
        if (string.IsNullOrWhiteSpace(input.Source))
            AddError(result, "MissingAirInputSource", zoneId, componentId, "Не задан источник воздушного входа " + componentId + ".");
        if (string.IsNullOrWhiteSpace(input.Revision))
            AddError(result, "MissingAirInputRevision", zoneId, componentId, "Не задана редакция воздушного входа " + componentId + ".");
        if (!input.IsConfirmed)
            AddError(result, "UnconfirmedAirInput", zoneId, componentId, "Воздушный вход " + componentId + " не подтверждён.");
    }

    private static bool IsFinite(double? value)
        => value.HasValue && IsFinite(value.Value);

    private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

    private static bool IsPositive(double? value) => IsFinite(value) && value.Value > 0.0;

    private static void AddError(
        AirBalanceResult result,
        string code,
        string zoneId,
        string componentId,
        string message)
    {
        result.Problems.Add(new AirBalanceProblem
        {
            Code = code,
            ZoneId = zoneId,
            ComponentId = componentId,
            Message = message,
            Severity = AirProblemSeverity.Error,
        });
    }
}
