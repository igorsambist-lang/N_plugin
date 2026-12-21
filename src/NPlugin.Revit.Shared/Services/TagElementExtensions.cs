using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;

namespace NPlugin.Services;

/// <summary>
/// Геометрические и Revit-утилиты для маркировки на виде.
/// Порт функционала "Маркировать на виде" (TagSolver).
/// </summary>
public static class TagElementExtensions
{
    public const double MinDuctSectionLength = 0.65616797900262467; // 200 мм в футах
    private const double MinSegmentGap = 0.49212598425196846;       // 150 мм в футах

    /// <summary>Создаёт марку элементу в заданной точке вида.</summary>
    public static IndependentTag PlaceTagType(this Element element, View view, ElementId tagSymbolId,
        XYZ point, bool withLeader)
    {
        var doc = element.Document;
        if (point == null)
            return null;

        var tag = IndependentTag.Create(doc, tagSymbolId, view.Id, new Reference(element),
            false, TagOrientation.Horizontal, point);
        tag.LeaderEndCondition = LeaderEndCondition.Free;
        tag.HasLeader = withLeader;
        if (withLeader)
            tag.SetLeaderEnd(new Reference(element), point);
        return tag;
    }

    /// <summary>Точка размещения марки: точка вставки, середина кривой или центр габарита.</summary>
    public static XYZ GetLocationPoint(this Element element)
    {
        if (element == null)
            throw new ArgumentNullException(nameof(element));

        var location = element.Location;
        if (location is LocationCurve locationCurve)
            return locationCurve.Curve.Evaluate(0.5, true);

        if (location != null && location is LocationPoint locationPoint)
            return locationPoint.Point;

        var box = element.get_BoundingBox(null);
        if (box == null)
            return null;
        return (box.Min + box.Max) * 0.5;
    }

    internal static bool TryGetVisibleAxis(View view, Curve curve, out XYZ start, out XYZ end)
    {
        start = curve.GetEndPoint(0);
        end = curve.GetEndPoint(1);
        if (view is ViewPlan plan && curve is Line) return new Documentation.PlanCropGeometry(plan).ClipAxis(ref start, ref end);
        if (!(view is View3D view3D) || !view3D.IsSectionBoxActive || !(curve is Line)) return true;
        var box = view3D.GetSectionBox();
        var a = box.Transform.Inverse.OfPoint(start);
        var b = box.Transform.Inverse.OfPoint(end);
        var lower = 0.0;
        var upper = 1.0;
        var begins = new[] { a.X, a.Y, a.Z };
        var ends = new[] { b.X, b.Y, b.Z };
        var mins = new[] { box.Min.X, box.Min.Y, box.Min.Z };
        var maxs = new[] { box.Max.X, box.Max.Y, box.Max.Z };
        for (var axis = 0; axis < 3; axis++)
        {
            var delta = ends[axis] - begins[axis];
            if (Math.Abs(delta) < 1e-9)
            {
                if (begins[axis] < mins[axis] || begins[axis] > maxs[axis]) return false;
                continue;
            }
            var first = (mins[axis] - begins[axis]) / delta;
            var second = (maxs[axis] - begins[axis]) / delta;
            lower = Math.Max(lower, Math.Min(first, second));
            upper = Math.Min(upper, Math.Max(first, second));
            if (lower > upper) return false;
        }
        var direction = end - start;
        end = start + direction * upper;
        start += direction * lower;
        return true;
    }

    internal static bool IsPointWithinSection(View view, XYZ point)
    {
        if (point == null) return false;
        if (view is ViewPlan plan) return new Documentation.PlanCropGeometry(plan).AcceptsAnchor(point);
        if (!(view is View3D view3D) || !view3D.IsSectionBoxActive) return true;
        var box = view3D.GetSectionBox();
        var local = box.Transform.Inverse.OfPoint(point);
        return local.X >= box.Min.X && local.X <= box.Max.X && local.Y >= box.Min.Y && local.Y <= box.Max.Y &&
            local.Z >= box.Min.Z && local.Z <= box.Max.Z;
    }

    internal static XYZ GetVisibleLocationPoint(this Element element, View view)
    {
        if (element.Location is LocationCurve location && location.Curve is Line)
            return TryGetVisibleAxis(view, location.Curve, out var start, out var end) ? (start + end) * 0.5 : null;
        var point = element.GetLocationPoint();
        return IsPointWithinSection(view, point) ? point : null;
    }
    /// <summary>True, если осевой линия элемента вертикальна (|X| &lt; 0.1 и |Y| &lt; 0.1 по направлению).</summary>
    public static bool IsVertical(this Element element)
    {
        if (!(element.Location is LocationCurve locationCurve))
            return false;

        var direction = (locationCurve.Curve.GetEndPoint(1) - locationCurve.Curve.GetEndPoint(0)).Normalize();
        return Math.Abs(direction.X) < 0.1 && Math.Abs(direction.Y) < 0.1;
    }

    public static double GetLengthOfElement(this Element element)
    {
        if (!(element.Location is LocationCurve locationCurve))
            return 0.0;
        return locationCurve.Curve.Length;
    }

    /// <summary>Воздуховод с осевой линией длиннее 200 мм.</summary>
    public static bool IsDuctAppropriate(this Element element)
    {
        return element is Duct duct && duct.GetLengthOfElement() > MinDuctSectionLength;
    }

    /// <summary>Соединители элемента (у MEPCurve и семейств с MEPModel).</summary>
    public static List<Connector> GetConnectors(this Element element, Func<Connector, bool> predicate = null)
    {
        ConnectorSet connectorSet = null;
        if (element is MEPCurve mepCurve)
            connectorSet = mepCurve.ConnectorManager?.Connectors;
        else if (element is FamilyInstance family)
            connectorSet = family.MEPModel?.ConnectorManager?.Connectors;

        if (connectorSet == null)
            return new List<Connector>();

        var result = connectorSet.Cast<Connector>();
        if (predicate != null)
            result = result.Where(predicate);
        return result.ToList();
    }

    /// <summary>Соединители HVAC-домена, не принадлежащие изоляции или системе.</summary>
    public static List<Connector> GetHvacConnectors(this ConnectorManager manager)
    {
        return manager.Connectors
            .Cast<Connector>()
            .Where(c => c.Domain == Domain.DomainHvac
                && !(c.Owner is InsulationLiningBase)
                && !(c.Owner is MEPSystem))
            .ToList();
    }

    /// <summary>Элементы, подключённые к соединителю (физические соединения, без изоляции и систем).</summary>
    public static List<Element> GetConnectedHvacElements(this Connector connector, Func<ElementId, bool> predicate = null)
    {
        return connector.AllRefs
            .Cast<Connector>()
            .Where(c => c.Domain == Domain.DomainHvac
                && !(c.Owner is InsulationLiningBase)
                && !(c.Owner is MEPSystem))
            .Where(c => predicate == null || predicate(c.Owner.Id))
            .Select(c => c.Owner)
            .ToList();
    }

    public static double MinGapBetweenSegments() => MinSegmentGap;
}
