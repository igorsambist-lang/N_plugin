using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Mechanical;

namespace NPlugin.Infrastructure;

/// <summary>
/// Сбор пространственных элементов. Room/Space — не нативные типы Revit: OfClass(typeof(Room))
/// бросает ArgumentException; корректен отбор по категориям OST_Rooms/OST_Spaces.
/// </summary>
public static class SpatialCollector
{
    public static List<Room> Rooms(Document doc)
    {
        return new FilteredElementCollector(doc)
            .OfCategory(BuiltInCategory.OST_Rooms)
            .Cast<Room>()
            .ToList();
    }

    public static List<Space> Spaces(Document doc)
    {
        return new FilteredElementCollector(doc)
            .OfCategory(BuiltInCategory.OST_MEPSpaces)
            .Cast<Space>()
            .ToList();
    }

    public static int TopographyCount(Document doc)
    {
        return new FilteredElementCollector(doc)
            .OfCategory(BuiltInCategory.OST_Topography)
            .GetElementCount();
    }
}
