using System;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Infrastructure;

/// <summary>
/// Чтение/запись значений параметров элементов: ADSK-параметры в шаблонах заказчика могут быть
/// текстовыми или числовыми, «да/нет» — строкой или YesNo. Толерантно к обоим вариантам.
/// </summary>
public static class ParamValue
{
    /// <summary>Читает отображаемое значение в °C, м³/ч или Вт; безразмерные Double остаются без преобразования.</summary>
    public static bool TryReadDouble(Parameter parameter, out double value)
    {
        value = 0.0;
        if (parameter == null)
            return false;

        switch (parameter.StorageType)
        {
            case StorageType.Double:
                return TryFromInternal(parameter, parameter.AsDouble(), out value);
            case StorageType.Integer:
                value = parameter.AsInteger();
                return true;
            case StorageType.String:
                return TryParse(parameter.AsString(), out value);
            default:
                return false;
        }
    }

    /// <summary>Читает инженерную величину только из согласованного типа параметра.</summary>
    public static bool TryReadDouble(Parameter parameter, ForgeTypeId expectedType, out double value)
    {
        value = 0;
        if (!IsCompatibleQuantity(parameter, expectedType) || !parameter.HasValue)
            return false;
        if (parameter.StorageType == StorageType.String)
        {
            var text = parameter.AsString()?.Trim() ?? "";
            var temperature = text.EndsWith("°C", StringComparison.OrdinalIgnoreCase) || text.EndsWith("°С", StringComparison.OrdinalIgnoreCase);
            var flow = new[] { "м³/ч", "м3/ч", "m³/h", "m3/h" }.Any(suffix => text.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
            var power = text.EndsWith("Вт", StringComparison.OrdinalIgnoreCase) || text.EndsWith("W", StringComparison.OrdinalIgnoreCase);
            if (temperature && expectedType != SpecTypeId.HvacTemperature || flow && expectedType != SpecTypeId.AirFlow
                || power && expectedType != SpecTypeId.HvacPower)
                return false;
        }
        return TryReadDouble(parameter, out value) && !double.IsNaN(value) && !double.IsInfinity(value);
    }

    public static bool IsCompatibleQuantity(Parameter parameter, ForgeTypeId expectedType)
    {
        if (parameter == null)
            return false;
        if (parameter.StorageType == StorageType.String)
            return true;
        var dataType = parameter.Definition?.GetDataType();
        return (parameter.StorageType == StorageType.Double || parameter.StorageType == StorageType.Integer)
            && (dataType == expectedType || dataType == SpecTypeId.Number || dataType == SpecTypeId.Int.Integer);
    }

    /// <summary>Читает булево: YesNo/Integer — по integer (0/1), строка — «да/нет», «yes/no», «1/0», «истина/ложь».</summary>
    public static bool TryReadBool(Parameter parameter, out bool value)
    {
        value = false;
        if (parameter == null)
            return false;

        switch (parameter.StorageType)
        {
            case StorageType.Integer:
                value = parameter.AsInteger() != 0;
                return true;
            case StorageType.String:
                return TryParseBool(parameter.AsString(), out value);
            default:
                return false;
        }
    }

    /// <summary>Записывает число с учётом типа хранения (целочисленный — округляет, текст — форматирует «0.##» с точкой).</summary>
    public static void WriteDouble(Parameter parameter, double value)
    {
        switch (parameter.StorageType)
        {
            case StorageType.Double:
                parameter.Set(ToInternal(parameter, value));
                break;
            case StorageType.Integer:
                parameter.Set((int)Math.Round(value));
                break;
            case StorageType.String:
                parameter.Set(value.ToString("0.##", CultureInfo.InvariantCulture));
                break;
            default:
                throw new InvalidOperationException(Loc.Get("Error_ParamNotNumeric"));
        }
    }

    /// <summary>Записывает булево: YesNo/Integer — 1/0, строка — «Да»/«Нет».</summary>
    public static void WriteBool(Parameter parameter, bool value)
    {
        switch (parameter.StorageType)
        {
            case StorageType.Integer:
                parameter.Set(value ? 1 : 0);
                break;
            case StorageType.String:
                parameter.Set(value ? "Да" : "Нет");
                break;
            default:
                throw new InvalidOperationException(Loc.Get("Error_ParamNotBool"));
        }
    }

    private static bool TryFromInternal(Parameter parameter, double internalValue, out double value)
    {
        value = internalValue;
        var dataType = parameter.Definition?.GetDataType();
        if (dataType == null)
            return true;
        if (dataType == SpecTypeId.HvacTemperature)
            value = UnitUtils.ConvertFromInternalUnits(internalValue, UnitTypeId.Celsius);
        else if (dataType == SpecTypeId.AirFlow)
            value = UnitUtils.ConvertFromInternalUnits(internalValue, UnitTypeId.CubicMetersPerHour);
        else if (dataType == SpecTypeId.HvacPower)
            value = UnitUtils.ConvertFromInternalUnits(internalValue, UnitTypeId.Watts);
        return true;
    }

    private static double ToInternal(Parameter parameter, double displayValue)
    {
        var dataType = parameter.Definition?.GetDataType();
        if (dataType == SpecTypeId.HvacTemperature)
            return UnitUtils.ConvertToInternalUnits(displayValue, UnitTypeId.Celsius);
        if (dataType == SpecTypeId.AirFlow)
            return UnitUtils.ConvertToInternalUnits(displayValue, UnitTypeId.CubicMetersPerHour);
        if (dataType == SpecTypeId.HvacPower)
            return UnitUtils.ConvertToInternalUnits(displayValue, UnitTypeId.Watts);
        return displayValue;
    }

    private static bool TryParse(string text, out double value)
    {
        value = 0.0;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var normalized = text.Trim().Replace(',', '.');
        if (normalized.StartsWith("+", StringComparison.Ordinal))
            normalized = normalized.Substring(1);
        var suffixes = new[] { "м³/ч", "м3/ч", "m³/h", "m3/h", "°C", "°С", "Вт", "W" };
        foreach (var suffix in suffixes)
        {
            if (!normalized.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                continue;
            normalized = normalized.Substring(0, normalized.Length - suffix.Length).Trim();
            break;
        }

        return double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryParseBool(string text, out bool value)
    {
        value = false;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        switch (text.Trim().ToLowerInvariant())
        {
            case "да":
            case "yes":
            case "true":
            case "1":
            case "истина":
                value = true;
                return true;
            case "нет":
            case "no":
            case "false":
            case "0":
            case "ложь":
                value = false;
                return true;
            default:
                return false;
        }
    }
}
