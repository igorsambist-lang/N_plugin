using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using NPlugin.Infrastructure;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Services.Aerodynamics;

/// <summary>Вспомогательные методы аэродинамического расчёта.</summary>
public static class AeroUtils
{
    public const string FontName = "GOST Common";

    // цвета типов текста (BGR)
    private static int ColorInt(int r, int g, int b) => b + 256 * g + 65536 * r;

    /// <summary>
    /// Создаёт (или находит) 7 типов текстовых заметок аэродинамики:
    /// зелёный/оранжевый/красный (1 мм) и изумрудный/фиолетовый/розовый/чёрный (0,3 мм).
    /// Ключ словаря — цвет.
    /// </summary>
    public static Dictionary<int, TextNoteType> CreateAnnotationStyles(Document doc)
    {
        var styles = new Dictionary<int, TextNoteType>();
        var existing = new FilteredElementCollector(doc).OfClass(typeof(TextNoteType)).Cast<TextNoteType>().ToList();

        TextNoteType GetOrCreate(string name, string leaderSize, int color)
        {
            var found = existing.FirstOrDefault(t => t.Name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0);
            if (found != null)
                return found;
            var source = existing.FirstOrDefault();
            if (source == null)
                return null;
            var created = source.Duplicate(name) as TextNoteType;
            created.get_Parameter(BuiltInParameter.TEXT_FONT).Set(FontName);
            created.get_Parameter(BuiltInParameter.TEXT_SIZE).SetValueString(leaderSize);
            created.get_Parameter((BuiltInParameter)(-1006312)).Set(1.0);
            created.get_Parameter(BuiltInParameter.TEXT_BACKGROUND).Set(1);
            created.get_Parameter(BuiltInParameter.TEXT_COLOR).Set(color);
            return created;
        }

        // Ключи: 0 зелёный (начало), 1 оранжевый (конец), 2 красный, 3 изумрудный,
        // 4 фиолетовый, 5 розовый, 6 чёрный — совпадают с индексами WriterRevit.
        var green = GetOrCreate("Аэродинамика_Начало_Расчёта_Зелёный", Loc.Get("Unit_1mm"), ColorInt(52, 150, 36));
        var orange = GetOrCreate("Аэродинамика_Конец_Расчёта_Оранжевый", Loc.Get("Unit_1mm"), ColorInt(255, 102, 0));
        var red = GetOrCreate("Аэродинамика_Начало_Расчёта_Красный", Loc.Get("Unit_1mm"), ColorInt(255, 0, 0));
        var emerald = GetOrCreate("Аэродинамика_Начало_Расчёта_Изумрудный", Loc.Get("Unit_03mm"), ColorInt(15, 137, 116));
        var violet = GetOrCreate("Аэродинамика_Начало_Расчёта_Фиолетовый", Loc.Get("Unit_03mm"), ColorInt(139, 0, 255));
        var pink = GetOrCreate("Аэродинамика_Начало_Расчёта_Розовый", Loc.Get("Unit_03mm"), ColorInt(255, 20, 150));
        var black = GetOrCreate("Аэродинамика_Начало_Расчёта_Чёрный", Loc.Get("Unit_03mm"), ColorInt(0, 0, 0));

        var all = new[] { green, orange, red, emerald, violet, pink, black };
        for (var i = 0; i < all.Length; i++)
        {
            if (all[i] != null)
                styles[i] = all[i];
        }
        return styles;
    }

    /// <summary>Первый попавшийся воздуховод за соединителем (с обходом фитингов).</summary>
    public static CustomDuct GetNearestDuct(Element excluded, Connector connector)
    {
        if (connector == null)
            return null;
        var owner = connector.Owner;
        if (owner is Duct)
        {
            var duct = new DuctLoss(owner);
            duct.GetParameters();
            return duct;
        }
        if (owner is FlexDuct)
        {
            var duct = new FlexDuctLoss(owner);
            duct.GetParameters();
            return duct;
        }
        if (owner is FamilyInstance fi)
        {
            var refs = new List<Connector>();
            foreach (Connector c in fi.MEPModel.ConnectorManager.Connectors)
            {
                if (c.ConnectorType != ConnectorType.End)
                    continue;
                foreach (Connector r in c.AllRefs)
                {
                    if (r.ConnectorType == ConnectorType.End && !(r.Owner is DuctInsulation) &&
                        Ids.GetValue(r.Owner.Id) != Ids.GetValue(fi.Id))
                        refs.Add(r);
                }
            }
            return GetNearestDuct(excluded, refs);
        }
        return null;
    }

    /// <summary>Первый попавшийся воздуховод из списка соединителей.</summary>
    public static CustomDuct GetNearestDuct(Element excluded, List<Connector> connectors)
    {
        foreach (var connector in connectors)
        {
            var duct = GetNearestDuct(excluded, connector);
            if (duct != null)
                return duct;
        }
        return null;
    }

    public static string CreateKmsString(double kms, string reference)
    {
        if (string.IsNullOrEmpty(reference))
            return Math.Round(kms, 2).ToString("F15");
        return "+" + Math.Round(kms, 2).ToString("F15");
    }
}

/// <summary>Классификация семейств по типу фитинга.</summary>
public static class AeroFamilyClassifier
{
    public static bool IsBlower(this FamilyInstance fi)
    {
        var cat = fi.Document.Settings.Categories.get_Item(BuiltInCategory.OST_MechanicalEquipment);
        if (fi.Category == null || cat == null || Ids.GetValue(fi.Category.Id) != Ids.GetValue(cat.Id))
            return false;
        return (fi.Symbol?.Name ?? "").ToLowerInvariant().Contains(AeroConst.BlowerName);
    }

    public static bool IsDistributor(this FamilyInstance fi)
    {
        var cat = fi.Document.Settings.Categories.get_Item(BuiltInCategory.OST_DuctFitting);
        return fi.Category != null && cat != null && Ids.GetValue(fi.Category.Id) == Ids.GetValue(cat.Id);
    }

    public static bool IsCap(this FamilyInstance fi)
    {
        var cat = fi.Document.Settings.Categories.get_Item(BuiltInCategory.OST_DuctTerminal);
        if (fi.Category == null || cat == null || Ids.GetValue(fi.Category.Id) != Ids.GetValue(cat.Id))
            return false;
        return (fi.Symbol?.Name ?? "").ToLowerInvariant().Contains(Loc.Get("Aero_Plug"));
    }

    public static bool IsInset(this FamilyInstance fi)
    {
        var cat = fi.Document.Settings.Categories.get_Item(BuiltInCategory.OST_DuctTerminal);
        if (fi.Category == null || cat == null || Ids.GetValue(fi.Category.Id) != Ids.GetValue(cat.Id))
            return false;
        if (!(fi.Symbol?.Name ?? "").ToLowerInvariant().Contains(Loc.Get("Common_BranchConnection")))
            return false;
        var connectors = GetEndConnectors(fi);
        if (connectors.Count != 2)
            return false;
        var area0 = AreaOf(connectors[0]);
        var area1 = AreaOf(connectors[1]);
        return area0.IsAlmostEqualTo(area1) &&
               connectors[0].CoordinateSystem.BasisZ.IsAlmostEqualTo(-connectors[1].CoordinateSystem.BasisZ);
    }

    public static bool IsRoundTap(this FamilyInstance fi)
    {
        var name = (fi.Symbol?.Name ?? "").ToLowerInvariant();
        if (!name.Contains(Loc.Get("Aero_Bend")))
            return false;
        var connectors = GetEndConnectors(fi);
        return connectors.Count == 2 && connectors.All(c => c.Shape == ConnectorProfileType.Round);
    }

    public static bool IsRectangleTap(this FamilyInstance fi)
    {
        var name = (fi.Symbol?.Name ?? "").ToLowerInvariant();
        if (!name.Contains(Loc.Get("Aero_Bend")))
            return false;
        var connectors = GetEndConnectors(fi);
        return connectors.Count == 2 && connectors.All(c => c.Shape == ConnectorProfileType.Rectangular);
    }

    public static bool IsRectangleAdapter(this FamilyInstance fi)
    {
        var name = (fi.Symbol?.Name ?? "").ToLowerInvariant();
        if (!name.Contains(Loc.Get("Aero_Transition")))
            return false;
        var connectors = GetEndConnectors(fi);
        return connectors.Count == 2 && connectors.All(c => c.Shape == ConnectorProfileType.Rectangular);
    }

    public static bool IsRectangleRoundAdapter(this FamilyInstance fi)
    {
        var name = (fi.Symbol?.Name ?? "").ToLowerInvariant();
        if (!name.Contains(Loc.Get("Aero_Transition")))
            return false;
        var connectors = GetEndConnectors(fi);
        return connectors.Count == 2 &&
               connectors.Any(c => c.Shape == ConnectorProfileType.Rectangular) &&
               connectors.Any(c => c.Shape == ConnectorProfileType.Round);
    }

    public static bool IsRoundAdapter(this FamilyInstance fi)
    {
        var name = (fi.Symbol?.Name ?? "").ToLowerInvariant();
        if (!name.Contains(Loc.Get("Aero_Transition")))
            return false;
        var connectors = GetEndConnectors(fi);
        return connectors.Count == 2 && connectors.All(c => c.Shape == ConnectorProfileType.Round);
    }

    public static bool IsRoundValve(this FamilyInstance fi)
    {
        var name = (fi.Symbol?.Name ?? "").ToLowerInvariant();
        if (!name.Contains(Loc.Get("Aero_Valve")))
            return false;
        var connectors = GetEndConnectors(fi);
        return connectors.Any(c => c.Shape == ConnectorProfileType.Round);
    }

    public static bool IsRectangleValve(this FamilyInstance fi)
    {
        var name = (fi.Symbol?.Name ?? "").ToLowerInvariant();
        if (!name.Contains(Loc.Get("Aero_Valve")))
            return false;
        var connectors = GetEndConnectors(fi);
        return connectors.Any(c => c.Shape == ConnectorProfileType.Rectangular);
    }

    private static List<Connector> GetEndConnectors(FamilyInstance fi)
    {
        var result = new List<Connector>();
        if (fi.MEPModel?.ConnectorManager?.Connectors == null)
            return result;
        foreach (Connector c in fi.MEPModel.ConnectorManager.Connectors)
        {
            if (c.ConnectorType == ConnectorType.End)
                result.Add(c);
        }
        return result;
    }

    private static double AreaOf(Connector c) =>
        c.Shape == ConnectorProfileType.Round
            ? Math.PI * c.Radius * c.Radius
            : c.Width * c.Height;
}
