using System.Collections.Generic;
using NPlugin.Core.HeatLoss.Domain;

namespace NPlugin.Core.HeatLoss.Calc;

/// <summary>Входные данные расчётного модуля: геометрия + экспликация + профиль.</summary>
public class HeatLossInput
{
    public IReadOnlyList<ConstructionRow> GeometryRows { get; set; } = new List<ConstructionRow>();

    public IReadOnlyList<RoomExplication> Rooms { get; set; } = new List<RoomExplication>();
}

/// <summary>Результат расчёта. До получения формул от заказчика — только геометрия (HasCalculation = false).</summary>
public class HeatLossResult
{
    /// <summary>Выполнен ли тепловой расчёт. False для NullHeatLossCalculator (ТЗ п. 3.12).</summary>
    public bool HasCalculation { get; set; }

    /// <summary>Теплопотери по помещениям, кВт: ключ — номер помещения. Заполняется расчётным модулем.</summary>
    public IReadOnlyDictionary<string, double> LossesByRoom { get; set; } = new Dictionary<string, double>();
}

/// <summary>
/// Точка подключения расчётного модуля (ТЗ п. 3.12 и п. 6): реализация по формулам заказчика
/// подключается без переработки сбора данных и UI.
/// </summary>
public interface IHeatLossCalculator
{
    HeatLossResult Calculate(HeatLossInput input);
}

/// <summary>Заглушка v1: формулы ещё не предоставлены — возвращает геометрию без тепловых величин.</summary>
public sealed class NullHeatLossCalculator : IHeatLossCalculator
{
    public HeatLossResult Calculate(HeatLossInput input)
    {
        return new HeatLossResult { HasCalculation = false };
    }
}
