using System;
using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.Calc;
using NPlugin.Core.HeatLoss.Domain;

namespace NPlugin.Core.HeatLoss.Rules;

public sealed class ClimateProfileResolver
{
    public ResolvedClimateProfile Resolve(ClimateSelection selection, List<AirBalanceProblem> problems)
    {
        if (problems == null) throw new ArgumentNullException(nameof(problems));
        if (selection == null)
        {
            Add(problems, "MissingClimate", "Не задан выбор климатического профиля.");
            return null;
        }

        var initialErrorCount = problems.Count;
        if (string.IsNullOrWhiteSpace(selection.LocationId))
            Add(problems, "MissingClimateLocation", "Климат не привязан к устойчивому идентификатору местоположения.");
        if (string.IsNullOrWhiteSpace(selection.City))
            Add(problems, "MissingClimateCity", "Не задан населённый пункт или название площадки.");
        if (selection.Scenario != ClimateScenario.DesignHeating
            && selection.Scenario != ClimateScenario.AverageHeatingPeriod)
            Add(problems, "UnknownClimateScenario", "Не выбран сценарий расчётного климата.");
        if (!string.Equals(selection.NormativeRevision, ClimateSelection.CurrentNormativeRevision, StringComparison.Ordinal))
            Add(problems, "UnsupportedClimateRevision", "Требуется редакция " + ClimateSelection.CurrentNormativeRevision + ".");
        if (!selection.IsConfirmed)
            Add(problems, "UnconfirmedClimate", "Выбранный климатический профиль не подтверждён инженером.");

        var hasManualTemperature = selection.ManualOutdoorTemperatureC.HasValue;
        var hasManualWind = selection.ManualWindSpeedMPerSecond.HasValue;
        var hasOverrideMetadata = !string.IsNullOrWhiteSpace(selection.OverrideSource)
            || !string.IsNullOrWhiteSpace(selection.OverrideReason) || selection.IsOverrideConfirmed;
        if (hasManualTemperature || hasManualWind || hasOverrideMetadata)
            return ResolveManual(selection, problems, initialErrorCount);
        return ResolveCatalog(selection, problems, initialErrorCount);
    }

    private static ResolvedClimateProfile ResolveManual(
        ClimateSelection selection,
        List<AirBalanceProblem> problems,
        int initialErrorCount)
    {
        if (!IsFinite(selection.ManualOutdoorTemperatureC))
            Add(problems, "MissingManualOutdoorTemperature", "Ручной климат требует конечной расчётной температуры наружного воздуха.");
        if (!IsFinite(selection.ManualWindSpeedMPerSecond) || selection.ManualWindSpeedMPerSecond.Value < 0.0)
            Add(problems, "InvalidManualWindSpeed", "Ручной климат требует конечной неотрицательной скорости ветра.");
        if (string.IsNullOrWhiteSpace(selection.OverrideSource))
            Add(problems, "MissingClimateOverrideSource", "Для ручного климата не задан источник значения.");
        if (string.IsNullOrWhiteSpace(selection.OverrideReason))
            Add(problems, "MissingClimateOverrideReason", "Для ручного климата не задана причина переопределения справочника.");
        if (!selection.IsOverrideConfirmed)
            Add(problems, "UnconfirmedClimateOverride", "Ручное климатическое переопределение не подтверждено.");
        if (problems.Count != initialErrorCount)
            return null;

        return new ResolvedClimateProfile
        {
            LocationId = selection.LocationId,
            City = selection.City,
            Region = selection.Region,
            Scenario = selection.Scenario,
            NormativeRevision = selection.NormativeRevision,
            Source = selection.OverrideSource,
            OutdoorTemperatureC = selection.ManualOutdoorTemperatureC,
            WindSpeedMPerSecond = selection.ManualWindSpeedMPerSecond,
            IsManualOverride = true,
            OverrideReason = selection.OverrideReason,
        };
    }

    private static ResolvedClimateProfile ResolveCatalog(
        ClimateSelection selection,
        List<AirBalanceProblem> problems,
        int initialErrorCount)
    {
        var city = Normalize(selection.City);
        var region = Normalize(selection.Region);
        var matches = Climate.List().Where(record => Normalize(record.City) == city
            && (region.Length == 0 || Normalize(record.Region) == region)).ToList();
        if (matches.Count == 0)
        {
            Add(problems, "ClimateLocationNotFound", "В справочнике СП 131 нет точного совпадения города и региона. Выберите город или подтвердите ручной климат.");
            return null;
        }
        if (matches.Count > 1)
        {
            Add(problems, "AmbiguousClimateLocation", "Название города встречается в нескольких регионах; укажите регион.");
            return null;
        }
        if (problems.Count != initialErrorCount)
            return null;

        var record = matches[0];
        var design = selection.Scenario == ClimateScenario.DesignHeating;
        var temperature = design ? record.T5_92 : record.T8;
        var wind = design ? record.Vmax : record.Vavg;
        if (!IsFinite(temperature) || !IsFinite(wind) || wind < 0.0)
        {
            Add(problems, "InvalidCatalogClimate", "Запись справочника содержит некорректные расчётные параметры.");
            return null;
        }
        return new ResolvedClimateProfile
        {
            LocationId = selection.LocationId,
            City = record.City,
            Region = record.Region,
            Scenario = selection.Scenario,
            NormativeRevision = selection.NormativeRevision,
            Source = "СП 131.13330.2025, таблица 5.1",
            OutdoorTemperatureC = temperature,
            WindSpeedMPerSecond = wind,
            IsManualOverride = false,
        };
    }

    private static string Normalize(string value)
    {
        return (value ?? string.Empty).Trim().ToLowerInvariant().Replace('ё', 'е')
            .Replace(" ", string.Empty).Replace("-", string.Empty);
    }

    private static bool IsFinite(double? value)
        => value.HasValue && !double.IsNaN(value.Value) && !double.IsInfinity(value.Value);

    private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

    private static void Add(List<AirBalanceProblem> problems, string code, string message)
    {
        problems.Add(new AirBalanceProblem { Code = code, Message = message });
    }
}
