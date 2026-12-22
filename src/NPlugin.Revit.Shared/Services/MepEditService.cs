using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using NPlugin.Infrastructure;
using NPlugin.UI.Views;
using OperationCanceledException = Autodesk.Revit.Exceptions.OperationCanceledException;

namespace NPlugin.Services;

public class MepEditService
{
    public void ConnectConnectors(UIDocument uidoc)
    {
        while (true)
        {
            try
            {
                var sourceReference = uidoc.Selection.PickObject(ObjectType.Element, new MepSelectionFilter(),
                    "Выберите присоединяемый элемент");
                var targetReference = uidoc.Selection.PickObject(ObjectType.Element, new MepSelectionFilter(),
                    "Выберите элемент, к которому присоединить");
                if (sourceReference.ElementId == targetReference.ElementId)
                    throw new InvalidOperationException("Выберите два разных MEP-элемента.");

                var doc = uidoc.Document;
                var source = doc.GetElement(sourceReference.ElementId);
                var target = doc.GetElement(targetReference.ElementId);
                var sourceConnector = MepGeometry.NearestConnector(source, sourceReference.GlobalPoint, true);
                var targetConnector = MepGeometry.NearestConnector(target, targetReference.GlobalPoint, true);
                if (sourceConnector == null || targetConnector == null)
                    throw new InvalidOperationException("У выбранных элементов нет свободных коннекторов.");

                using (var tx = new Transaction(doc, "N Plugin — соединить коннекторы"))
                {
                    tx.Start();
                    try
                    {
                        var existingConnections = CaptureConnections(new[] { source, target });
                        AlignConnector(doc, source, sourceConnector, targetConnector);
                        doc.Regenerate();
                        sourceConnector.ConnectTo(targetConnector);
                        doc.Regenerate();
                        VerifyConnections(doc, existingConnections);
                        if (!sourceConnector.IsConnectedTo(targetConnector)) throw new InvalidOperationException("Коннекторы не соединены.");
                        if (tx.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Revit отменил соединение.");
                    }
                    catch
                    {
                        if (tx.HasStarted())
                            tx.RollBack();
                        throw;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                TaskDialog.Show("N Plugin — соединить коннекторы", ex.Message);
            }
        }
    }

    public void Rotate(UIDocument uidoc)
    {
        try
        {
            Element root;
            var selected = uidoc.Selection.GetElementIds().ToList();
            if (selected.Count == 1 && MepGeometry.GetConnectors(uidoc.Document.GetElement(selected[0])).Count > 0)
                root = uidoc.Document.GetElement(selected[0]);
            else
                root = uidoc.Document.GetElement(uidoc.Selection.PickObject(ObjectType.Element, new MepSelectionFilter(),
                    "Выберите элемент для вращения").ElementId);

            var pivotReference = uidoc.Selection.PickObject(ObjectType.Element, new MepSelectionFilter(),
                "Выберите элемент рядом с коннектором — центром вращения");
            var pivotOwner = uidoc.Document.GetElement(pivotReference.ElementId);
            var pivot = MepGeometry.NearestConnector(pivotOwner, pivotReference.GlobalPoint);
            if (pivot == null)
                throw new InvalidOperationException("Не удалось определить коннектор — центр вращения.");
            var rootPivot = MepGeometry.NearestConnector(root, pivot.Origin) ?? pivot;
            var direction = pivot.CoordinateSystem.BasisZ.Normalize();
            var axis = Line.CreateBound(pivot.Origin, pivot.Origin + direction);
            var doc = uidoc.Document;
            var rotated = false;

            using (var group = new TransactionGroup(doc, "N Plugin — вращение MEP"))
            {
                group.Start();
                var window = new MepRotationWindow();
                window.RotateRequested += (angle, clockwise, connected, longitudinal) =>
                {
                    try
                    {
                        using (var tx = new Transaction(doc, "N Plugin — вращение MEP"))
                        {
                            tx.Start();
                            var ids = connected
                                ? MepGeometry.ConnectedBranch(root, rootPivot, longitudinal)
                                : new List<ElementId> { root.Id };
                            var existingConnections = CaptureConnections(ids.Select(id => doc.GetElement(id)));
                            ElementTransformUtils.RotateElements(doc, ids, axis,
                                (clockwise ? -1 : 1) * angle * Math.PI / 180.0);
                            doc.Regenerate();
                            VerifyConnections(doc, existingConnections);
                            if (tx.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Revit отменил вращение.");
                            rotated = true;
                            window.HasChanges = true;
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Windows.MessageBox.Show(ex.Message, "N Plugin — вращение MEP",
                            System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                    }
                };
                window.ShowDialog();
                if (window.Accepted && rotated)
                    group.Assimilate();
                else
                    group.RollBack();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            TaskDialog.Show("N Plugin — вращение MEP", ex.Message);
        }
    }

    public void Align(UIDocument uidoc, bool byElevation)
    {
        while (true)
        {
            try
            {
                var reference = uidoc.Selection.PickObject(ObjectType.Element, new MepSelectionFilter(),
                    "Выберите опорный MEP-элемент");
                var targetReference = uidoc.Selection.PickObject(ObjectType.Element, new MepSelectionFilter(),
                    byElevation ? "Выберите элемент для выравнивания по высоте" : "Выберите выравниваемый MEP-элемент");
                if (reference.ElementId == targetReference.ElementId)
                    throw new InvalidOperationException("Выберите два разных MEP-элемента.");
                var referenceAxis = MepGeometry.GetAxis(uidoc.Document, reference);
                var targetAxis = MepGeometry.GetAxis(uidoc.Document, targetReference);
                if (referenceAxis == null || targetAxis == null)
                    throw new InvalidOperationException("Не удалось определить оси MEP-элементов.");
                var delta = byElevation
                    ? MepGeometry.ElevationAlignmentDelta(referenceAxis, targetAxis)
                    : MepGeometry.AlignmentDelta(referenceAxis, targetAxis);
                if (delta.GetLength() < 0.000001)
                    continue;

                using (var tx = new Transaction(uidoc.Document,
                           byElevation ? "N Plugin — выровнять по высоте" : "N Plugin — выровнять MEP"))
                {
                    tx.Start();
                    var existingConnections = CaptureConnections(new[] { uidoc.Document.GetElement(targetReference.ElementId) });
                    ElementTransformUtils.MoveElement(uidoc.Document, targetReference.ElementId, delta);
                    uidoc.Document.Regenerate();
                    VerifyConnections(uidoc.Document, existingConnections);
                    if (tx.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Revit отменил выравнивание.");
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                TaskDialog.Show(byElevation ? "N Plugin — выровнять по высоте" : "N Plugin — выровнять MEP", ex.Message);
            }
        }
    }

    private static List<(ElementId Owner, int Connector, ElementId OtherOwner, int OtherConnector)> CaptureConnections(IEnumerable<Element> elements)
    {
        var result = new List<(ElementId, int, ElementId, int)>();
        foreach (var element in elements.Where(element => element != null))
        foreach (var connector in MepGeometry.GetConnectors(element))
        {
            if (connector.ConnectorType == ConnectorType.Logical || !connector.IsConnected) continue;
            foreach (Connector other in connector.AllRefs)
            {
                if (other?.Owner == null || other.Owner.Id == element.Id || other.ConnectorType == ConnectorType.Logical ||
                    (!(other.Owner is MEPCurve) && !(other.Owner is FamilyInstance))) continue;
                if (connector.IsConnectedTo(other)) result.Add((element.Id, connector.Id, other.Owner.Id, other.Id));
            }
        }
        return result;
    }

    private static void VerifyConnections(Document doc, IEnumerable<(ElementId Owner, int Connector, ElementId OtherOwner, int OtherConnector)> connections)
    {
        foreach (var connection in connections)
        {
            var first = MepGeometry.GetConnectors(doc.GetElement(connection.Owner)).FirstOrDefault(c => c.Id == connection.Connector);
            var second = MepGeometry.GetConnectors(doc.GetElement(connection.OtherOwner)).FirstOrDefault(c => c.Id == connection.OtherConnector);
            if (first == null || second == null || !first.IsConnectedTo(second))
                throw new InvalidOperationException("Операция разрывает существующее соединение элементов " + Ids.GetValue(connection.Owner) + " и " + Ids.GetValue(connection.OtherOwner) + ". Изменения отменены.");
        }
    }

    private static void AlignConnector(Document doc, Element source, Connector sourceConnector, Connector targetConnector)
    {
        var sourceDirection = sourceConnector.CoordinateSystem.BasisZ.Normalize();
        var targetDirection = targetConnector.CoordinateSystem.BasisZ.Normalize();
        var desiredDirection = targetDirection.Negate();
        var cross = sourceDirection.CrossProduct(desiredDirection);
        if (cross.GetLength() > 0.000001)
        {
            var dot = Math.Max(-1, Math.Min(1, sourceDirection.DotProduct(desiredDirection)));
            var angle = Math.Acos(dot);
            var axis = Line.CreateBound(sourceConnector.Origin, sourceConnector.Origin + cross.Normalize());
            ElementTransformUtils.RotateElement(doc, source.Id, axis, angle);
        }
        else if (sourceDirection.DotProduct(desiredDirection) < 0)
        {
            var fallback = Math.Abs(sourceDirection.DotProduct(XYZ.BasisZ)) < 0.9 ? XYZ.BasisZ : XYZ.BasisX;
            var axisDirection = sourceDirection.CrossProduct(fallback).Normalize();
            var axis = Line.CreateBound(sourceConnector.Origin, sourceConnector.Origin + axisDirection);
            ElementTransformUtils.RotateElement(doc, source.Id, axis, Math.PI);
        }

        ElementTransformUtils.MoveElement(doc, source.Id, targetConnector.Origin - sourceConnector.Origin);
    }
}
