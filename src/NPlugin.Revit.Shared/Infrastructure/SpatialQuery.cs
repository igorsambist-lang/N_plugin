using System;
using System.Collections.Generic;
using NPlugin.Core.HeatLoss.Rules;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;

namespace NPlugin.Infrastructure;

/// <summary>Пространственные запросы: поиск помещения, содержащего точку (с фильтром по огибающим).</summary>
public static class SpatialQuery
{
    /// <summary>Первое помещение на том же уровне, содержащее точку; exclude — обычно текущее помещение.</summary>
    public static Room FindRoom(IEnumerable<Room> rooms, Room exclude, XYZ point)
    {
        foreach (var room in rooms)
        {
            if (exclude != null && room.Id == exclude.Id)
                continue;
            if (exclude != null && room.LevelId != exclude.LevelId)
                continue;

            var box = room.get_BoundingBox(null);
            if (box == null || !Contains(box, point))
                continue;

            try
            {
                if (room.IsPointInRoom(point))
                    return room;
            }
            catch
            {
                // незамкнутые помещения — пропускаем
            }
        }

        return null;
    }

    /// <summary>Помещение любого уровня, содержащее точку (поиск «снизу/сбоку» для грунта).</summary>
    public static Room FindRoomAnyLevel(IEnumerable<Room> rooms, XYZ point)
    {
        foreach (var room in rooms)
        {
            var box = room.get_BoundingBox(null);
            if (box == null || !Contains(box, point))
                continue;

            try
            {
                if (room.IsPointInRoom(point))
                    return room;
            }
            catch
            {
                // незамкнутые помещения — пропускаем
            }
        }

        return null;
    }

    private static bool Contains(BoundingBoxXYZ box, XYZ point)
    {
        return point.X >= box.Min.X && point.X <= box.Max.X
            && point.Y >= box.Min.Y && point.Y <= box.Max.Y
            && point.Z >= box.Min.Z - 1.0 && point.Z <= box.Max.Z + 1.0;
    }

    /// <summary>Внешний контур помещения/пространства в плане (XY, координаты документа); пустой список — нет границ.</summary>
    public static List<(double X, double Y)> OuterPolygon(SpatialElement room)
    {
        var polygon = new List<(double X, double Y)>();
        try
        {
            var boundary = room.GetBoundarySegments(new SpatialElementBoundaryOptions
            {
                SpatialElementBoundaryLocation = SpatialElementBoundaryLocation.Center,
            });
            if (boundary == null)
                return polygon;

            var outerArea = -1.0;
            foreach (var loop in boundary)
            {
                var points = new List<(double X, double Y)>();
                foreach (var segment in loop)
                {
                    foreach (var p in segment.GetCurve().Tessellate())
                        points.Add((p.X, p.Y));
                }

                var area = PolygonArea.Shoelace(points);
                if (area > outerArea)
                {
                    outerArea = area;
                    polygon = points;
                }
            }
        }
        catch
        {
            // границы недоступны
        }

        return polygon;
    }

    /// <summary>Ray casting: точка внутри многоугольника (план, XY).</summary>
    public static bool PointInPolygonXY(IReadOnlyList<(double X, double Y)> polygon, double x, double y)
    {
        var inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var pi = polygon[i];
            var pj = polygon[j];
            if ((pi.Y > y) != (pj.Y > y)
                && x < (pj.X - pi.X) * (y - pi.Y) / (pj.Y - pi.Y) + pi.X)
            {
                inside = !inside;
            }
        }

        return inside;
    }
}
