using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI.Selection;

namespace NPlugin.Infrastructure;

public sealed class MepSelectionFilter : ISelectionFilter
{
    public bool AllowElement(Element elem) => MepGeometry.GetConnectors(elem).Count > 0;
    public bool AllowReference(Reference reference, XYZ position) => true;
}

public sealed class MepAxis
{
    public Element Element { get; set; }
    public Connector Connector { get; set; }
    public XYZ Origin { get; set; }
    public XYZ Direction { get; set; }
    public bool IsVertical => Math.Abs(Direction.Normalize().DotProduct(XYZ.BasisZ)) > 0.9999;
}

public static class MepGeometry
{
    private const double Epsilon = 1e-8;

    public static List<Connector> GetConnectors(Element element)
    {
        ConnectorManager manager = null;
        if (element is MEPCurve curve)
            manager = curve.ConnectorManager;
        else if (element is FamilyInstance instance)
            manager = instance.MEPModel?.ConnectorManager;

        if (manager?.Connectors == null)
            return new List<Connector>();
        return manager.Connectors.Cast<Connector>().Where(c => c != null).ToList();
    }

    public static Connector NearestConnector(Element element, XYZ point, bool freeOnly = false)
    {
        return GetConnectors(element)
            .Where(c => !freeOnly || !c.IsConnected)
            .OrderBy(c => point == null ? 0 : c.Origin.DistanceTo(point))
            .FirstOrDefault();
    }

    public static MepAxis GetAxis(Document document, Reference reference)
    {
        var element = reference?.ElementId == null || document == null ? null : document.GetElement(reference.ElementId);
        return GetAxis(element, reference?.GlobalPoint);
    }

    public static MepAxis GetAxis(Element element, XYZ pickPoint)
    {
        if (element == null)
            return null;

        var connector = NearestConnector(element, pickPoint);
        if (element is MEPCurve curve && curve.Location is LocationCurve location)
        {
            var line = location.Curve as Line;
            if (line != null)
            {
                var direction = (line.GetEndPoint(1) - line.GetEndPoint(0)).Normalize();
                return new MepAxis
                {
                    Element = element,
                    Connector = connector,
                    Origin = line.GetEndPoint(0),
                    Direction = direction
                };
            }
        }

        if (connector == null)
            return null;
        var connectorDirection = connector.CoordinateSystem.BasisZ;
        if (connectorDirection.GetLength() < Epsilon)
            return null;
        return new MepAxis
        {
            Element = element,
            Connector = connector,
            Origin = connector.Origin,
            Direction = connectorDirection.Normalize()
        };
    }

    public static XYZ AlignmentDelta(MepAxis reference, MepAxis target)
    {
        var p = reference.Origin;
        var q = target.Origin;
        var r = reference.Direction.Normalize();
        var s = target.Direction.Normalize();
        var cross = r.CrossProduct(s);
        XYZ delta;
        if (cross.GetLength() < Epsilon)
        {
            var between = p - q;
            delta = between - s.Multiply(between.DotProduct(s));
        }
        else
        {
            var w = q - p;
            var rr = r.DotProduct(r);
            var ss = s.DotProduct(s);
            var rs = r.DotProduct(s);
            var wr = w.DotProduct(r);
            var ws = w.DotProduct(s);
            var denominator = rr * ss - rs * rs;
            if (Math.Abs(denominator) < Epsilon)
                throw new InvalidOperationException("Не удалось сопоставить оси MEP-элементов.");
            var t = (ws * rs - wr * ss) / denominator;
            var u = (wr * rs - ws * rr) / denominator;
            var referencePoint = p + r.Multiply(t);
            var targetPoint = q + s.Multiply(u);
            delta = referencePoint - targetPoint;
        }

        if (target.IsVertical)
            delta = new XYZ(delta.X, delta.Y, 0);
        return delta;
    }

    public static XYZ ElevationAlignmentDelta(MepAxis reference, MepAxis target)
    {
        var p = reference.Origin;
        var q = target.Origin;
        var r = reference.Direction.Normalize();
        var s = target.Direction.Normalize();
        var r2 = new XYZ(r.X, r.Y, 0);
        var s2 = new XYZ(s.X, s.Y, 0);
        if (r2.GetLength() < Epsilon || s2.GetLength() < Epsilon)
            return XYZ.Zero;

        var denominator = Cross2(r2, s2);
        if (Math.Abs(denominator) > Epsilon)
        {
            var w = q - p;
            var t = Cross2(w, s2) / denominator;
            var u = Cross2(w, r2) / denominator;
            var dz = p.Z + t * r.Z - q.Z - u * s.Z;
            return new XYZ(0, 0, dz);
        }

        var offset = q - p;
        if (Math.Abs(Cross2(offset, r2)) > 0.0001)
            throw new InvalidOperationException("Направления элементов параллельны и не пересекаются.");
        if (Math.Abs(r.Z - s.Z) > 0.0001)
            throw new InvalidOperationException("Для параллельных проекций с разным уклоном высоту определить нельзя.");
        return new XYZ(0, 0, p.Z - q.Z);
    }

    public static List<ElementId> ConnectedBranch(Element root, Connector pivot, bool includeLongitudinal)
    {
        var result = new List<ElementId>();
        var seen = new HashSet<long>();
        var excluded = new HashSet<long>();
        if (!includeLongitudinal && pivot != null)
        {
            foreach (Connector other in pivot.AllRefs)
            {
                if (other?.Owner != null && other.Owner.Id != root.Id)
                    excluded.Add(Ids.GetValue(other.Owner.Id));
            }
        }

        var queue = new Queue<Element>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            var id = Ids.GetValue(current.Id);
            if (!seen.Add(id))
                continue;
            result.Add(current.Id);
            foreach (var connector in GetConnectors(current))
            {
                foreach (Connector other in connector.AllRefs)
                {
                    if (other?.Owner == null || other.Owner.Id == current.Id)
                        continue;
                    if (!(other.Owner is MEPCurve) && !(other.Owner is FamilyInstance))
                        continue;
                    if (other.ConnectorType == ConnectorType.Logical ||
                        other.ConnectorType == ConnectorType.Reference ||
                        other.ConnectorType == ConnectorType.NodeReference)
                        continue;
                    var otherId = Ids.GetValue(other.Owner.Id);
                    if (!seen.Contains(otherId) && !excluded.Contains(otherId))
                        queue.Enqueue(other.Owner);
                }
            }
        }

        return result;
    }

    private static double Cross2(XYZ a, XYZ b) => a.X * b.Y - a.Y * b.X;
}
