using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using NPlugin.Core.Geometry;
using NPlugin.Infrastructure;
using NPlugin.UI.ViewModels;
using NPlugin.UI.Views;
using OperationCanceledException = Autodesk.Revit.Exceptions.OperationCanceledException;

namespace NPlugin.Services;

public class ClashBypassService
{
    public void Execute(UIDocument uidoc)
    {
        var window = new ClashBypassWindow();
        if (window.ShowDialog() != true)
            return;
        var settings = window.Settings;

        try
        {
            var curves = uidoc.Selection.GetElementIds()
                .Select(id => uidoc.Document.GetElement(id) as MEPCurve)
                .Where(c => c?.Location is LocationCurve lc && lc.Curve is Line)
                .ToList();
            if (curves.Count == 0)
            {
                curves = uidoc.Selection.PickObjects(ObjectType.Element, new MepCurveSelectionFilter(),
                        "Выберите изменяемые трубы, воздуховоды, лотки или короба и нажмите «Готово»")
                    .Select(r => uidoc.Document.GetElement(r.ElementId) as MEPCurve).Where(c => c != null).ToList();
            }
            if (curves.Count == 0)
                throw new InvalidOperationException("Прямые MEP-кривые не выбраны.");

            var changedIds = new HashSet<ElementId>(curves.Select(c => c.Id));
            var obstacles = uidoc.Selection.PickObjects(ObjectType.Element,
                    "Выберите элементы, которые нужно обойти, и нажмите «Готово»")
                .Select(r => uidoc.Document.GetElement(r.ElementId))
                .Where(e => e != null && !changedIds.Contains(e.Id))
                .ToList();
            if (obstacles.Count == 0)
                throw new InvalidOperationException("Препятствия не выбраны.");

            var completed = 0;
            var errors = new List<string>();
            foreach (var curve in curves)
            {
                using (var tx = new Transaction(uidoc.Document, "N Plugin — обход пересечений"))
                {
                    tx.Start();
                    try
                    {
                        BypassCurve(uidoc.Document, curve, obstacles, settings);
                        if (tx.Commit() != TransactionStatus.Committed)
                            throw new InvalidOperationException("Revit отменил построение обхода.");
                        completed++;
                    }
                    catch (Exception ex)
                    {
                        if (tx.HasStarted()) tx.RollBack();
                        errors.Add(Ids.GetValue(curve.Id) + ": " + ex.Message);
                    }
                }
            }

            var message = $"Обходов построено: {completed} из {curves.Count}.";
            if (errors.Count > 0)
                message += "\n\n" + string.Join("\n", errors.Take(12));
            TaskDialog.Show("N Plugin — обход пересечений", message);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            TaskDialog.Show("N Plugin — обход пересечений", ex.Message);
        }
    }

    private static void BypassCurve(Document doc, MEPCurve curve, IList<Element> obstacles, ClashBypassSettings settings)
    {
        if (!(curve.Location is LocationCurve location) || !(location.Curve is Line line))
            throw new InvalidOperationException("Поддерживаются только прямые MEP-кривые.");

        var p0 = line.GetEndPoint(0);
        var p1 = line.GetEndPoint(1);
        var radius = GetRadius(curve);
        var clearance = settings.ClearanceMillimeters / 304.8;
        var side = ToXyz(BypassPlanner.GetSideDirection(ToPoint(p1 - p0), settings.Direction == "Right"));
        if (settings.Direction == "Down")
            side = XYZ.BasisZ.Negate();
        else if (settings.Direction == "Up")
            side = XYZ.BasisZ;

        var boxes = obstacles
            .Select(o => o.get_BoundingBox(null))
            .Where(b => b != null)
            .Select(b => new BypassBox { Min = ToPoint(b.Min), Max = ToPoint(b.Max) })
            .ToList();

        if (!BypassPlanner.TryPlan(ToPoint(p0), ToPoint(p1), radius, clearance, boxes, ToPoint(side),
                settings.AngleDegrees, out var plan, out var error))
        {
            throw new InvalidOperationException(LocalizePlanError(error));
        }

        var points = plan.Points.Select(ToXyz).ToArray();

        // Запоминаем соседние элементы на обоих концах до изменения геометрии и отсоединяем их.
        var upstream = CaptureEndConnections(curve, p0);
        var downstream = CaptureEndConnections(curve, p1);
        DisconnectEnds(curve);

        var segments = new List<MEPCurve> { curve };
        for (var i = 1; i < points.Length - 1; i++)
        {
            var copyId = ElementTransformUtils.CopyElement(doc, curve.Id, XYZ.Zero).FirstOrDefault();
            var copy = copyId == null ? null : doc.GetElement(copyId) as MEPCurve;
            if (copy == null)
                throw new InvalidOperationException("Не удалось скопировать MEP-кривую.");
            segments.Add(copy);
        }

        for (var i = 0; i < segments.Count; i++)
        {
            if (!(segments[i].Location is LocationCurve segmentLocation))
                throw new InvalidOperationException("Не удалось изменить геометрию MEP-кривой.");
            segmentLocation.Curve = Line.CreateBound(points[i], points[i + 1]);
        }
        doc.Regenerate();

        for (var i = 0; i < segments.Count - 1; i++)
            JoinAt(doc, segments[i], segments[i + 1], points[i + 1]);

        RestoreEndConnections(doc, segments[0], p0, upstream);
        RestoreEndConnections(doc, segments[segments.Count - 1], p1, downstream);
        doc.Regenerate();
    }

    private static List<Element> CaptureEndConnections(MEPCurve curve, XYZ point)
    {
        var result = new List<Element>();
        foreach (var connector in MepGeometry.GetConnectors(curve))
        {
            if (connector.Origin.DistanceTo(point) > 0.05)
                continue;
            foreach (Connector other in connector.AllRefs)
            {
                if (other?.Owner != null && other.Owner.Id != curve.Id && !result.Contains(other.Owner))
                    result.Add(other.Owner);
            }
        }
        return result;
    }

    private static void DisconnectEnds(MEPCurve curve)
    {
        foreach (var connector in MepGeometry.GetConnectors(curve))
        {
            foreach (Connector other in connector.AllRefs.Cast<Connector>().ToList())
            {
                if (other?.Owner != null && other.Owner.Id != curve.Id && connector.IsConnected)
                {
                    try { connector.DisconnectFrom(other); } catch { }
                }
            }
        }
    }

    private static void RestoreEndConnections(Document doc, MEPCurve segment, XYZ point, IEnumerable<Element> neighbors)
    {
        var segmentConnector = MepGeometry.NearestConnector(segment, point, false);
        if (segmentConnector == null)
            return;

        foreach (var owner in neighbors)
        {
            var target = MepGeometry.NearestConnector(owner, segmentConnector.Origin, true)
                         ?? MepGeometry.NearestConnector(owner, segmentConnector.Origin, false);
            if (target == null || target.IsConnected || segmentConnector.IsConnected)
                continue;
            try
            {
                if (segmentConnector.Origin.DistanceTo(target.Origin) < 0.02)
                    segmentConnector.ConnectTo(target);
            }
            catch (Exception ex)
            {
                NPlugin.Core.Log.Warn("Bypass reconnect: " + ex.Message);
            }
        }
    }

    private static void JoinAt(Document doc, MEPCurve left, MEPCurve right, XYZ point)
    {
        var first = MepGeometry.NearestConnector(left, point, true) ?? MepGeometry.NearestConnector(left, point, false);
        var second = MepGeometry.NearestConnector(right, point, true) ?? MepGeometry.NearestConnector(right, point, false);
        if (first == null || second == null)
            throw new InvalidOperationException("Не найдены коннекторы обходного сегмента.");
        if (first.IsConnected && second.IsConnected)
            return;

        try
        {
            doc.Create.NewElbowFitting(first, second);
        }
        catch
        {
            if (!first.IsConnected && !second.IsConnected)
                first.ConnectTo(second);
        }
    }

    private static string LocalizePlanError(string error)
    {
        switch (error)
        {
            case "no-intersection":
                return "Трасса не пересекает выбранные препятствия.";
            case "insufficient-length":
                return "Рядом с пересечением недостаточно места для обхода. Уменьшите зазор или увеличьте угол.";
            default:
                return "Не удалось рассчитать геометрию обхода.";
        }
    }

    private static Point3 ToPoint(XYZ v) => new Point3(v.X, v.Y, v.Z);
    private static XYZ ToXyz(Point3 v) => new XYZ(v.X, v.Y, v.Z);

    private static double GetRadius(MEPCurve curve)
    {
        double radius = 0.05;
        foreach (var connector in MepGeometry.GetConnectors(curve))
        {
            try { radius = Math.Max(radius, connector.Radius); } catch { }
            try { radius = Math.Max(radius, Math.Max(connector.Width, connector.Height) * 0.5); } catch { }
        }
        return radius;
    }

    private sealed class MepCurveSelectionFilter : ISelectionFilter
    {
        public bool AllowElement(Element elem) => elem is MEPCurve curve && curve.Location is LocationCurve location && location.Curve is Line;
        public bool AllowReference(Reference reference, XYZ position) => true;
    }
}
