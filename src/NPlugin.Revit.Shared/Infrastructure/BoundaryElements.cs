using Autodesk.Revit.DB;

namespace NPlugin.Infrastructure;

/// <summary>
/// Разрешение элементов, образующих границы пространств: BoundarySegment.ElementId для сегментов
/// из связей возвращает RevitLinkInstance; сам элемент достаётся из документа связи (ТЗ п. 3.1.3 —
/// анализ с учётом выбранных связанных моделей).
/// </summary>
public static class BoundaryElements
{
    public struct Host
    {
        public Element Element;
        public Document Document;
        public bool IsLinked;
    }

    /// <summary>Возвращает элемент сегмента границы (включая связанные модели) или пустой Host.</summary>
    public static Host Resolve(Document arDoc, BoundarySegment segment)
    {
        var id = segment.ElementId;
        if (id == null || id == ElementId.InvalidElementId)
            return new Host();

        var element = arDoc.GetElement(id);
        if (element is RevitLinkInstance linkInstance)
        {
            Document linkDoc;
            try
            {
                linkDoc = linkInstance.GetLinkDocument();
            }
            catch
            {
                linkDoc = null;
            }

            var linkedId = segment.LinkElementId;
            var linked = linkDoc != null && linkedId != null && linkedId != ElementId.InvalidElementId
                ? linkDoc.GetElement(linkedId)
                : null;

            return new Host { Element = linked, Document = linkDoc, IsLinked = true };
        }

        return new Host { Element = element, Document = arDoc, IsLinked = false };
    }
}
