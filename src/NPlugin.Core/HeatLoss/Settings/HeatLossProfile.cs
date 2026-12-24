using System.Collections.Generic;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Rules;

namespace NPlugin.Core.HeatLoss.Settings;

/// <summary>Режим габаритов конструкций (ТЗ п. 3.6.2).</summary>
public enum DimensionMode
{
    /// <summary>По габаритам пространства (по умолчанию).</summary>
    BySpace,

    /// <summary>По оси до ближайшей однотипной конструкции (ось + полная толщина; fallback — по пространству).</summary>
    AxisToSimilar,
}

/// <summary>Отсчёт ориентации: истинный или проектный север (ТЗ п. 3.8.2).</summary>
public enum NorthMode
{
    TrueNorth,
    ProjectNorth,
}

public enum JournalNaming
{
    /// <summary>journal_YYYY-MM-DD_HH-mm-ss.txt.</summary>
    WithDateTime,

    /// <summary>Заменять существующий journal.txt (без предупреждения, ТЗ п. 3.11.3).</summary>
    Replace,
}

/// <summary>Режим соответствий категорий конструкций (ТЗ п. 3.5.3). Утверждение = выбор режима (п. 3.5.5).</summary>
public enum ConstructionsMode
{
    /// <summary>Прямое соответствие категория Revit → категория конструкции (по умолчанию).</summary>
    Default,

    /// <summary>Автоанализ фактически используемых в модели типов семейств.</summary>
    AutoAnalysis,
}

/// <summary>Настройки журнала (ТЗ п. 3.11.2); путь — fallback-цепочка Документы → Рабочий стол → %TEMP%.</summary>
public class JournalSettings
{
    /// <summary>Настроенный каталог; null/пусто — по умолчанию «Документы».</summary>
    public string Directory { get; set; }

    public bool AutoOpen { get; set; } = true;

    public JournalNaming Naming { get; set; } = JournalNaming.WithDateTime;
}

/// <summary>Маппинг колонок экспликации на параметры категории «Пространство» (ТЗ п. 3.4.1–3.4.2).</summary>
public class ParameterMapping
{
    /// <summary>Имена ADSK-параметров приняты по ТЗ и корректируются на этапе тестирования
    /// по фактическому шаблону заказчика.</summary>
    public string TemperatureParam { get; set; } = "ADSK_Температура помещения";

    public string VentilationParam { get; set; } = "ADSK_Нагрев вентиляции";

    public string CornerParam { get; set; } = "ADSK_Угловое помещение";
}

/// <summary>Пользовательский профиль модуля теплопотерь: все настройки сохраняются и применяются при следующих запусках.</summary>
public class HeatLossProfile
{
    public const int CurrentVersion = 3;

    public int Version { get; set; } = CurrentVersion;

    public ParameterMapping Mapping { get; set; } = new ParameterMapping();

    /// <summary>Перечень типов конструкций (эталонный по умолчанию, редактируется пользователем).</summary>
    public List<ConstructionTypeDef> ConstructionTypes { get; set; } = ConstructionTypeCatalog.Defaults();

    public DimensionMode Dimensions { get; set; } = DimensionMode.BySpace;

    /// <summary>Выбранный и утверждённый режим соответствий категорий (ТЗ п. 3.5.5).</summary>
    public ConstructionsMode ConstructionsMode { get; set; } = ConstructionsMode.Default;

    /// <summary>Порог перепада температур для классификации, °C; по СП 60 по умолчанию 4.</summary>
    public double DeltaThreshold { get; set; } = TemperatureDeltaClassifier.DefaultThreshold;

    public NorthMode North { get; set; } = NorthMode.TrueNorth;

    public SectorTable Sectors { get; set; } = new SectorTable();

    public Sp50Edition GroundEdition { get; set; } = Sp50Edition.New;

    /// <summary>Расчётная температура наружного воздуха для теплового расчёта, °C (null — −29 °C, тестовое значение).</summary>
    public double? DesignTOut { get; set; }
    public double? DesignWindSpeed { get; set; }
    public string InfiltrationNotApplicableReason { get; set; }
    public string ClimateSource { get; set; }
    public Dictionary<string, SpatialLevelMapping> LevelMappings { get; set; } = new Dictionary<string, SpatialLevelMapping>();
    public Dictionary<string, HeatLossZoneDecision> ZoneDecisions { get; set; } = new Dictionary<string, HeatLossZoneDecision>();
    public string SupplementalGeometryRevision { get; set; }
    public List<GroundConstructionInput> GroundInputs { get; set; } = new List<GroundConstructionInput>();
    public AirBalanceInput AirInput { get; set; }

    /// <summary>Сопротивления теплопередаче по типам (код типа → R/n/добавка на двери). Пусто — значения по умолчанию по виду конструкции.</summary>
    public Dictionary<string, TypeThermalProps> TypeThermal { get; set; } = new Dictionary<string, TypeThermalProps>();

    /// <summary>Пользовательская отметка уровня земли, м; null — по топотелу, при его отсутствии 0.000 (ТЗ п. 3.9.3).</summary>
    public double? GroundLevelOffset { get; set; }

    public JournalSettings Journal { get; set; } = new JournalSettings();

    /// <summary>Путь к выбранной модели АР (ТЗ п. 3.1.1, выбор сохраняется).</summary>
    public string ModelPath { get; set; }

    /// <summary>UniqueId выбранного экземпляра связи АР; пусто для активного документа или старого профиля.</summary>
    public string ModelLinkInstanceId { get; set; }

    /// <summary>Подтверждённые и автоматические связи Room–Space по устойчивым ключам снимков.</summary>
    public List<SpaceBindingRecord> SpaceBindings { get; set; } = new List<SpaceBindingRecord>();

    /// <summary>Выбранные связанные модели.</summary>
    public List<string> LinkedModelPaths { get; set; } = new List<string>();

    /// <summary>Однократная привязка номеров/имён пространств выполнена (ТЗ п. 3.2.4).</summary>
    public bool SpacesBound { get; set; }

    public HeatLossZoneDecision DecisionFor(string key)
        => !string.IsNullOrWhiteSpace(key) && ZoneDecisions != null && ZoneDecisions.TryGetValue(key, out var decision)
            ? new HeatLossZoneDecision { Kind = decision.Kind, Reason = decision.Reason } : new HeatLossZoneDecision();

    public string GetRevision()
    {
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(this, new System.Text.Json.JsonSerializerOptions
        { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals });
        using (var sha = System.Security.Cryptography.SHA256.Create())
            return "sha256:" + System.BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
    }

    /// <summary>Сброс всех настроек к умолчаниям (по разделам — на уровне UI).</summary>
    public void ResetToDefaults()
    {
        Mapping = new ParameterMapping();
        ConstructionTypes = ConstructionTypeCatalog.Defaults();
        Dimensions = DimensionMode.BySpace;
        ConstructionsMode = ConstructionsMode.Default;
        DeltaThreshold = TemperatureDeltaClassifier.DefaultThreshold;
        North = NorthMode.TrueNorth;
        Sectors = new SectorTable();
        GroundEdition = Sp50Edition.New;
        GroundLevelOffset = null;
        DesignTOut = null;
        DesignWindSpeed = null;
        ClimateSource = null;
        InfiltrationNotApplicableReason = null;
        SupplementalGeometryRevision = null;
        GroundInputs = new List<GroundConstructionInput>();
        LevelMappings = new Dictionary<string, SpatialLevelMapping>();
        ZoneDecisions = new Dictionary<string, HeatLossZoneDecision>();
        AirInput = null;
        TypeThermal = new Dictionary<string, TypeThermalProps>();
        Journal = new JournalSettings();
        ModelPath = null;
        ModelLinkInstanceId = null;
        SpaceBindings = new List<SpaceBindingRecord>();
        LinkedModelPaths = new List<string>();
        SpacesBound = false;
    }
}
