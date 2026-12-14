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
