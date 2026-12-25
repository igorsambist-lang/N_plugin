namespace NPlugin.Core.HeatLoss.Domain;

public enum HeatLossZoneDecisionKind
{
    Automatic,
    Standalone,
    Excluded,
}

public sealed class HeatLossZoneDecision
{
    public HeatLossZoneDecisionKind Kind { get; set; }
    public string Reason { get; set; }
    public bool IsConfirmed => Kind != HeatLossZoneDecisionKind.Automatic && !string.IsNullOrWhiteSpace(Reason);
}

/// <summary>Строка экспликации помещения (на основе пространства, ТЗ п. 3.4).</summary>
public class RoomExplication
{
    /// <summary>Стабильный идентификатор пространства (UniqueId) — ключ связи с моделью.</summary>
    public string SpaceId { get; set; }

    /// <summary>UniqueId помещения АР; связь не выводится из номера или имени.</summary>
    public string RoomId { get; set; }

    public string LevelName { get; set; }

    public double RoomArea { get; set; }
    public double SpaceArea { get; set; }
    public double Volume { get; set; }
    public string BindingStatus { get; set; }
    public string DecisionKey { get; set; }
    public bool RequiresBindingReview { get; set; }
    public HeatLossZoneDecision Decision { get; set; } = new HeatLossZoneDecision();
    public bool IsExcluded => Decision?.Kind == HeatLossZoneDecisionKind.Excluded && Decision.IsConfirmed;
    public bool IsStandalone => HasSpace && Decision?.Kind == HeatLossZoneDecisionKind.Standalone && Decision.IsConfirmed;
    public bool HasUnconfirmedDecision => Decision != null && Decision.Kind != HeatLossZoneDecisionKind.Automatic && !Decision.IsConfirmed;
    public bool HasSpace => !string.IsNullOrEmpty(SpaceId);

    /// <summary>Номер помещения (привязан однократно от помещения, далее проверяется).</summary>
    public string Number { get; set; }

    /// <summary>Наименование помещения.</summary>
    public string Name { get; set; }

    /// <summary>Температура внутри помещения, °C (пользовательский ввод).</summary>
    public double? Temperature { get; set; }

    /// <summary>Вентиляция, м³/ч. По умолчанию 0 — валидное значение.</summary>
    public double Ventilation { get; set; }

    public ModelAirflowSnapshot ModelAirflow { get; set; }
    public bool IsVentilationConfirmed { get; set; }
    public string VentilationSource { get; set; }
    public string VentilationRevision { get; set; }

    /// <summary>Угловое помещение (автоопределение, пользователь может подправить).</summary>
    public bool IsCorner { get; set; }

    /// <summary>Заполнена температура — условие разблокировки «Далее» с вкладки 1.</summary>
    public bool IsComplete => IsExcluded || HasSpace && Temperature.HasValue && SpaceArea > 0 && Volume > 0
        && (!RequiresBindingReview || IsStandalone) && (Decision?.Kind == HeatLossZoneDecisionKind.Automatic || IsStandalone);
}
