using System.Collections.Generic;

namespace NPlugin.Core.HeatLoss.Domain;

/// <summary>Категория Revit для выбора в UI (Id = BuiltInCategory; null — соответствие по типу семейства).</summary>
public class KnownCategory
{
    public int? Id { get; set; }
    public string Name { get; set; }

    public override string ToString() => Name;
}

/// <summary>
/// Категории элементов Revit, участвующие в соответствиях (значения BuiltInCategory фиксированы в API).
/// Имена — для отображения в UI (проект NPlugin.UI не ссылается на RevitAPI).
/// </summary>
public static class KnownCategories
{
    public static readonly KnownCategory[] All =
    {
        new KnownCategory { Id = null, Name = "— (по типу семейства)" },
        new KnownCategory { Id = -2000011, Name = "Стены" },
        new KnownCategory { Id = -2000035, Name = "Покрытия" },
        new KnownCategory { Id = -2000032, Name = "Перекрытия" },
        new KnownCategory { Id = -2000014, Name = "Окна" },
        new KnownCategory { Id = -2000170, Name = "Витражные панели" },
        new KnownCategory { Id = -2000023, Name = "Двери" },
        new KnownCategory { Id = -2000038, Name = "Потолки" },
    };

    public static string NameOf(int? categoryId)
    {
        if (!categoryId.HasValue)
            return "по типу семейства";

        foreach (var category in All)
        {
            if (category.Id.HasValue && category.Id.Value == categoryId.Value)
                return category.Name;
        }

        return "Категория " + categoryId.Value;
    }
}
