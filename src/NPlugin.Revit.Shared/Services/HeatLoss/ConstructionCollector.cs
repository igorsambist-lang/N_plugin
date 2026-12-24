using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Mechanical;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Rules;
using NPlugin.Core.HeatLoss.Settings;
using NPlugin.Infrastructure;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Services;

/// <summary>
/// Сбор 3D-оболочки пространств: Finish-subfaces, физические источники, gross/net/opening union
/// и среды с доказательствами. Расчётные строки содержат фактическую площадь в СИ.
/// </summary>
public class ConstructionCollector
{
    /// <summary>Сегмент границы с найденным типом.</summary>
    public class CollectedSegment
    {
        public ConstructionSegment Segment;
        public string SpaceId;
        public bool Approved;
        /// <summary>Отображаемое имя типа для группы неутверждённых.</summary>
        public string TypeDisplay;

        /// <summary>Элемент-конструкция и его документ (связь — документ связи).</summary>
        public Element Element;
        public Document ElementDoc;
        public Curve Curve;
        /// <summary>Нормаль «наружу» (от помещения к конструкции), горизонтальная, единичная.</summary>
        public XYZ OutwardNormal;
        /// <summary>Вертикальный сегмент (стена) — кандидат на ориентацию.</summary>
        public bool IsVertical;

        /// <summary>Врезка в стену (окно/дверь/витраж); среда определяется по 3D-смежности для внутренних и наружных проёмов.</summary>
        public bool IsHostedOpening;

        public bool Has3DShell;
        public string PhysicalBoundaryId;
        public BoundaryEnvironment Environment;
        public string AdjacentZoneId;
        public double? AdjacentTemperatureC;
        public ThermalRegime AdjacentRegime;
        public string ClassificationEvidence;
        public BoundaryFaceKind FaceKind;
        public double GrossAreaM2;
        public double OpeningUnionAreaM2;
        public double OpaqueNetAreaM2;
        public double FillingAreaM2;
        public string GeometryRevision;
        public string TransformRevision;
        public BoundaryDiagnosticCode DiagnosticCode;
    }

    public class CollectionResult
    {
        public List<CollectedSegment> Segments = new List<CollectedSegment>();
        /// <summary>Неутверждённые типы: имя → число сегментов (логика B, ТЗ п. 3.5.6).</summary>
        public Dictionary<string, int> Unapproved = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Пространства без границ — в «Проблемные элементы» (П5).</summary>
        public List<ProblemItem> SpaceProblems = new List<ProblemItem>();
        /// <summary>Найдено проёмов в индексе (диагностика П1/П4).</summary>
        public int WindowsIndexed;
        public int DoorsIndexed;
        /// <summary>Эмитировано строк проёмов (диагностика).</summary>
        public int WindowsEmitted;
        public int DoorsEmitted;

        /// <summary>Окна по помещениям (FromRoom/ToRoom) — запасной сбор для не-wall-hosted окон (П1).</summary>
        public Dictionary<string, List<FamilyInstance>> WindowsByRoom = new Dictionary<string, List<FamilyInstance>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Уникальные физические участки 3D-оболочки; две стороны ссылаются на один PhysicalBoundaryId.</summary>
        public List<PhysicalBoundarySnapshot> PhysicalBoundaries = new List<PhysicalBoundarySnapshot>();
    }

    /// <summary>Накопитель по стене внутри помещения: длина по границе, высота, проёмы.</summary>
    private sealed class WallAccum
    {
        public ConstructionTypeDef TypeDef;
        public double LengthM;
        public double HeightM;
        public XYZ Outward;
        public Curve Curve;
        public string SourceId;
        public Element Element;
        public Document ElementDoc;
        public string FamilyTypeName;
        public string LevelName;
        public Space Space;
        public List<OpeningInfo> Openings = new List<OpeningInfo>();
    }

    private sealed class OpeningInfo
    {
        public FamilyInstance Instance;
        public ConstructionTypeDef TypeDef;
        public double WidthM;
        public double HeightM;
        public double SillM;
    }

    /// <summary>Индекс проёмов: UniqueId host-стены → окна/двери (по всем документам: хост + связи).</summary>
    private static Dictionary<string, List<FamilyInstance>> BuildOpeningsIndex(Document arDoc, CollectionResult result)
    {
        var map = new Dictionary<string, List<FamilyInstance>>(StringComparer.OrdinalIgnoreCase);
        var docs = new List<Document> { arDoc };
        foreach (var link in ArSource.LinksOf(arDoc))
        {
            try
            {
                var linkDoc = link.GetLinkDocument();
                if (linkDoc != null)
                    docs.Add(linkDoc);
            }
            catch
            {
                // связь не загружена
            }
        }

        foreach (var doc in docs)
        {
            foreach (var instance in new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>())
            {
                var categoryId = CategoryInt(instance.Category);
                if (!categoryId.HasValue)
                    continue;
                var isWindow = categoryId.Value == (int)BuiltInCategory.OST_Windows;
                var isDoor = categoryId.Value == (int)BuiltInCategory.OST_Doors;
                if (!isWindow && !isDoor)
                    continue;

                if (isWindow)
                    result.WindowsIndexed++;
                else
                    result.DoorsIndexed++;

                // Запасной сбор окон по помещениям (FromRoom/ToRoom) — для не-wall-hosted окон.
                if (isWindow)
                {
                    foreach (Phase phase in doc.Phases)
                    {
                        var from = instance.get_FromRoom(phase) as Room;
                        if (from == null)
                            continue;
                        if (!result.WindowsByRoom.TryGetValue(from.UniqueId, out var roomList))
                        {
                            roomList = new List<FamilyInstance>();
                            result.WindowsByRoom[from.UniqueId] = roomList;
                        }

                        if (!roomList.Contains(instance))
                            roomList.Add(instance);
                    }
                }

                if (!(instance.Host is Wall hostWall))
                    continue;
                if (!map.TryGetValue(hostWall.UniqueId, out var list))
                {
                    list = new List<FamilyInstance>();
                    map[hostWall.UniqueId] = list;
                }

                list.Add(instance);
            }
        }

        return map;
    }

    private readonly HeatLossProfile _profile;
    private readonly SessionLog _log;

    public ConstructionCollector(HeatLossProfile profile, SessionLog log)
    {
        _profile = profile;
        _log = log;
    }

    /// <summary>Полный сбор 3D-оболочки пространств хоста с Finish-subfaces и физическими источниками.</summary>
    public CollectionResult Collect(Document hostDoc, ArSource ar = null)
    {
        return new ThermalBoundaryExtractor(_profile, _log).Collect(hostDoc, ar);
    }

    private CollectionResult CollectLegacy(Document arDoc)
    {
        var result = new CollectionResult();
        var approved = _profile.ConstructionTypes.Where(t => t.Approved).ToList();
        var unapproved = _profile.ConstructionTypes.Where(t => !t.Approved).ToList();

        var options = new SpatialElementBoundaryOptions
        {
            SpatialElementBoundaryLocation = SpatialElementBoundaryLocation.Center,
        };

        var openingsIndex = BuildOpeningsIndex(arDoc, result);
        var insertsSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var space in SpatialCollector.Spaces(arDoc))
        {
            var spacePoint = (space.Location as LocationPoint)?.Point;
            if (spacePoint == null)
            {
                result.SpaceProblems.Add(new ProblemItem
                {
                    Kind = ProblemKind.NoBoundary,
                    Message = Loc.Get("Heat_SpaceNoPoint") + (space.Number ?? "?") + " «" + (space.Name ?? "") + "»",
                    ElementId = space.UniqueId,
                    RoomNumber = space.Number ?? "",
                });
                continue;
            }

            IList<IList<BoundarySegment>> boundary;
            try
            {
                boundary = space.GetBoundarySegments(options);
            }
            catch (Exception ex)
            {
                _log.Warn(Loc.Get("Heat_SpaceBoundariesPrefix") + (space.Number ?? "?") + ": " + ex.Message);
                result.SpaceProblems.Add(new ProblemItem
                {
                    Kind = ProblemKind.NoBoundary,
                    Message = Loc.Get("Heat_CannotReadSpaceBoundary") + (space.Number ?? "?") + ": " + ex.Message,
                    ElementId = space.UniqueId,
                    RoomNumber = space.Number ?? "",
                });
                continue;
            }

            if (boundary == null || boundary.Count == 0)
            {
                result.SpaceProblems.Add(new ProblemItem
                {
                    Kind = ProblemKind.NoBoundary,
                    Message = Loc.Get("Heat_SpaceNoBoundary") + (space.Number ?? "?") + " «" + (space.Name ?? "") + Loc.Get("Heat_ZeroAreaSuffix"),
                    ElementId = space.UniqueId,
                    RoomNumber = space.Number ?? "",
                });
                continue;
            }
            insertsSeen.Clear();

            var levelName = LevelName(arDoc, space.LevelId);
            var levelElevation = (arDoc.GetElement(space.LevelId) as Level)?.Elevation ?? 0.0;
            // Полигон пространства — для разворота нормали стены «наружу» (надёжно и для неқәнибып выпуклых).
            var spacePoly = SpatialQuery.OuterPolygon(space);
            var walls = new Dictionary<string, WallAccum>(StringComparer.OrdinalIgnoreCase);
            foreach (var loop in boundary)
            {
                foreach (var segment in loop)
                {
                    var host = BoundaryElements.Resolve(arDoc, segment);
                    if (host.Element == null)
                        continue;

                    var curve = segment.GetCurve();
                    var typeDef = MatchType(host.Element, approved);
                    if (typeDef == null)
                    {
                        var unapprovedDef = MatchType(host.Element, unapproved);
                        var display = unapprovedDef != null
                            ? unapprovedDef.Code + " «" + (unapprovedDef.Name ?? "") + "»"
                            : CategoryDisplayOf(host.Element);
                        if (!result.Unapproved.TryGetValue(display, out var count))
                            count = 0;
                        result.Unapproved[display] = count + 1;
                        continue;
                    }

                    var dimensions = Measure(host.Element, curve, arDoc);
                    if (dimensions == null || dimensions.Value.A < 0.05)
                        continue; // вырожденные осколки границ (< 5 см) в расчёт не берём

                    var mid = curve.Evaluate(0.5, true);
                    XYZ outward;
                    if (host.Element is Wall)
                    {
                        // Нормаль «наружу» — перпендикуляр к стене в плане, развёрнутый от полигона
                        // пространства. Метод «середина − точка вставки» для неқәнибып выпуклых
                        // помещений (коридоры, санузлы) давал нормаль вдоль стены/внутрь — сосед
                        // не находился, стена уходила в «улицу».
                        var p0 = curve.GetEndPoint(0);
                        var p1 = curve.GetEndPoint(1);
                        var tx = p1.X - p0.X;
                        var ty = p1.Y - p0.Y;
                        var tLen = Math.Sqrt(tx * tx + ty * ty);
                        if (tLen < 1e-6)
                        {
                            outward = new XYZ(0, 0, 0);
                        }
                        else
                        {
                            var perp = new XYZ(-ty / tLen, tx / tLen, 0.0);
                            // Разворот от полигона: проверяем обе стороны малым шагом (около 5 см).
                            // Если обе пробы совпали, используем направление от точки пространства
                            // к середине сегмента как запасной признак наружной стороны.
                            if (spacePoly.Count >= 3)
                            {
                                var inPlus = SpatialQuery.PointInPolygonXY(spacePoly, mid.X + perp.X * 0.15, mid.Y + perp.Y * 0.15);
                                var inMinus = SpatialQuery.PointInPolygonXY(spacePoly, mid.X - perp.X * 0.15, mid.Y - perp.Y * 0.15);
                                if (PlanarProbeRules.ShouldReverseNormal(
                                    perp.X, perp.Y, inPlus, inMinus,
                                    mid.X, mid.Y, spacePoint.X, spacePoint.Y))
                                    perp = new XYZ(-perp.X, -perp.Y, 0.0); // perp смотрит внутрь — разворачиваем
                            }
                            outward = perp;
                        }
                    }
                    else
                    {
                        outward = new XYZ(mid.X - spacePoint.X, mid.Y - spacePoint.Y, 0.0);
                        var outwardLength = outward.GetLength();
                        outward = outwardLength < 1e-6 ? new XYZ(0, 0, 0) : outward / outwardLength;
                    }

                    var end0 = curve.GetEndPoint(0);
                    var end1 = curve.GetEndPoint(1);
                    var isVertical = Math.Abs(end1.Z - end0.Z) > 0.1;

                    if (host.Element is Wall wall)
                    {
                        // Стены выводятся секциями после прохода границ (с учётом проёмов, П1).
                        if (!walls.TryGetValue(wall.UniqueId, out var accum))
                        {
                            accum = new WallAccum
                            {
                                TypeDef = typeDef,
                                HeightM = HeightOf(wall),
                                Outward = outward,
                                Curve = curve,
                                SourceId = wall.UniqueId,
                                Element = wall,
                                ElementDoc = host.Document,
                                FamilyTypeName = TypeNameOf(wall),
                                LevelName = levelName,
                                Space = space,
                            };
                            walls[wall.UniqueId] = accum;
                        }

                        accum.LengthM += dimensions.Value.A;
                        continue;
                    }

                    result.Segments.Add(new CollectedSegment
                    {
                        Segment = new ConstructionSegment
                        {
                            LevelName = levelName,
                            RoomNumber = space.Number ?? "",
                            RoomName = space.Name ?? "",
                            TypeCode = typeDef.Code,
                            Orientation = null, // этап 4
                            A = dimensions.Value.A,
                            B = dimensions.Value.B,
                            SourceId = host.Element.UniqueId,
                            FamilyType = TypeNameOf(host.Element),
                            RoomInstanceId = space.UniqueId,
                        },
                        SpaceId = space.UniqueId,
                        Approved = true,
                        TypeDisplay = typeDef.Code,
                        Element = host.Element,
                        ElementDoc = host.Document,
                        Curve = curve,
                        OutwardNormal = outward,
                        IsVertical = isVertical,
                    });
                }
            }

            foreach (var wall in walls.Values)
                EmitWall(result, approved, unapproved, wall, levelElevation, insertsSeen, openingsIndex);
        }

        return result;
    }

    /// <summary>
    /// Стена с проёмами делится на участки без двойного учёта (П1): простенки (полная высота),
    /// подоконные (ниже подоконника), надоконные (выше проёма); проёмы — отдельными строками.
    /// </summary>
    private void EmitWall(CollectionResult result, List<ConstructionTypeDef> approved,
        List<ConstructionTypeDef> unapproved, WallAccum wall, double levelElevation, HashSet<string> insertsSeen,
        Dictionary<string, List<FamilyInstance>> openingsIndex)
    {
        CollectOpenings(wall, approved, unapproved, result, levelElevation, insertsSeen, openingsIndex);

        if (wall.Openings.Count == 0)
        {
            EmitWallPart(result, wall, wall.LengthM, wall.HeightM, wall.SourceId, wall.Element);
            return;
        }

        var openWidth = 0.0;
        foreach (var opening in wall.Openings)
            openWidth += opening.WidthM;

        var piers = wall.LengthM - openWidth;
        if (piers > 0.05)
            EmitWallPart(result, wall, piers, wall.HeightM, wall.SourceId, wall.Element);

        foreach (var opening in wall.Openings)
        {
            if (opening.SillM > 0.02)
                EmitWallPart(result, wall, opening.WidthM, opening.SillM, wall.SourceId + ":sill", wall.Element);
            var above = wall.HeightM - opening.SillM - opening.HeightM;
            if (above > 0.02)
                EmitWallPart(result, wall, opening.WidthM, above, wall.SourceId + ":top", wall.Element);

            // Проём — отдельной строкой; ориентация и класс — по ограждающей стене.
            if (opening.TypeDef.Kind == ConstructionKind.Window)
                result.WindowsEmitted++;
            else if (opening.TypeDef.Kind == ConstructionKind.Door)
                result.DoorsEmitted++;

            result.Segments.Add(new CollectedSegment
            {
                Segment = new ConstructionSegment
                {
                    LevelName = wall.LevelName,
                    RoomNumber = wall.Space.Number ?? "",
                    RoomName = wall.Space.Name ?? "",
                    TypeCode = opening.TypeDef.Code,
                    Orientation = null,
                    A = opening.WidthM,
                    B = opening.HeightM,
                    SourceId = opening.Instance.UniqueId,
                    FamilyType = TypeNameOf(opening.Instance),
                    RoomInstanceId = wall.Space.UniqueId,
                },
                SpaceId = wall.Space.UniqueId,
                Approved = true,
                TypeDisplay = opening.TypeDef.Code,
                Element = opening.Instance,
                ElementDoc = wall.ElementDoc,
                Curve = wall.Curve,
                OutwardNormal = wall.Outward,
                IsVertical = true,
                IsHostedOpening = true,
            });
        }
    }

    private void EmitWallPart(CollectionResult result, WallAccum wall, double lengthM, double heightM, string sourceId, Element element)
    {
        result.Segments.Add(new CollectedSegment
        {
            Segment = new ConstructionSegment
            {
                LevelName = wall.LevelName,
                RoomNumber = wall.Space.Number ?? "",
                RoomName = wall.Space.Name ?? "",
                TypeCode = wall.TypeDef.Code,
                Orientation = null,
                A = Math.Round(lengthM, 3),
                B = Math.Round(heightM, 3),
                SourceId = sourceId,
                FamilyType = wall.FamilyTypeName,
                RoomInstanceId = wall.Space.UniqueId,
            },
            SpaceId = wall.Space.UniqueId,
            Approved = true,
            TypeDisplay = wall.TypeDef.Code,
            Element = element,
            ElementDoc = wall.ElementDoc,
            Curve = wall.Curve,
            OutwardNormal = wall.Outward,
            IsVertical = true,
        });
    }

    private void CollectOpenings(WallAccum wall, List<ConstructionTypeDef> approved,
        List<ConstructionTypeDef> unapproved, CollectionResult result, double levelElevation, HashSet<string> insertsSeen,
        Dictionary<string, List<FamilyInstance>> openingsIndex)
    {
        // Витражные стены: панели уже учтены как граничные элементы — вставки не дублируем (П1).
        if (wall.Element is Wall curtainHost && curtainHost.WallType?.Kind == WallKind.Curtain)
            return;

        if (!openingsIndex.TryGetValue(wall.SourceId, out var instances))
            return;

        foreach (var instance in instances)
        {
            if (!insertsSeen.Add(instance.UniqueId))
                continue;

            var typeDef = MatchType(instance, approved);
            if (typeDef == null)
            {
                var unapprovedDef = MatchType(instance, unapproved);
                var display = unapprovedDef != null
                    ? unapprovedDef.Code + " «" + (unapprovedDef.Name ?? "") + "»"
                    : CategoryDisplayOf(instance);
                if (!result.Unapproved.TryGetValue(display, out var count))
                    count = 0;
                result.Unapproved[display] = count + 1;
                continue;
            }

            var box = instance.get_BoundingBox(null);
            if (box == null)
                continue;

            double widthM, heightM;
            if (TryNominalSize(instance, out var nominalW, out var nominalH))
            {
                widthM = ToMeters(nominalW);
                heightM = ToMeters(nominalH);
            }
            else
            {
                var width = ProjectedWidth(box, wall.Curve);
                if (!width.HasValue)
                    continue;
                widthM = width.Value;
                heightM = ToMeters(box.Max.Z - box.Min.Z);
            }

            wall.Openings.Add(new OpeningInfo
            {
                Instance = instance,
                TypeDef = typeDef,
                WidthM = widthM,
                HeightM = heightM,
                SillM = Math.Max(0.0, ToMeters(box.Min.Z - levelElevation)),
            });
        }
    }

    /// <summary>
    /// Номинальные размеры проёма (футы): типоразмер из имени типа («…1320х1050мм», «2100х900» —
    /// эталонная методика), затем параметры типа семейства «Ширина»/«Высота».
    /// Bounding box семейства ненадёжен: дуга открывания двери и фурнитура раздувают габарит
    /// (окно 1320×1050 давало bbox 1080×2100). false — источников нет, нужен fallback на bbox.
    /// </summary>
    internal static bool TryNominalSize(FamilyInstance instance, out double widthFt, out double heightFt)
    {
        widthFt = 0.0;
        heightFt = 0.0;
        var symbol = instance.Symbol;
        if (symbol == null)
            return false;

        // Витражные панели имеют индивидную ширину у каждого экземпляра — размер только по bbox.
        if (symbol.Name.IndexOf("витраж", StringComparison.OrdinalIgnoreCase) >= 0)
            return false;

        var categoryId = CategoryInt(instance.Category);
        var isDoor = categoryId == (int)BuiltInCategory.OST_Doors;
        if (!isDoor && categoryId != (int)BuiltInCategory.OST_Windows)
            return false;

        // 1) Типоразмер из имени типа. Окна маркируются Ш×В, двери — В×Ш.
        var nameMatch = Regex.Match(symbol.Name ?? "", @"(\d{3,5})\s*[хx×]\s*(\d{3,5})");
        if (nameMatch.Success)
        {
            var first = int.Parse(nameMatch.Groups[1].Value) / 304.8; // мм → футы
            var second = int.Parse(nameMatch.Groups[2].Value) / 304.8;
            if (isDoor)
            {
                heightFt = first;
                widthFt = second;
            }
            else
            {
                widthFt = first;
                heightFt = second;
            }

            return true;
        }

        // 2) Параметры типа семейства.
        var widthParam = isDoor ? BuiltInParameter.DOOR_WIDTH : BuiltInParameter.WINDOW_WIDTH;
        var heightParam = isDoor ? BuiltInParameter.DOOR_HEIGHT : BuiltInParameter.WINDOW_HEIGHT;

        var w = symbol.get_Parameter(widthParam);
        var h = symbol.get_Parameter(heightParam);
        var wValue = w != null && w.HasValue ? w.AsDouble() : 0.0;
        var hValue = h != null && h.HasValue ? h.AsDouble() : 0.0;
        if (wValue <= 0.0 || hValue <= 0.0)
        {
            var pw = symbol.LookupParameter(Loc.Get("Common_Width")) ?? symbol.LookupParameter("Width");
            var ph = symbol.LookupParameter(Loc.Get("Common_Height")) ?? symbol.LookupParameter("Height");
            if (pw != null && pw.HasValue)
                wValue = pw.AsDouble();
            if (ph != null && ph.HasValue)
                hValue = ph.AsDouble();
        }

        if (wValue <= 0.0 || hValue <= 0.0)
            return false;
        widthFt = wValue;
        heightFt = hValue;
        return true;
    }

    private static double HeightOf(Wall wall)
    {
        var box = wall.get_BoundingBox(null);
        return box == null ? 0.0 : ToMeters(box.Max.Z - box.Min.Z);
    }

    /// <summary>Поиск типа: тип с FamilyType — по имени типа семейства, иначе — по категории.</summary>
    internal static ConstructionTypeDef MatchType(Element element, List<ConstructionTypeDef> types)
    {
        var typeName = TypeNameOf(element);
        if (!string.IsNullOrEmpty(typeName))
        {
            foreach (var type in types)
            {
                if (!string.IsNullOrEmpty(type.FamilyType) && type.FamilyType == typeName)
                    return type;
            }
        }

        var categoryId = CategoryInt(element.Category);
        if (categoryId.HasValue)
        {
            // Витражные панели учитываются как стены (по эталону: витраж = наружная стена).
            var matchWalls = categoryId.Value == (int)BuiltInCategory.OST_CurtainWallPanels;
            foreach (var type in types)
            {
                if (string.IsNullOrEmpty(type.FamilyType) && type.CategoryId.HasValue
                    && (type.CategoryId.Value == categoryId.Value
                        || (matchWalls && type.CategoryId.Value == (int)BuiltInCategory.OST_Walls)))
                    return type;
            }
        }

        return null;
    }

    private static string TypeNameOf(Element element)
    {
        return element.GetTypeId() != ElementId.InvalidElementId
            ? element.Document.GetElement(element.GetTypeId())?.Name
            : null;
    }

    private static string CategoryDisplayOf(Element element)
    {
        var name = KnownCategories.NameOf(CategoryInt(element.Category));
        var typeName = TypeNameOf(element);
        return string.IsNullOrEmpty(typeName) ? name : name + " / " + typeName;
    }

    private static int? CategoryInt(Category category)
    {
        if (category == null)
            return null;
#if REVIT2026
        return (int)category.Id.Value;
#else
        return category.Id.IntegerValue;
#endif
    }

    private (double A, double B)? Measure(Element element, Curve curve, Document arDoc)
    {
        var bySpace = BySpaceDimensions(element, curve);
        if (bySpace == null)
            return null;

        if (_profile.Dimensions == DimensionMode.AxisToSimilar && element is Wall wall)
        {
            var axis = AxisLength(wall, arDoc);
            if (axis.HasValue)
                return (axis.Value, bySpace.Value.B);
        }

        return bySpace;
    }

    /// <summary>
    /// Габариты «по габаритам пространства» (по умолчанию, ТЗ п. 3.6.2): A — длина сегмента границы
    /// (для окон/дверей — ширина элемента вдоль стены), B — высота/толщина по огибающей.
    /// </summary>
    private static (double A, double B)? BySpaceDimensions(Element element, Curve curve)
    {
        var box = element.get_BoundingBox(null);
        if (box == null)
            return null;

        var height = ToMeters(box.Max.Z - box.Min.Z);
        if (element is FamilyInstance) // окна, двери, витражные панели: ширина по огибающей вдоль стены
        {
            var width = ProjectedWidth(box, curve);
            return (width ?? ToMeters(curve.Length), height);
        }

        return (ToMeters(curve.Length), height);
    }

    /// <summary>Ширина элемента: проекция XY-огибающей на направление сегмента границы.</summary>
    private static double? ProjectedWidth(BoundingBoxXYZ box, Curve curve)
    {
        if (!(curve is Line line))
            return null;

        var direction = line.Direction;
        var dx = Math.Abs(direction.X) * (box.Max.X - box.Min.X);
        var dy = Math.Abs(direction.Y) * (box.Max.Y - box.Min.Y);
        return ToMeters(Math.Max(dx, dy));
    }

    /// <summary>
    /// Габарит «по оси до ближайшей однотипной конструкции»: размах от оси до оси ближайших
    /// перпендикулярных однотипных (однотипность — по категории) + полная толщина стены.
    /// Возвращает null, если однотипные не найдены — fallback на замер по пространству (ТЗ п. 3.6.2).
    /// </summary>
    private double? AxisLength(Wall wall, Document arDoc)
    {
        if (!(wall.Location is LocationCurve location) || !(location.Curve is Line axis))
            return null;

        var direction = axis.Direction;
        double? tStart = null;
        double? tEnd = null;
        foreach (var other in WallsOfSameCategory(wall, arDoc))
        {
            if (!(other.Location is LocationCurve otherLocation) || !(otherLocation.Curve is Line otherAxis))
                continue;

            if (Math.Abs(direction.DotProduct(otherAxis.Direction)) > 0.05)
                continue; // учитываются перпендикулярные стены

            var t = IntersectParameter(axis, otherAxis);
            if (!t.HasValue || t.Value <= 0.0 || t.Value >= axis.Length)
                continue;

            if (!tStart.HasValue || t.Value < tStart.Value)
                tStart = t.Value;
            if (!tEnd.HasValue || t.Value > tEnd.Value)
                tEnd = t.Value;
        }

        if (!tStart.HasValue || !tEnd.HasValue || tEnd.Value - tStart.Value <= 0.0)
            return null;

        return ToMeters(tEnd.Value - tStart.Value) + ToMeters(wall.Width);
    }

    private IEnumerable<Wall> WallsOfSameCategory(Wall wall, Document arDoc)
    {
        var category = wall.Category;
        if (category == null)
            yield break;

        foreach (var other in new FilteredElementCollector(arDoc).OfClass(typeof(Wall)).Cast<Wall>())
        {
            if (other.Id == wall.Id)
                continue;
            if (other.Category != null && other.Category.Id == category.Id)
                yield return other;
        }
    }

    /// <summary>Расстояние в футах от начала first до пересечения с second (XY-проекция бесконечных линий).</summary>
    private static double? IntersectParameter(Line first, Line second)
    {
        var p = first.GetEndPoint(0);
        var r = first.Direction;
        var q = second.GetEndPoint(0);
        var s = second.Direction;

        var denom = r.X * s.Y - r.Y * s.X;
        if (Math.Abs(denom) < 1e-9)
            return null;

        var dx = q.X - p.X;
        var dy = q.Y - p.Y;
        return (dx * s.Y - dy * s.X) / denom; // r — единичный вектор: параметр = расстояние в футах
    }

    private static double ToMeters(double feet)
    {
        return UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Meters);
    }

    private static string LevelName(Document doc, ElementId levelId)
    {
        return doc.GetElement(levelId) is Level level ? level.Name : "";
    }
}
