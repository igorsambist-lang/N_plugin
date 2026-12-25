using System.Collections.Generic;
using NPlugin.Core.HeatLoss.Domain;

namespace NPlugin.Core.HeatLoss.Calc;

/// <summary>Входные данные: версионированные физические зоны/границы или совместимый старый набор строк.</summary>
public class HeatLossInput
{
    public IReadOnlyList<ConstructionRow> GeometryRows { get; set; } = new List<ConstructionRow>();
    public IReadOnlyList<RoomExplication> Rooms { get; set; } = new List<RoomExplication>();
    public IReadOnlyList<ThermalZone> Zones { get; set; } = new List<ThermalZone>();
    public IReadOnlyList<ThermalBoundary> Boundaries { get; set; } = new List<ThermalBoundary>();
    public bool ExternalGroundCalculation { get; set; }
}

public sealed class BoundaryHeatFlow
{
    public string BoundaryId { get; set; }
    public string ZoneId { get; set; }
    public string AdjacentZoneId { get; set; }
    public double? TemperatureDifferenceK { get; set; }
    public double? HeatFlowW { get; set; }
    public string Formula { get; set; }
}

public sealed class HeatLossValidationError
{
    public string ZoneId { get; set; }
    public string BoundaryId { get; set; }
    public string Code { get; set; }
    public string Message { get; set; }
}

/// <summary>Результат в Вт; отрицательное значение — поступление в более холодную зону.</summary>
public class HeatLossResult
{
    /// <summary>True только если расчёт выполнен без блокирующих ошибок входных данных.</summary>
    public bool HasCalculation { get; set; }

    /// <summary>Агрегат для совместимого отображения по номеру; вычисляется суммированием результатов SpaceId.</summary>
    public IReadOnlyDictionary<string, double> LossesByRoom { get; set; } = new Dictionary<string, double>();

    /// <summary>Физический результат по устойчивому SpaceId без перезаписи повторяющихся номеров.</summary>
    public IReadOnlyDictionary<string, double> LossesBySpace { get; set; } = new Dictionary<string, double>();
    public IReadOnlyDictionary<string, double> TransmissionBySpace { get; set; } = new Dictionary<string, double>();
    public IReadOnlyDictionary<string, double> VentilationBySpace { get; set; } = new Dictionary<string, double>();
    public IReadOnlyDictionary<string, double> InfiltrationBySpace { get; set; } = new Dictionary<string, double>();

    public IReadOnlyList<BoundaryHeatFlow> BoundaryFlows { get; set; } = new List<BoundaryHeatFlow>();
    public IReadOnlyList<HeatLossValidationError> Errors { get; set; } = new List<HeatLossValidationError>();
    public bool IsVerified => HasCalculation && Errors.Count == 0;
}

public interface IHeatLossCalculator
{
    HeatLossResult Calculate(HeatLossInput input);
}

public sealed class NullHeatLossCalculator : IHeatLossCalculator
{
    public HeatLossResult Calculate(HeatLossInput input)
    {
        return new HeatLossResult { HasCalculation = false };
    }
}
