using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace NPlugin.Core.Coordination;

public sealed class ClashCatalogGroup
{
    public string GroupId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public List<string> Sections { get; set; } = new List<string>();
    public List<string> RevitCategories { get; set; } = new List<string>();
    public Dictionary<string, string> NwcRefinements { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}

public sealed class ClashCatalogDocument
{
    public int SchemaVersion { get; set; } = 1;
    public int Version { get; set; } = 1;
    public List<ClashCatalogGroup> Groups { get; set; } = new List<ClashCatalogGroup>();
}

public static class DefaultClashCatalog
{
    public static ClashCatalogDocument Create()
    {
        var catalog = new ClashCatalogDocument();
        Add(catalog, new[] { "АР", "АИ" }, new[]
        {
            G("walls", "Стены, перегородки", "OST_Walls"), G("floors", "Перекрытия, полы", "OST_Floors"), G("ceilings", "Потолки", "OST_Ceilings"),
            G("roofs", "Кровли", "OST_Roofs"), G("doors", "Двери", "OST_Doors"), G("windows", "Окна", "OST_Windows"),
            G("curtain", "Витражи и импосты", "OST_CurtainWallPanels", "OST_CurtainWallMullions"), G("stairs", "Лестницы", "OST_Stairs"),
            G("ramps", "Пандусы", "OST_Ramps"), G("railings", "Ограждения", "OST_Railings"), G("furniture", "Мебель", "OST_Furniture"),
            G("specialty", "Специальные изделия", "OST_SpecialityEquipment"),
        });
        Add(catalog, new[] { "КР", "КЖ" }, new[]
        {
            G("foundations", "Фундаменты", "OST_StructuralFoundation"), G("bearing-walls", "Несущие стены", "OST_Walls"),
            G("columns", "Колонны", "OST_StructuralColumns"), G("framing", "Балки", "OST_StructuralFraming"), G("slabs", "Плиты", "OST_Floors"),
            G("stairs", "Лестницы", "OST_Stairs"), G("rebar", "Арматура", "OST_Rebar"), G("embeds", "Закладные", "OST_StructuralConnections"),
            G("precast", "Сборные элементы", "OST_Parts", "OST_StructuralFraming", "OST_StructuralColumns"),
        });
        Add(catalog, new[] { "КМ" }, new[]
        {
            G("columns", "Колонны", "OST_StructuralColumns"), G("framing", "Балки, связи, фермы", "OST_StructuralFraming", "OST_StructuralTruss"),
            G("plates", "Пластины, узлы, крепёж", "OST_StructuralConnections", "OST_StructConnectionPlates", "OST_StructConnectionBolts"),
            G("decking", "Настилы", "OST_Floors", "OST_StructuralFraming"),
        });
        Add(catalog, new[] { "ОВ", "ХС", "ТС" }, MepGroups("OST_DuctCurves", "OST_DuctFitting", "OST_DuctAccessory", "OST_DuctTerminal", "OST_MechanicalEquipment", "OST_DuctInsulations"));
        Add(catalog, new[] { "ВК", "НВК" }, new[]
        {
            G("pipes", "Водопровод, канализация, водосток", "OST_PipeCurves"), G("fittings", "Фитинги", "OST_PipeFitting"),
            G("accessories", "Арматура", "OST_PipeAccessory"), G("plumbing", "Сантехприборы", "OST_PlumbingFixtures"),
            G("pumps", "Насосы, резервуары", "OST_MechanicalEquipment"), G("insulation", "Изоляция", "OST_PipeInsulations"),
            G("wells", "Колодцы", "OST_PipeFitting", "OST_GenericModel"),
        });
        Add(catalog, new[] { "АУПТ", "ВПВ" }, new[]
        {
            G("pipes", "Трубы", "OST_PipeCurves"), G("fittings", "Фитинги", "OST_PipeFitting"), G("accessories", "Арматура", "OST_PipeAccessory"),
            G("sprinklers", "Оросители", "OST_Sprinklers"), G("fire-cabinets", "Пожарные шкафы", "OST_FireAlarmDevices", "OST_MechanicalEquipment"),
            G("pumps", "Насосы, узлы управления", "OST_MechanicalEquipment"),
        });
        Add(catalog, new[] { "ЭОМ", "ЭС" }, ElectricalGroups());
        Add(catalog, new[] { "СС", "АПС", "СОУЭ", "АТХ" }, new[]
        {
            G("trays", "Лотки и соединители", "OST_CableTray", "OST_CableTrayFitting"), G("conduits", "Электротрубы", "OST_Conduit", "OST_ConduitFitting"),
            G("cabinets", "Шкафы, устройства связи", "OST_ElectricalEquipment", "OST_CommunicationDevices"),
            G("detectors", "Извещатели, оповещатели, датчики", "OST_FireAlarmDevices", "OST_SecurityDevices", "OST_DataDevices"),
            G("automation", "Приборы автоматики", "OST_ElectricalFixtures", "OST_CommunicationDevices"),
        });
        Add(catalog, new[] { "ТХ", "ГС" }, new[]
        {
            G("equipment", "Технологическое оборудование, ёмкости", "OST_MechanicalEquipment", "OST_SpecialityEquipment"),
            G("pipes", "Трубопроводы", "OST_PipeCurves"), G("fittings", "Фитинги", "OST_PipeFitting"), G("accessories", "Арматура", "OST_PipeAccessory"),
            G("insulation", "Изоляция", "OST_PipeInsulations"), G("supports", "Опоры", "OST_StructuralFraming", "OST_GenericModel"),
            G("platforms", "Площадки", "OST_Floors", "OST_StructuralFraming"),
        });
        Add(catalog, new[] { "ГП", "Наружные сети" }, new[]
        {
            G("topography", "Рельеф", "OST_Topography"), G("roads", "Покрытия, дороги", "OST_Floors", "OST_Site"),
            G("retaining", "Подпорные стены", "OST_Walls"), G("wells", "Колодцы, камеры", "OST_GenericModel", "OST_PipeFitting"),
            G("networks", "Сети", "OST_PipeCurves", "OST_DuctCurves"), G("structures", "Фундаменты и сооружения", "OST_StructuralFoundation", "OST_GenericModel"),
        });
        Add(catalog, new[] { "Общие" }, new[]
        {
            G("generic", "Обобщённые модели", "OST_GenericModel"), G("openings", "Отверстия, гильзы", "OST_GenericModel", "OST_FloorOpening", "OST_IOSOpening", "OST_ShaftOpening"),
            G("supports", "Подвесы", "OST_DuctAccessory", "OST_PipeAccessory", "OST_GenericModel"),
            G("clearance-zones", "Зоны обслуживания", "OST_GenericModel"), G("imports", "Импортированная геометрия", "OST_GenericModel"),
            G("unknown", "Неопознанное"),
        });
        catalog.Groups.Single(group => group.GroupId == "ЭОМ.busways").NwcRefinements["System"] = "Busway";
        catalog.Groups.Single(group => group.GroupId == "Общие.imports").NwcRefinements["Classifier"] = "ImportedGeometry";
        return catalog;
    }

    private static ClashCatalogGroup[] MepGroups(params string[] ductCategories)
    {
        return new[]
        {
            G("pipes", "Трубы, гибкие трубы", "OST_PipeCurves", "OST_FlexPipeCurves"), G("pipe-fittings", "Фитинги, арматура", "OST_PipeFitting", "OST_PipeAccessory"),
            G("ducts", "Воздуховоды, гибкие воздуховоды", "OST_DuctCurves", "OST_FlexDuctCurves"), G("duct-fittings", "Фасонные детали", "OST_DuctFitting"),
            G("accessories", "Клапаны", "OST_DuctAccessory"), G("terminals", "Воздухораспределители", "OST_DuctTerminal"),
            G("equipment", "Оборудование", "OST_MechanicalEquipment"), G("pipe-insulation", "Изоляция труб", "OST_PipeInsulations"),
            G("duct-insulation", "Изоляция воздуховодов", "OST_DuctInsulations"),
        };
    }

    private static ClashCatalogGroup[] ElectricalGroups()
    {
        return new[]
        {
            G("trays", "Лотки, фасонные части", "OST_CableTray", "OST_CableTrayFitting"), G("conduits", "Короба, электротрубы и соединители", "OST_Conduit", "OST_ConduitFitting"),
            G("busways", "Шинопроводы", "OST_CableTray", "OST_ElectricalEquipment"), G("panels", "Щиты", "OST_ElectricalEquipment"), G("equipment", "Электрооборудование", "OST_ElectricalEquipment"),
            G("lighting", "Светильники", "OST_LightingFixtures"), G("devices", "Электроустановочные изделия", "OST_ElectricalFixtures"),
        };
    }

    private static ClashCatalogGroup G(string id, string name, params string[] categories) => new ClashCatalogGroup { GroupId = id, DisplayName = name, RevitCategories = categories.ToList() };

    private static void Add(ClashCatalogDocument catalog, string[] sections, IEnumerable<ClashCatalogGroup> groups)
    {
        foreach (var group in groups)
        {
            group.GroupId = sections[0] + "." + group.GroupId;
            group.Sections = sections.ToList();
            catalog.Groups.Add(group);
        }
    }
}

public sealed class ClashCatalogStore
{
    private readonly string _globalPath;
    public ClashCatalogStore(string globalPath = null) { _globalPath = globalPath ?? Path.Combine(Paths.BaseDir, "clash-category-catalog.json"); }

    public ClashCatalogDocument Load(string projectOverridePath = null)
    {
        var path = !string.IsNullOrWhiteSpace(projectOverridePath) && File.Exists(projectOverridePath) ? projectOverridePath : _globalPath;
        if (!File.Exists(path)) return DefaultClashCatalog.Create();
        var catalog = Json.Deserialize<ClashCatalogDocument>(File.ReadAllText(path));
        Validate(catalog);
        return catalog;
    }

    public void SaveGlobal(ClashCatalogDocument catalog)
    {
        Validate(catalog);
        Directory.CreateDirectory(Path.GetDirectoryName(_globalPath));
        File.WriteAllText(_globalPath, Json.Serialize(catalog));
    }

    public void SaveProject(string path, ClashCatalogDocument catalog)
    {
        Validate(catalog);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, Json.Serialize(catalog));
    }

    public void Export(string path, ClashCatalogDocument catalog) => SaveProject(path, catalog);
    public ClashCatalogDocument Import(string path) { var catalog = Json.Deserialize<ClashCatalogDocument>(File.ReadAllText(path)); Validate(catalog); return catalog; }
    public ClashCatalogDocument Restore() => DefaultClashCatalog.Create();

    private static void Validate(ClashCatalogDocument catalog)
    {
        if (catalog == null || catalog.SchemaVersion != 1) throw new InvalidDataException("Неподдерживаемая версия справочника.");
        if (catalog.Groups == null || catalog.Groups.Any(group => string.IsNullOrWhiteSpace(group.GroupId))) throw new InvalidDataException("Группа без стабильного GroupId.");
        if (catalog.Groups.Select(group => group.GroupId).Distinct(StringComparer.OrdinalIgnoreCase).Count() != catalog.Groups.Count)
            throw new InvalidDataException("GroupId справочника должен быть уникальным.");
    }
}
