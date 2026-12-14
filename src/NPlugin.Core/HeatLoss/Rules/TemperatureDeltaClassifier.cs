using System;
using NPlugin.Core.HeatLoss.Domain;

namespace NPlugin.Core.HeatLoss.Rules;

/// <summary>Классификация конструкции по правилу перепада температур (ТЗ п. 3.7). Порог настраиваемый, по умолчанию 5 °C.</summary>
public static class TemperatureDeltaClassifier
{
    public const double DefaultThreshold = 5.0;

    /// <summary>
    /// roomTemp — температура внутреннего помещения; adjacentTemp — температура смежного (null — нет смежного/не задана);
    /// adjacentIsExterior — граница с наружным воздухом (всегда наружная, п. 3.7.4).
    /// </summary>
    public static ConstructionClass Classify(double? roomTemp, double? adjacentTemp, bool adjacentIsExterior, double threshold = DefaultThreshold)
    {
        if (adjacentIsExterior)
            return ConstructionClass.Exterior;
        if (!roomTemp.HasValue || !adjacentTemp.HasValue)
            return ConstructionClass.RequiresCheck;

        return Math.Abs(roomTemp.Value - adjacentTemp.Value) <= threshold
            ? ConstructionClass.Interior
            : ConstructionClass.ForWarmerRoom;
    }

    /// <summary>Учитывается ли конструкция для данного помещения (для ForWarmerRoom — только если помещение более тёплое).</summary>
    public static bool CountsForRoom(ConstructionClass constructionClass, bool roomIsWarmer)
    {
        switch (constructionClass)
        {
            case ConstructionClass.Exterior:
            case ConstructionClass.Interior:
                return true;
            case ConstructionClass.ForWarmerRoom:
                return roomIsWarmer;
            default:
                return false;
        }
    }
}
