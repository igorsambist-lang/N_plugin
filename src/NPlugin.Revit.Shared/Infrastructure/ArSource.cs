using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace NPlugin.Infrastructure;

/// <summary>
/// Источник модели АР: открытый документ или связанная модель (ТЗ п. 3.1.3 — анализ из связанной
/// модели АР). Хранит преобразование координат «документ АР → хост».
/// </summary>
public class ArSource
{
    /// <summary>Документ АР (открытый документ или документ связи, доступен только на чтение).</summary>
    public Document Doc;

    /// <summary>Экземпляр связи; null — когда АР это сам открытый документ.</summary>
    public RevitLinkInstance Link;

    /// <summary>Преобразование точек из координат документа АР в координаты хоста (тождественное, если не связь).</summary>
    public Transform ToHost = Transform.Identity;

    /// <summary>Преобразование точек из хоста в координаты документа АР.</summary>
    public Transform ToAr = Transform.Identity;

    public bool IsLinked => Link != null;

    /// <summary>Помещения доступны для чтения; запись в связь невозможна (она только для чтения).</summary>
    public bool CanWrite => !IsLinked && !Doc.IsReadOnly;

    /// <summary>
    /// Разрешение модели АР: путь из профиля → открытые документы → связи активного документа (первый уровень вложенности).
    /// </summary>
    public static ArSource Resolve(UIApplication ui, string modelPath, Document hostDoc, string linkInstanceId = null)
    {
        if (hostDoc == null)
            return null;

        if (!string.IsNullOrEmpty(linkInstanceId))
        {
            var instance = LinksOf(hostDoc).FirstOrDefault(link => string.Equals(link.UniqueId, linkInstanceId, StringComparison.Ordinal));
            if (instance == null)
                return null;
            try
            {
                return instance.GetLinkDocument() == null ? null : FromLink(instance);
            }
            catch
            {
                return null;
            }
        }

        if (!string.IsNullOrEmpty(modelPath))
        {
            foreach (Document doc in ui.Application.Documents)
            {
                if (string.Equals(doc.PathName, modelPath, StringComparison.OrdinalIgnoreCase))
                    return new ArSource { Doc = doc };
            }

            var linked = FindLink(hostDoc, modelPath, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            if (linked != null)
                return linked;
        }

        // По умолчанию — активный документ.
        return new ArSource { Doc = hostDoc };
    }

    /// <summary>Все связи документа первого уровня (для выбора в диалоге и автопоиска АР).</summary>
    public static List<RevitLinkInstance> LinksOf(Document doc)
    {
        var result = new List<RevitLinkInstance>();
        foreach (var element in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)))
        {
            if (element is RevitLinkInstance link)
                result.Add(link);
        }

        return result;
    }

    /// <summary>Первая связь, чей документ содержит помещения (автоопределение АР-модели).</summary>
    public static ArSource FindFirstWithRooms(Document hostDoc)
    {
        foreach (var link in LinksOf(hostDoc))
        {
            Document linkDoc;
            try
            {
                linkDoc = link.GetLinkDocument();
            }
            catch
            {
                linkDoc = null;
            }

            if (linkDoc == null)
                continue;

            if (SpatialCollector.Rooms(linkDoc).Count > 0)
                return FromLink(link);
        }

        return null;
    }

    private static ArSource FindLink(Document hostDoc, string modelPath, HashSet<string> visited)
    {
        if (!visited.Add(hostDoc.PathName ?? hostDoc.Title))
            return null;

        ArSource found = null;
        foreach (var link in LinksOf(hostDoc))
        {
            Document linkDoc;
            try
            {
                linkDoc = link.GetLinkDocument();
            }
            catch
            {
                linkDoc = null;
            }

            if (linkDoc == null)
                continue;

            ArSource candidate = null;
            if (string.Equals(linkDoc.PathName, modelPath, StringComparison.OrdinalIgnoreCase))
            {
                candidate = FromLink(link);
            }
            else
            {
                var nested = FindLink(linkDoc, modelPath, visited);
                if (nested != null)
                {
                    nested.ToHost = link.GetTotalTransform() * nested.ToHost;
                    nested.ToAr = nested.ToAr * link.GetTotalTransform().Inverse;
                    candidate = nested;
                }
            }

            if (candidate == null)
                continue;
            if (found != null)
                return null; // Несколько экземпляров одного RVT требуют выбора по UniqueId.
            found = candidate;
        }

        return found;
    }

    private static ArSource FromLink(RevitLinkInstance link)
    {
        // GetTotalTransform — полное размещение связи (включая нестандартную/«не общедоступную» позицию);
        // обычный GetTransform при такой позиции даёт неполный перенос координат.
        var toHost = link.GetTotalTransform();
        return new ArSource
        {
            Doc = link.GetLinkDocument(),
            Link = link,
            ToHost = toHost,
            ToAr = toHost.Inverse,
        };
    }
}
