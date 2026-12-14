using System.Collections.Generic;

namespace NPlugin.Core.HeatLoss.Domain;

/// <summary>Соответствие «тип/категория элемента Revit → категория ограждающей конструкции» (ТЗ п. 3.5).</summary>
public class ConstructionTypeDef
{
    /// <summary>Аббревиатура с порядковым номером в рамках категории: НС1, НС2, ОК1…</summary>
    public string Code { get; set; }

    /// <summary>Наименование категории конструкции.</summary>
    public string Name { get; set; }

    /// <summary>BuiltInCategory элемента Revit как int; null — не привязано к категории (ручное).</summary>
    public int? CategoryId { get; set; }

    /// <summary>Имя типа семейства (Type) для режима автоанализа; null — по категории.</summary>
    public string FamilyType { get; set; }

    public ConstructionKind Kind { get; set; }

    /// <summary>Тип утверждён и участвует в сборе и расчёте (ТЗ п. 3.5.6, логика B).</summary>
    public bool Approved { get; set; }
}

/// <summary>Эталонный перечень типов по умолчанию (ТЗ п. 3.5.2).</summary>
public static class ConstructionTypeCatalog
{
    /// <summary>Возвращает новый список эталонных типов (НС1…НСГ4), все утверждены.</summary>
    public static List<ConstructionTypeDef> Defaults()
    {
        var list = new List<ConstructionTypeDef>
        {
            Def("НС1", "Стены (наружные)", ConstructionKind.Wall, -2000011),
            Def("ПТ1", "Покрытия", ConstructionKind.Roof, -2000035),
            Def("ПР1", "Перекрытия", ConstructionKind.Floor, -2000032),
            Def("ВС1", "Внутренние стены", ConstructionKind.InteriorWall, -2000011),
            Def("ОК1", "Окна", ConstructionKind.Window, -2000014),
            Def("ФО1", "Фонарь (окно в покрытии/кровле)", ConstructionKind.Skylight, -2000014),
            Def("ДН1", "Двери", ConstructionKind.Door, -2000023),
            Def("ВР1", "Ворота", ConstructionKind.Gate, null),
            Def("ПЛ", "Пол по грунту — новая редакция (общая площадь)", ConstructionKind.GroundFloor, null),
            Def("НСГ", "Стена по грунту — новая редакция (общая площадь)", ConstructionKind.GroundWall, null),
        };

        var zones = new[] { "I", "II", "III", "IV" };
        for (var i = 0; i < zones.Length; i++)
        {
            list.Add(Def("ПЛ" + (i + 1), "Пол по грунту — старая редакция (зона " + zones[i] + ")", ConstructionKind.GroundFloor, null));
            list.Add(Def("НСГ" + (i + 1), "Стена по грунту — старая редакция (зона " + zones[i] + ")", ConstructionKind.GroundWall, null));
        }

        return list;
    }

    private static ConstructionTypeDef Def(string code, string name, ConstructionKind kind, int? categoryId)
    {
        return new ConstructionTypeDef { Code = code, Name = name, Kind = kind, CategoryId = categoryId, Approved = true };
    }

    /// <summary>Аббревиатура категории для кода типа: НС, ПТ, ПР, ВС, ОК, ФО, ДН, ВР, ПЛ, НСГ.</summary>
    public static string PrefixFor(ConstructionKind kind)
    {
        switch (kind)
        {
            case ConstructionKind.Wall: return "НС";
            case ConstructionKind.Roof: return "ПТ";
            case ConstructionKind.Floor: return "ПР";
            case ConstructionKind.InteriorWall: return "ВС";
            case ConstructionKind.Window: return "ОК";
            case ConstructionKind.Skylight: return "ФО";
            case ConstructionKind.Door: return "ДН";
            case ConstructionKind.Gate: return "ВР";
            case ConstructionKind.GroundFloor: return "ПЛ";
            case ConstructionKind.GroundWall: return "НСГ";
            default: return "Т";
        }
    }
}

/// <summary>Фактически используемый в модели тип семейства (вход автоанализа, ТЗ п. 3.5.3).</summary>
public class UsedTypeInfo
{
    /// <summary>Имя типа семейства (Revit Type) — признак идентичности.</summary>
    public string FamilyType { get; set; }

    public ConstructionKind Kind { get; set; }

    /// <summary>BuiltInCategory элемента как int.</summary>
    public int CategoryId { get; set; }
}

public static class ConstructionTypeAutoAssign
{
    /// <summary>
    /// Формирует перечень типов по фактически используемым типам семейств. Совпадающие по Kind+FamilyType
    /// существующие типы сохраняют коды; новым выдаются следующие номера в рамках категории.
/// </summary>
    public static List<ConstructionTypeDef> AutoAssign(
        IReadOnlyList<ConstructionTypeDef> existing, IEnumerable<UsedTypeInfo> usedTypes)
    {
        var result = new List<ConstructionTypeDef>();
        var counters = new Dictionary<string, int>();

        // Нумерация автопродолжается: существующие коды задают старт счётчиков в рамках категории.
        foreach (var def in existing)
        {
            if (!string.IsNullOrEmpty(def.Code))
                Track(counters, def.Code);
        }

        foreach (var used in usedTypes)
        {
            var keep = FindExisting(existing, used);
            ConstructionTypeDef def;
            if (keep != null)
            {
                def = new ConstructionTypeDef
                {
                    Code = keep.Code,
                    Name = string.IsNullOrEmpty(keep.Name) ? used.FamilyType : keep.Name,
                    Kind = used.Kind,
                    CategoryId = used.CategoryId,
                    FamilyType = used.FamilyType,
                    Approved = true,
                };
            }
            else
            {
                var prefix = ConstructionTypeCatalog.PrefixFor(used.Kind);
                var index = counters.TryGetValue(prefix, out var current) ? current + 1 : 1;
                counters[prefix] = index;
                def = new ConstructionTypeDef
                {
                    Code = prefix + index,
                    Name = used.FamilyType,
                    Kind = used.Kind,
                    CategoryId = used.CategoryId,
                    FamilyType = used.FamilyType,
                    Approved = true,
                };
            }

            Track(counters, def.Code);
            result.Add(def);
        }

        return result;
    }

    private static ConstructionTypeDef FindExisting(IReadOnlyList<ConstructionTypeDef> existing, UsedTypeInfo used)
    {
        foreach (var def in existing)
        {
            if (def.Kind == used.Kind && !string.IsNullOrEmpty(def.FamilyType) && def.FamilyType == used.FamilyType)
                return def;
        }

        return null;
    }

    /// <summary>Учитывает код в счётчиках, чтобы продолжение нумерации шло после максимального существующего.</summary>
    private static void Track(Dictionary<string, int> counters, string code)
    {
        var splitAt = 0;
        while (splitAt < code.Length && !char.IsDigit(code[splitAt]))
            splitAt++;
        if (splitAt == 0 || splitAt == code.Length)
            return;

        var prefix = code.Substring(0, splitAt);
        if (!int.TryParse(code.Substring(splitAt), out var index))
            return;

        var known = counters.TryGetValue(prefix, out var current) ? current : 0;
        if (index > known)
            counters[prefix] = index;
    }
}
