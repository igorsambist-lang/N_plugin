using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using NPlugin.Core.Documentation;
using NPlugin.Infrastructure;

namespace NPlugin.Services.Documentation.Dimensions;

internal sealed class MepRun
{
    public List<MEPCurve> Members { get; } = new List<MEPCurve>();
    public MEPCurve Representative { get; set; }
}

/// <summary>Connects straight, aligned and physically connected projected runs without merging independent nearby systems.</summary>
internal static class MepRunPlanner
{
    public static List<MepRun> Build(ViewPlan view, IEnumerable<MEPCurve> elements, SmartDimensionSettings settings, DimensionAnchor anchor)
    {
        var linear = Math.Max(1e-6, settings.LinearToleranceMm / 304.8);
        var visible = elements.Where(element => Axis(element, out _, out _, linear) && VisibleLength(view, element) > linear).ToDictionary(element => element.Id);
        var parent = visible.Keys.ToDictionary(id => id, id => id);
        var membersByRoot = visible.ToDictionary(item => item.Key, item => new List<MEPCurve> { item.Value });
        var cosine = Math.Cos(settings.AngularToleranceDegrees * Math.PI / 180);
        foreach (var element in visible.Values.OrderBy(element => Ids.GetValue(element.Id)))
        {
            foreach (var connected in Neighbors(element, visible, linear).OrderBy(item => Ids.GetValue(item.Id)))
            {
                if (!SameRun(element, connected, cosine, linear, anchor)) continue;
                var a = Find(element.Id);
                var b = Find(connected.Id);
                if (a == b || !membersByRoot[a].All(left => membersByRoot[b].All(right => SameRun(left, right, cosine, linear, anchor)))) continue;
                parent[b] = a;
                membersByRoot[a].AddRange(membersByRoot[b]);
                membersByRoot.Remove(b);
            }
        }
        return visible.Values.GroupBy(element => Find(element.Id)).Select(group =>
        {
            var members = group.OrderByDescending(element => VisibleLength(view, element)).ThenBy(element => Ids.GetValue(element.Id)).ToList();
            var result = new MepRun { Representative = members[0] };
            result.Members.AddRange(members);
            return result;
        }).ToList();

        ElementId Find(ElementId id)
        {
            while (parent[id] != id) { parent[id] = parent[parent[id]]; id = parent[id]; }
            return id;
        }
    }

    private static double VisibleLength(ViewPlan view, MEPCurve curve)
    {
        if (!(curve.Location is LocationCurve location) || !TagElementExtensions.TryGetVisibleAxis(view, location.Curve, out var start, out var end)) return 0;
        return new XYZ(end.X - start.X, end.Y - start.Y, 0).GetLength();
    }

    private static bool Axis(MEPCurve element, out XYZ point, out XYZ direction, double minProjection)
    {
        point = XYZ.Zero; direction = XYZ.Zero;
        if (!(element.Location is LocationCurve location) || !(location.Curve is Line line)) return false;
        point = line.GetEndPoint(0);
        var delta = line.GetEndPoint(1) - point;
        direction = new XYZ(delta.X, delta.Y, 0);
        if (direction.GetLength() <= minProjection) return false;
        direction = direction.Normalize();
        return true;
    }

    public static bool IsVerticalProjection(MEPCurve element, double linearToleranceFeet) => element.Location is LocationCurve location && location.Curve is Line line &&
        new XYZ(line.Direction.X, line.Direction.Y, 0).GetLength() * line.Length <= Math.Max(1e-6, linearToleranceFeet);

    private static bool SameRun(MEPCurve a, MEPCurve b, double cosine, double linear, DimensionAnchor anchor)
    {
        if (a.Category.Id != b.Category.Id || !Axis(a, out var pa, out var da, Math.Max(1e-6, linear)) || !Axis(b, out var pb, out var db, Math.Max(1e-6, linear))) return false;
        if (a.MEPSystem != null && b.MEPSystem != null && a.MEPSystem.Id != b.MEPSystem.Id) return false;
        if (Math.Abs(da.DotProduct(db)) < cosine || Math.Abs((pb - pa).DotProduct(XYZ.BasisZ.CrossProduct(da))) > linear ||
            Math.Abs((pa - pb).DotProduct(XYZ.BasisZ.CrossProduct(db))) > linear) return false;
        if (anchor == DimensionAnchor.Center) return true;
        var ca = a.GetConnectors().FirstOrDefault(c => c.ConnectorType == ConnectorType.End);
        var cb = b.GetConnectors().FirstOrDefault(c => c.ConnectorType == ConnectorType.End);
        if (ca == null || cb == null || ca.Shape != cb.Shape) return false;
        try
        {
            return ca.Shape == ConnectorProfileType.Round ? Math.Abs(ca.Radius - cb.Radius) <= linear :
                Math.Abs(ca.Width - cb.Width) <= linear && Math.Abs(ca.Height - cb.Height) <= linear;
        }
        catch { return false; }
    }

    private static IEnumerable<MEPCurve> Neighbors(MEPCurve start, Dictionary<ElementId, MEPCurve> visible, double linear)
    {
        var visited = new HashSet<ElementId> { start.Id };
        var queue = new Queue<Element>();
        foreach (var element in PhysicalNeighbors(start)) queue.Enqueue(element);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!visited.Add(current.Id)) continue;
            if (visible.TryGetValue(current.Id, out var result)) { yield return result; continue; }
            // Traverse two-port fittings and vertical members; branches are separate logical runs.
            var through = current is MEPCurve vertical && IsVerticalProjection(vertical, linear) || IsFitting(current);
            if (!through) continue;
            var neighbors = PhysicalNeighbors(current).ToList();
            // A tee with an open branch is still a branch, not a two-port fitting.
            if (neighbors.Count != 2 || current.GetConnectors().Count(c => c.ConnectorType == ConnectorType.End) != 2) continue;
            foreach (var element in neighbors) if (!visited.Contains(element.Id)) queue.Enqueue(element);
        }
    }

    private static bool IsFitting(Element element)
    {
        if (element.Category == null) return false;
        var category = (BuiltInCategory)(int)Ids.GetValue(element.Category.Id);
        return category == BuiltInCategory.OST_PipeFitting || category == BuiltInCategory.OST_DuctFitting || category == BuiltInCategory.OST_CableTrayFitting || category == BuiltInCategory.OST_ConduitFitting;
    }

    private static IEnumerable<Element> PhysicalNeighbors(Element element)
    {
        var result = new Dictionary<ElementId, Element>();
        try
        {
            foreach (var connector in element.GetConnectors().Where(c => c.ConnectorType == ConnectorType.End && c.IsConnected))
            foreach (Connector other in connector.AllRefs)
                if (other.Owner != null && other.Owner.Id != element.Id && other.ConnectorType == ConnectorType.End && other.Domain == connector.Domain && connector.IsConnectedTo(other))
                    result[other.Owner.Id] = other.Owner;
        }
        catch (Exception ex) { NPlugin.Core.Log.Warn("SmartDimension connector " + Ids.GetValue(element.Id) + ": " + ex.Message); }
        return result.Values;
    }
}
