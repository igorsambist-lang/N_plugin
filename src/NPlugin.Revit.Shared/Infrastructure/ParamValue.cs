using System;
using System.Globalization;
using Autodesk.Revit.DB;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Infrastructure;

/// <summary>
/// Чтение/запись значений параметров элементов: ADSK-параметры в шаблонах заказчика могут быть
/// текстовыми или числовыми, «да/нет» — строкой или YesNo. Толерантно к обоим вариантам.
/// </summary>
public static class ParamValue
{
    /// <summary>Читает число из параметра: Double — как есть, String — парсит (запятая или точка), Integer — как число.</summary>
    public static bool TryReadDouble(Parameter parameter, out double value)
    {
        value = 0.0;
        if (parameter == null)
            return false;

        switch (parameter.StorageType)
        {
            case StorageType.Double:
                value = parameter.AsDouble();
                return true;
            case StorageType.Integer:
                value = parameter.AsInteger();
                return true;
            case StorageType.String:
                return TryParse(parameter.AsString(), out value);
            default:
                return false;
        }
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
                parameter.Set(value);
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

    private static bool TryParse(string text, out double value)
    {
        value = 0.0;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var normalized = text.Trim().Replace(',', '.');
        if (normalized.StartsWith("+", StringComparison.Ordinal))
            normalized = normalized.Substring(1);
        if (normalized.EndsWith("°C", StringComparison.OrdinalIgnoreCase))
            normalized = normalized.Substring(0, normalized.Length - 2).Trim();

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
