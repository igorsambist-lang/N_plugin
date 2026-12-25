using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.UI;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Rules;
using NPlugin.Core.HeatLoss.Settings;
using NPlugin.Infrastructure;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Services;

/// <summary>
/// Анализ тепловых граней 3D-оболочки: среда и площадь контакта определяются по пространственным
/// solid/subfaces, температура соседа хранится отдельно, ориентация не влияет на включение границы.
/// Пошаговый: Prepare → AnalyzeRoom → Finalize.
/// </summary>
public class HeatLossAnalyzer
{
    private const double OffsetFeet = 1.0; // ~0.3 м — отступ за границу для тестов смежности
    private const double ShaftProbeMinFeet = 2.0;   // 0,61 м — уйти за толщину стены/фасадный вынос
    private const double ShaftProbeMaxFeet = 7.0;   // 2,13 м — верхний предел поиска шахты
    private const double ShaftProbeStepFeet = 0.328084; // 0,10 м — шаг сканирования луча
    private const double ToleranceM = 0.02;

    private readonly HeatLossProfile _profile;
    private readonly SessionLog _log;

    public HeatLossAnalyzer(HeatLossProfile profile, SessionLog log)
    {
        _profile = profile;
        _log = log;
    }

    /// <summary>Общий контекст анализа (модель АР — открытая или связь, хост, температуры, север, земля, сегменты).</summary>
    public class AnalysisContext
    {
        public ArSource Ar;
        public Document HostDoc;
        public List<Room> Rooms;
        public Dictionary<string, Room> SpaceToRoom;
        public Dictionary<string, Space> RoomToSpace;
        public Dictionary<string, double?> Temperatures;
        public double NorthOffsetDeg;
        public bool Blocked;
        public string BlockReason;
        /// <summary>Уровень земли в координатах хоста, м.</summary>
        public double GroundLevelM;
        public ElementId BottomLevelId;
        public string InteriorWallCode;
        public (string groundFloorNew, string groundWallNew, Func<int, string> floorZone, Func<int, string> wallZone) GroundCodes;
        public Dictionary<string, List<ConstructionCollector.CollectedSegment>> SegmentsBySpace;
        public Dictionary<string, int> Unapproved;
        public bool Has3DShell;
        public List<PhysicalBoundarySnapshot> PhysicalBoundaries = new List<PhysicalBoundarySnapshot>();

        /// <summary>Пространства без границ (П5) — из сборщика.</summary>
        public List<ProblemItem> SpaceProblems = new List<ProblemItem>();

        /// <summary>Найдено проёмов в индексе (диагностика П1/П4).</summary>
        public int WindowsIndexed;
        public int DoorsIndexed;
        /// <summary>Эмитировано строк проёмов (диагностика).</summary>
        public int WindowsEmitted;
        public int DoorsEmitted;

        /// <summary>Окна по помещениям (FromRoom/ToRoom) — запасной сбор для не-wall-hosted окон (П1).</summary>
        public Dictionary<string, List<FamilyInstance>> WindowsByRoom = new Dictionary<string, List<FamilyInstance>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Кэш полигонов помещений (AR coords) для плановой смежности.</summary>
        public Dictionary<ElementId, List<(double X, double Y)>> RoomPolygons = new Dictionary<ElementId, List<(double X, double Y)>>();

        /// <summary>Полигоны пространств хоста (host coords) — детект шахт за границей (внутренняя пустота).</summary>
        public List<List<(double X, double Y)>> HostSpacePolys = new List<List<(double X, double Y)>>();
    }

    /// <summary>Результат по одному помещению.</summary>
    public class RoomResult
    {
        public List<ConstructionSegment> Segments = new List<ConstructionSegment>();
        public List<ProblemItem> Problems = new List<ProblemItem>();

        /// <summary>Распределение классификаций сегментов (для диагностики: Exterior/Interior/…).</summary>
        public Dictionary<string, int> ClassTally = new Dictionary<string, int>();

        /// <summary>Число сегментов, получивших ориентацию.</summary>
        public int OrientedCount;

        /// <summary>Диагностика: почему сегменты Exterior не получили ориентацию.</summary>
        public int WrongKind;
        public int ZeroNormal;

        /// <summary>Диагностика проёмов: включённых/отсеянных и их классы.</summary>
        public int OpeningsIncluded;
        public int OpeningsSkippedInterior;
        public List<string> OpeningSamples = new List<string>();

        /// <summary>Трассировка классификации сегментов отлаживаемого помещения (TraceRoomNumber).</summary>
        public List<string> SegmentTrace = new List<string>();
    }

    /// <summary>Номера/имена помещений для трассировки классификации (самотест); null — не трассировать.</summary>
    public static HashSet<string> TraceRooms;

    public AnalysisContext Prepare(UIApplication ui, bool collectSegments = true)
    {
        var ctx = new AnalysisContext();
        var hostDoc = ui.ActiveUIDocument?.Document;
        var ar = hostDoc == null ? null : ArSource.Resolve(ui, _profile.ModelPath, hostDoc, _profile.ModelLinkInstanceId);
        if (ar?.Doc == null)
        {
            ctx.Blocked = true;
            ctx.BlockReason = Loc.Get("Heat_ArModelNotFound");
            return ctx;
        }

        ctx.Ar = ar;
        ctx.HostDoc = hostDoc;


        ctx.Rooms = SpaceService.CollectRooms(ar.Doc);
        var spaces = SpatialCollector.Spaces(hostDoc);
        var pairs = SpaceService.PairRoomsSpaces(ar, hostDoc, ctx.Rooms, spaces, out _, _profile.SpaceBindings);
        ctx.SpaceToRoom = new Dictionary<string, Room>();
        ctx.RoomToSpace = new Dictionary<string, Space>();
        foreach (var pair in pairs)
        {
            ctx.SpaceToRoom[pair.Space.UniqueId] = pair.Room;
            ctx.RoomToSpace[pair.Room.UniqueId] = pair.Space;
        }

        ctx.Temperatures = new Dictionary<string, double?>();
        foreach (var space in spaces)
            ctx.Temperatures[space.UniqueId] = ReadTemperature(space);

        var problems = new List<ProblemItem>();
        var northOffset = NorthOffset(ar.Doc, problems, out var blocked);
        ctx.NorthOffsetDeg = northOffset;
        if (blocked)
        {
            ctx.Blocked = true;
            ctx.BlockReason = problems[0].Message;
            return ctx;
        }

        ctx.GroundLevelM = GroundLevelInHost(ar);
        ctx.BottomLevelId = BottomLevelId(hostDoc, spaces);
        ctx.InteriorWallCode = InteriorWallCode();
        ctx.GroundCodes = GroundCodes();

        if (!collectSegments)
        {
            ctx.SegmentsBySpace = new Dictionary<string, List<ConstructionCollector.CollectedSegment>>();
            ctx.Unapproved = new Dictionary<string, int>();
            return ctx;
        }

        // Геометрия — границы пространств хоста (конструкции хоста и связей с включёнными «Границами помещения»).
        ApplyCollection(ctx, new ConstructionCollector(_profile, _log).Collect(hostDoc, ar));
        return ctx;
    }

    public void ApplyCollection(AnalysisContext ctx, ConstructionCollector.CollectionResult collected)
    {
        ctx.Has3DShell = true;
        ctx.PhysicalBoundaries = collected.PhysicalBoundaries;
        ctx.SegmentsBySpace = new Dictionary<string, List<ConstructionCollector.CollectedSegment>>();
        ctx.SpaceProblems = collected.SpaceProblems;
        foreach (var cs in collected.Segments)
        {
            if (!ctx.SegmentsBySpace.TryGetValue(cs.SpaceId, out var list))
            {
                list = new List<ConstructionCollector.CollectedSegment>();
                ctx.SegmentsBySpace[cs.SpaceId] = list;
            }

            list.Add(cs);
        }

        ctx.Unapproved = collected.Unapproved;
        ctx.WindowsIndexed = collected.WindowsIndexed;
        ctx.DoorsIndexed = collected.DoorsIndexed;
        ctx.WindowsEmitted = collected.WindowsEmitted;
        ctx.DoorsEmitted = collected.DoorsEmitted;
        ctx.WindowsByRoom = collected.WindowsByRoom;

        // Полигоны всех пространств хоста (включая шахты) — для детекта внутренней пустоты за границей.
        foreach (var hostSpace in SpatialCollector.Spaces(ctx.HostDoc))
        {
            var poly = SpatialQuery.OuterPolygon(hostSpace);
            if (poly.Count >= 3)
                ctx.HostSpacePolys.Add(poly);
        }

    }

    /// <summary>Анализ одного помещения (со всеми сегментами его пространства, включая грунт).</summary>
    public RoomResult AnalyzeRoom(AnalysisContext ctx, Room room)
    {
        var result = new RoomResult();
        if (ctx.Has3DShell)
            return ctx.RoomToSpace.TryGetValue(room.UniqueId, out var physicalSpace) ? AnalyzeSpace3D(ctx, physicalSpace) : result;
        if (!ctx.RoomToSpace.TryGetValue(room.UniqueId, out var space))
            return result;

        var roomTemp = ctx.Temperatures.TryGetValue(space.UniqueId, out var t) ? t : null;
        if (!ctx.SegmentsBySpace.TryGetValue(space.UniqueId, out var segments))
            segments = new List<ConstructionCollector.CollectedSegment>();

        var output = new List<ConstructionSegment>();
        var groundWallHeights = new List<double>();
        List<Curve> floorCurves = null;

        // Предварительный проход: представительная нормаль каждого элемента — направление
        // «от точки пространства к сегменту» корректно и для плановых (горизонтальных) границ.
        var normalBySource = new Dictionary<string, XYZ>();
        foreach (var cs in segments)
        {
            if (cs.OutwardNormal.GetLength() <= 0.5 || string.IsNullOrEmpty(cs.Segment.SourceId))
                continue;
            if (!HasOrientation(KindOf(cs.Segment.TypeCode)))
                continue;
            if (!normalBySource.ContainsKey(cs.Segment.SourceId))
                normalBySource[cs.Segment.SourceId] = cs.OutwardNormal;
        }

        foreach (var cs in segments)
        {
            var kind = KindOf(cs.Segment.TypeCode);
            var cls = ClassifySegment(ctx, cs, room, roomTemp, result.Problems, out var adjacentTemp, out var adjacentZoneId,
                out var environment, out var openingDiag, out var neighborDiag);
            var segment = cs.Segment.Clone();
            segment.RoomTemperature = roomTemp;
            result.ClassTally[cls.ToString()] = result.ClassTally.TryGetValue(cls.ToString(), out var tally) ? tally + 1 : 1;

            if (TraceRooms != null && (TraceRooms.Contains(room.Number ?? "") || TraceRooms.Contains(room.Name ?? ""))
                && result.SegmentTrace.Count < 250)
                result.SegmentTrace.Add((cs.Segment.TypeCode ?? "?") + " " + cls
                                        + " A=" + cs.Segment.A.ToString("0.###") + " B=" + cs.Segment.B.ToString("0.###")
                                        + (cs.IsHostedOpening ? Loc.Get("Heat_OpeningSuffix") : "")
                                        + (neighborDiag != null ? " | " + neighborDiag : "")
                                        + (openingDiag != null ? " | " + openingDiag : ""));

            if (cs.IsHostedOpening)
            {
                result.OpeningsIncluded++;
                if (result.OpeningSamples.Count < 30)
                    result.OpeningSamples.Add("INCL " + cs.Segment.TypeCode + " cls=" + cls + Loc.Get("Heat_RoomNumShort") + (room.Number ?? "?") + " " + openingDiag);
            }

            if (!CountsFor(cls, roomTemp, adjacentTemp))
                continue;

            var code = cs.Segment.TypeCode;
            if (kind == ConstructionKind.Wall && (cls == ConstructionClass.Interior || cls == ConstructionClass.ForWarmerRoom))
                code = ctx.InteriorWallCode ?? code;

            if (cs.Element is Floor && ctx.BottomLevelId != null && space.LevelId == ctx.BottomLevelId)
            {
                var floorBox = cs.Element.get_BoundingBox(null);
                if (floorBox != null)
                {
                    var mid = cs.Curve.Evaluate(0.5, true);
                    var below = new XYZ(mid.X, mid.Y, floorBox.Min.Z - 0.5);
                    if (SpatialQuery.FindRoomAnyLevel(ctx.Rooms, below) == null)
                    {
                        if (floorCurves == null)
                            floorCurves = segments.Where(s => s.Element is Floor).Select(s => s.Curve).ToList();
                        continue; // строки пола по грунту — в конце метода
                    }
                }
            }

            if (cs.Element is Wall && cls == ConstructionClass.Exterior)
            {
                var wallBox = cs.Element.get_BoundingBox(null);
                if (wallBox != null)
                {
                    var wallBottom = Meters(wallBox.Min.Z);
                    var buriedDepth = ctx.GroundLevelM - wallBottom;
                    if (buriedDepth > ToleranceM && !BuriedSideHasNeighbor(ctx, cs, wallBottom, ctx.GroundLevelM))
                    {
                        groundWallHeights.Add(buriedDepth);
                        if (_profile.GroundEdition == Sp50Edition.New)
                        {
                            output.Add(GroundWallSegment(cs, ctx.GroundCodes.groundWallNew, buriedDepth, roomTemp));
                        }
                        else
                        {
                            foreach (var zone in WallZones(cs, ctx.GroundCodes, buriedDepth, roomTemp))
                                output.Add(zone);
                        }

                        continue;
                    }
                }
            }

            Rumb? rumb = null;
            if (cls == ConstructionClass.Exterior)
            {
                if (!HasOrientation(kind))
                    result.WrongKind++;
                else
                {
                    var normal = cs.OutwardNormal;
                    if (normal.GetLength() <= 0.5 || !cs.IsVertical)
                        normalBySource.TryGetValue(cs.Segment.SourceId ?? "", out normal);
                    if (normal == null || normal.GetLength() <= 0.5)
                        result.ZeroNormal++;
                    else
                    {
                        var azimuth = OrientationMath.Azimuth(normal.X, normal.Y);
                        azimuth = OrientationMath.Offset(azimuth, ctx.NorthOffsetDeg);
                        rumb = _profile.Sectors.GetRumb(azimuth);
                        result.OrientedCount++;
                    }
                }
            }

            segment.TypeCode = code;
            segment.Orientation = rumb;
            segment.ClassName = cls == ConstructionClass.Exterior ? "наружная" : "внутренняя";
            segment.ConstructionName = NameFor(kind, cls);
            segment.SourceElementId = cs.Element?.UniqueId;
            segment.RoomName = NameNormalizer.StripDuplicateNumber(segment.RoomName, segment.RoomNumber);
            segment.BoundaryId = segment.BoundaryId ?? space.UniqueId + ":" + (segment.SourceId ?? segment.SourceElementId ?? output.Count.ToString());
            segment.BoundaryEnvironment = environment;
            segment.AdjacentZoneId = adjacentZoneId;
            segment.AdjacentTemperature = adjacentTemp;
            output.Add(segment);
        }

        EmitRoomWindows(ctx, room, space, segments, output, result);
        EmitGroundFloor(output, space, floorCurves, groundWallHeights, ctx);

        result.Segments = GroupComplexSegments(output);
        return result;
    }

    /// <summary>
    /// Запасной сбор окон по FromRoom/ToRoom (П1): для окон, не привязанных к host-стене границы
    /// (face-hosted, в проёмах и т.п.). Ориентация — по ближайшей грани пространства.
    /// </summary>
    private void EmitRoomWindows(AnalysisContext ctx, Room room, Space space,
        List<ConstructionCollector.CollectedSegment> segments, List<ConstructionSegment> output, RoomResult result)
    {
        if (!ctx.WindowsByRoom.TryGetValue(room.UniqueId, out var windows))
            return;

        // Уже выведенные через host-стену — пропускаем.
        var emitted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var cs in segments)
        {
            if (cs.IsHostedOpening && cs.Element != null)
                emitted.Add(cs.Element.UniqueId);
        }

        var approved = _profile.ConstructionTypes.Where(t => t.Approved).ToList();
        foreach (var win in windows)
        {
            if (emitted.Contains(win.UniqueId))
                continue;

            var typeDef = ConstructionCollector.MatchType(win, approved);
            if (typeDef == null)
                continue;

            var box = win.get_BoundingBox(null);
            if (box == null)
                continue;
            double width, height;
            if (ConstructionCollector.TryNominalSize(win, out var nominalW, out var nominalH))
            {
                width = Meters(nominalW);
                height = Meters(nominalH);
            }
            else
            {
                width = Meters(Math.Max(box.Max.X - box.Min.X, box.Max.Y - box.Min.Y));
                height = Meters(box.Max.Z - box.Min.Z);
            }

            // Класс — по FromRoom/ToRoom (как у проёмов).
            var phaseId = room.get_Parameter(BuiltInParameter.ROOM_PHASE)?.AsElementId();
            var phase = phaseId != null ? win.Document.GetElement(phaseId) as Phase : null;
            var from = phase != null ? win.get_FromRoom(phase) as Room : null;
            var to = phase != null ? win.get_ToRoom(phase) as Room : null;
            if (IsHeated(ctx, from) == IsHeated(ctx, to))
                continue; // межкомнатное/неотапливаемое — не учитывается

            // Ориентация — по ближайшей грани пространства (точка вставки, иначе центр габарита).
            Rumb? rumb = null;
            var winPoint = (win.Location as LocationPoint)?.Point
                           ?? new XYZ((box.Min.X + box.Max.X) / 2, (box.Min.Y + box.Max.Y) / 2, (box.Min.Z + box.Max.Z) / 2);
            if (winPoint != null)
            {
                var winHost = ctx.Ar.ToHost.OfPoint(winPoint);
                XYZ bestNormal = null;
                var best = double.MaxValue;
                foreach (var cs in segments)
                {
                    var mid = cs.Curve.Evaluate(0.5, true);
                    var d = Math.Sqrt((mid.X - winHost.X) * (mid.X - winHost.X) + (mid.Y - winHost.Y) * (mid.Y - winHost.Y));
                    if (d < best)
                    {
                        best = d;
                        bestNormal = cs.OutwardNormal;
                    }
                }

                if (bestNormal != null && bestNormal.GetLength() > 0.5)
                {
                    var azimuth = OrientationMath.Offset(OrientationMath.Azimuth(bestNormal.X, bestNormal.Y), ctx.NorthOffsetDeg);
                    rumb = _profile.Sectors.GetRumb(azimuth);
                }
            }

            output.Add(new ConstructionSegment
            {
                LevelName = ctx.HostDoc.GetElement(space.LevelId) is Level level ? level.Name : "",
                RoomNumber = room.Number ?? "",
                RoomName = NameNormalizer.StripDuplicateNumber(room.Name, room.Number),
                TypeCode = typeDef.Code,
                Orientation = rumb,
                A = Math.Round(width, 3),
                B = Math.Round(height, 3),
                ConstructionName = typeDef.Kind == ConstructionKind.Wall ? Loc.Get("Common_Wall") : Loc.Get("Common_Window"),
                ClassName = "наружная",
                FamilyType = win.Document.GetElement(win.GetTypeId())?.Name,
                SourceElementId = win.UniqueId,
                RoomInstanceId = space.UniqueId,
                BoundaryId = space.UniqueId + ":window:" + win.UniqueId,
                BoundaryEnvironment = BoundaryEnvironment.OutdoorAir,
                RoomTemperature = ctx.Temperatures.TryGetValue(space.UniqueId, out var windowRoomTemp) ? windowRoomTemp : null,
            });
            if (rumb.HasValue)
                result.OrientedCount++;
        }
    }

    public RoomResult AnalyzeSpace3D(AnalysisContext ctx, Space space)
    {
        var result = new RoomResult();
        var roomTemp = ctx.Temperatures.TryGetValue(space.UniqueId, out var temperature) ? temperature : null;
        if (!ctx.SegmentsBySpace.TryGetValue(space.UniqueId, out var segments))
            return result;

        foreach (var cs in segments)
        {
            var environment = cs.Environment;
            var adjacentTemp = cs.AdjacentTemperatureC;
            var adjacentZoneId = cs.AdjacentZoneId;
            ConstructionClass cls;
            if (environment == BoundaryEnvironment.SameZone)
                continue;
            if (environment == BoundaryEnvironment.OutdoorAir || environment == BoundaryEnvironment.Ground)
            {
                cls = ConstructionClass.Exterior;
            }
            else if (environment == BoundaryEnvironment.AdjacentZone && roomTemp.HasValue && adjacentTemp.HasValue)
            {
                cls = TemperatureDeltaClassifier.Classify(roomTemp, adjacentTemp, false, _profile.DeltaThreshold);
            }
            else
            {
                cls = ConstructionClass.RequiresCheck;
            }
            if (cs.DiagnosticCode == BoundaryDiagnosticCode.AmbiguousSource
                || cs.DiagnosticCode == BoundaryDiagnosticCode.FreeFace
                || cs.DiagnosticCode == BoundaryDiagnosticCode.UnsupportedSurface
                || cs.DiagnosticCode == BoundaryDiagnosticCode.IncompleteShell)
                cls = ConstructionClass.RequiresCheck;

            var kind = KindOf(cs.Segment.TypeCode);
            result.ClassTally[cls.ToString()] = result.ClassTally.TryGetValue(cls.ToString(), out var tally) ? tally + 1 : 1;
            if (cs.IsHostedOpening)
                result.OpeningsIncluded++;
            if (TraceRooms != null && (TraceRooms.Contains(space.Number ?? "") || TraceRooms.Contains(space.Name ?? "")))
            {
                result.SegmentTrace.Add(cs.Segment.TypeCode + " " + cls + " " + environment
                    + " gross=" + cs.GrossAreaM2.ToString("0.###") + " union=" + cs.OpeningUnionAreaM2.ToString("0.###")
                    + " net=" + cs.OpaqueNetAreaM2.ToString("0.###") + " filling=" + cs.FillingAreaM2.ToString("0.###")
                    + " | " + cs.ClassificationEvidence);
            }

            var segment = cs.Segment.Clone();
            segment.RoomTemperature = roomTemp;
            segment.AdjacentTemperature = adjacentTemp;
            segment.AdjacentZoneId = adjacentZoneId;
            segment.AdjacentRegime = cs.AdjacentRegime;
            segment.BoundaryEnvironment = cs.DiagnosticCode == BoundaryDiagnosticCode.None ? environment : BoundaryEnvironment.Unknown;
            segment.SourceElementId = cs.Element?.UniqueId;
            segment.RoomName = NameNormalizer.StripDuplicateNumber(segment.RoomName, segment.RoomNumber);
            if (kind == ConstructionKind.Wall && cls != ConstructionClass.Exterior)
                segment.TypeCode = ctx.InteriorWallCode ?? segment.TypeCode;

            Rumb? rumb = null;
            if (environment == BoundaryEnvironment.OutdoorAir && HasOrientation(kind))
            {
                var normal = cs.OutwardNormal;
                if (normal == null || normal.GetLength() <= 0.5)
                {
                    result.ZeroNormal++;
                }
                else
                {
                    var azimuth = OrientationMath.Offset(OrientationMath.Azimuth(normal.X, normal.Y), ctx.NorthOffsetDeg);
                    rumb = _profile.Sectors.GetRumb(azimuth);
                    result.OrientedCount++;
                }
            }
            segment.Orientation = rumb;
            segment.ClassName = environment == BoundaryEnvironment.OutdoorAir || environment == BoundaryEnvironment.Ground
                ? "наружная" : "внутренняя";
            if (environment == BoundaryEnvironment.Ground)
                segment.TypeCode = cs.FaceKind == BoundaryFaceKind.Side ? ctx.GroundCodes.groundWallNew : ctx.GroundCodes.groundFloorNew;
            segment.ConstructionName = environment == BoundaryEnvironment.Ground
                ? (cs.FaceKind == BoundaryFaceKind.Side ? Loc.Get("Heat_WallOnGround") : Loc.Get("Heat_FloorOnGround"))
                : NameFor(kind, cls);
            result.Segments.Add(segment);
        }
        return result;
    }

    /// <summary>Сборка снапшота из готовых результатов помещений (агрегация + сводка).</summary>
    public AnalysisSnapshot Finalize(AnalysisContext ctx, AnalysisScope scope, List<RoomResult> roomResults)
    {
        var allSegments = new List<ConstructionSegment>();
        var allProblems = new List<ProblemItem>();
        foreach (var roomResult in roomResults)
        {
            allSegments.AddRange(roomResult.Segments);
            allProblems.AddRange(roomResult.Problems);
        }

        var scopeIds = new HashSet<string>(SpatialCollector.Spaces(ctx.HostDoc)
            .Where(space => scope.Kind == AnalysisScopeKind.WholeModel
                || scope.Kind == AnalysisScopeKind.SingleSpace && scope.SpaceIds != null && scope.SpaceIds.Contains(space.UniqueId)
                || scope.Kind == AnalysisScopeKind.Level && ctx.HostDoc.GetElement(space.LevelId) is Level level && level.Name == scope.LevelName)
            .Select(space => space.UniqueId), StringComparer.Ordinal);
        allProblems.AddRange(ctx.SpaceProblems.Where(problem => string.IsNullOrEmpty(problem.ZoneId) || scopeIds.Contains(problem.ZoneId)));

        // Все температуры = 0 — расчёт формально пройдёт, но классификация будет «всё холодное».
        var tempValues = ctx.Temperatures.Values.Where(t => t.HasValue).Select(t => t.Value).ToList();
        if (tempValues.Count > 0 && tempValues.All(t => t <= 0.0))
            allProblems.Add(new ProblemItem
            {
                Kind = ProblemKind.NoTemperature,
                Message = Loc.Get("Heat_AllTempsZeroWarning"),
            });

        var aggregation = ResultsAggregator.Aggregate(allSegments);
        foreach (var warning in aggregation.Warnings)
            allProblems.Add(new ProblemItem { Kind = ProblemKind.Other, Message = warning });

        return new AnalysisSnapshot
        {
            CreatedUtc = DateTime.UtcNow,
            Scope = scope,
            Rows = aggregation.Rows,
            PhysicalRows = ResultsAggregator.PhysicalRows(allSegments),
            PhysicalBoundaries = ctx.PhysicalBoundaries.Where(boundary => scopeIds.Contains(boundary.ZoneAId) || scopeIds.Contains(boundary.ZoneBId)).ToList(),
            Problems = allProblems,
            UnapprovedTypes = ctx.Unapproved,
            Summary = new AnalysisSummary
            {
                SpacesTotal = scope.SpaceCount,
                SpacesDone = roomResults.Count,
                ConstructionsDone = aggregation.Rows.Count,
                ProblemsCount = allProblems.Count(p => !p.Resolved),
                HasErrors = allProblems.Any(p => p.Kind == ProblemKind.NorthMissing || p.Kind == ProblemKind.Unclassified
                    || p.Kind == ProblemKind.NoBoundary),
            },
        };
    }

    private ConstructionClass ClassifySegment(
        AnalysisContext ctx,
        ConstructionCollector.CollectedSegment cs, Room room, double? roomTemp,
        List<ProblemItem> problems, out double? adjacentTemp, out string adjacentZoneId,
        out BoundaryEnvironment environment, out string openingDiag, out string neighborDiag)
    {
        adjacentTemp = null;
        adjacentZoneId = null;
        environment = BoundaryEnvironment.Unknown;
        openingDiag = null;
        neighborDiag = null;

        // Проёмы (П3/П4): наружность по FromRoom/ToRoom в фазе текущего помещения —
        // ровно одна сторона отапливаемая (улица/неотапливаемое ↔ отапливаемое).
        if (cs.IsHostedOpening && cs.Element is FamilyInstance opening)
        {
            var phaseId = room?.get_Parameter(BuiltInParameter.ROOM_PHASE)?.AsElementId();
            var phase = phaseId != null ? opening.Document.GetElement(phaseId) as Phase : null;
            var from = phase != null ? opening.get_FromRoom(phase) as Room : null;
            var to = phase != null ? opening.get_ToRoom(phase) as Room : null;
            var heatedFrom = IsHeated(ctx, from);
            var heatedTo = IsHeated(ctx, to);
            openingDiag = "from=" + (from != null ? "№" + from.Number : "улица") + (heatedFrom ? Loc.Get("Common_HeatingParen") : Loc.Get("Common_CoolingParen"))
                          + TempOf(ctx, from)
                          + " to=" + (to != null ? "№" + to.Number : "улица") + (heatedTo ? Loc.Get("Common_HeatingParen") : Loc.Get("Common_CoolingParen"))
                          + TempOf(ctx, to);
            var adjacentRoom = from != null && from.UniqueId != room?.UniqueId ? from : to;
            if (adjacentRoom == null)
            {
                environment = BoundaryEnvironment.OutdoorAir;
                return ConstructionClass.Exterior;
            }

            adjacentZoneId = adjacentRoom.UniqueId;
            adjacentTemp = TemperatureOf(ctx, adjacentRoom);
            if (!adjacentTemp.HasValue)
            {
                problems.Add(new ProblemItem
                {
                    Kind = ProblemKind.NoTemperature,
                    Message = Loc.Get("Heat_AdjacentRoomTempMissing") + (adjacentRoom.Number ?? "?") + Loc.Get("Heat_ConstructionNeedsCheck"),
                    ElementId = adjacentRoom.UniqueId,
                    RoomNumber = cs.Segment.RoomNumber,
                });
                return ConstructionClass.RequiresCheck;
            }
            environment = BoundaryEnvironment.AdjacentZone;
            return TemperatureDeltaClassifier.Classify(roomTemp, adjacentTemp, false, _profile.DeltaThreshold);
        }

        var mid = cs.Curve.Evaluate(0.5, true);
        var outside = mid + cs.OutwardNormal * OffsetFeet;
        // Помещения — в координатах документа АР (связь): переводим точку из хоста.
        var outsideAr = ctx.Ar.ToAr.OfPoint(outside);
        var neighborRoom = FindNeighborRoomPlanar(ctx, room, outsideAr);

        if (neighborRoom == null)
        {
            // Шахта/колодец за стеной — не улица: точка за границей попадает в пространство
            // хоста (ОВиК моделирует шахты пространствами) → внутренняя пустота, не наружная.
            if (InsideHostSpace(ctx, outside))
            {
                neighborDiag = Loc.Get("Heat_ShaftNotOutdoor");
                return ConstructionClass.RequiresCheck;
            }

            // Шахта без пространства ОВиК: сканируем узкий диапазон по нормали наружу.
            // Это надёжнее одной точки: зазор и смещение соседних помещений могут отличаться.
            var forwardRoom = FindAnyRoomAlongRay(ctx, room, mid, cs.OutwardNormal, out var hitDistance);
            if (forwardRoom != null)
            {
                var hitEndDistance = Math.Min(hitDistance + ShaftProbeStepFeet, ShaftProbeMaxFeet);
                neighborDiag = Loc.Get("Heat_ShaftAheadPrefix") + (forwardRoom.Number ?? "?") + ", "
                    + (hitDistance * 304.8).ToString("0") + "–"
                    + (hitEndDistance * 304.8).ToString("0") + Loc.Get("Heat_NotOutdoorSuffix");
                adjacentZoneId = forwardRoom.UniqueId;
                adjacentTemp = TemperatureOf(ctx, forwardRoom);
                if (!adjacentTemp.HasValue)
                    return ConstructionClass.RequiresCheck;
                environment = BoundaryEnvironment.AdjacentZone;
                return TemperatureDeltaClassifier.Classify(roomTemp, adjacentTemp, false, _profile.DeltaThreshold);
            }

            neighborDiag = "улица" + NearestRoomDiag(ctx, outsideAr);
            environment = BoundaryEnvironment.OutdoorAir;
            return ConstructionClass.Exterior; // Предварительная классификация до 3D-проверки оболочки.
        }

        adjacentZoneId = neighborRoom.UniqueId;
        if (!ctx.RoomToSpace.TryGetValue(neighborRoom.UniqueId, out var neighborSpace))
        {
            var arTemp = ReadArRoomTemperature(neighborRoom);
            neighborDiag = Loc.Get("Heat_NeighborNumPrefix") + (neighborRoom.Number ?? "?") + Loc.Get("Heat_NoSpaceArTemp") + (arTemp?.ToString("0.#") ?? "—");
            if (arTemp.HasValue)
            {
                adjacentTemp = arTemp;
                environment = BoundaryEnvironment.AdjacentZone;
                if (roomTemp.HasValue)
                    return TemperatureDeltaClassifier.Classify(roomTemp, arTemp, adjacentIsExterior: false, _profile.DeltaThreshold);
            }

            problems.Add(new ProblemItem
            {
                Kind = ProblemKind.NoAdjacentSpace,
                Message = Loc.Get("Heat_AdjacentRoomNumPrefix") + (neighborRoom.Number ?? "?") + Loc.Get("Heat_NoSpaceCheckSuffix"),
                ElementId = cs.Element?.UniqueId,
                RoomNumber = cs.Segment.RoomNumber,
            });
            return ConstructionClass.RequiresCheck;
        }

        adjacentZoneId = neighborSpace.UniqueId;
        adjacentTemp = ctx.Temperatures.TryGetValue(neighborSpace.UniqueId, out var t2) ? t2 : null;
        neighborDiag = Loc.Get("Heat_NeighborNumPrefix") + (neighborRoom.Number ?? "?") + " t=" + (adjacentTemp?.ToString("0.#") ?? "—");
        if (!adjacentTemp.HasValue)
        {
            problems.Add(new ProblemItem
            {
                Kind = ProblemKind.NoTemperature,
                Message = Loc.Get("Heat_AdjacentRoomTempMissing") + (neighborRoom.Number ?? "?") + Loc.Get("Heat_ConstructionNeedsCheck"),
                ElementId = neighborRoom.UniqueId,
                RoomNumber = cs.Segment.RoomNumber,
            });
            return ConstructionClass.RequiresCheck;
        }

        environment = BoundaryEnvironment.AdjacentZone;
        if (!roomTemp.HasValue)
        {
            problems.Add(new ProblemItem
            {
                Kind = ProblemKind.NoTemperature,
                Message = Loc.Get("Heat_RoomTempMissing") + cs.Segment.RoomNumber + Loc.Get("Heat_ConstructionNeedsCheck"),
                ElementId = room?.UniqueId,
                RoomNumber = cs.Segment.RoomNumber,
            });
            return ConstructionClass.RequiresCheck;
        }

        return TemperatureDeltaClassifier.Classify(roomTemp, adjacentTemp, adjacentIsExterior: false, _profile.DeltaThreshold);
    }

    /// <summary>Отапливаемое помещение: есть пространство и температура выше +5 °C.</summary>
    private bool IsHeated(AnalysisContext ctx, Room room)
    {
        if (room == null)
            return false;
        if (!ctx.RoomToSpace.TryGetValue(room.UniqueId, out var space))
            return false;
        return ctx.Temperatures.TryGetValue(space.UniqueId, out var temp) && temp.HasValue && temp.Value > 5.0;
    }

    /// <summary>Температура помещения для диагностики (строка вида « t=20»).</summary>
    private static string TempOf(AnalysisContext ctx, Room room)
    {
        if (room == null || !ctx.RoomToSpace.TryGetValue(room.UniqueId, out var space))
            return "";
        if (!ctx.Temperatures.TryGetValue(space.UniqueId, out var temp) || !temp.HasValue)
            return " t=—";
        return " t=" + temp.Value.ToString("0.#");
    }

    private static double? TemperatureOf(AnalysisContext ctx, Room room)
    {
        if (room == null || !ctx.RoomToSpace.TryGetValue(room.UniqueId, out var space))
            return null;
        return ctx.Temperatures.TryGetValue(space.UniqueId, out var temperature) ? temperature : null;
    }

    /// <summary>Температура параметра помещения АР в °C с преобразованием единиц Revit.</summary>
    private double? ReadArRoomTemperature(Room room)
    {
        if (room == null)
            return null;
        var parameter = room.LookupParameter(_profile.Mapping.TemperatureParam) ?? room.LookupParameter(Loc.Get("Common_Temperature"));
        if (parameter == null || !parameter.HasValue)
            return null;
        if (!ParamValue.TryReadDouble(parameter, SpecTypeId.HvacTemperature, out var value))
            return null;
        return value > -100.0 && value < 100.0 ? (double?)value : null;
    }

    /// <summary>Диагностика для «улицы»: ближайшее помещение (любой этаж) к точке за границей.</summary>
    private string NearestRoomDiag(AnalysisContext ctx, XYZ pointAr)
    {
        Room nearest = null;
        var best = double.MaxValue;
        foreach (var candidate in ctx.Rooms)
        {
            var p = (candidate.Location as LocationPoint)?.Point;
            if (p == null)
                continue;
            var d = Math.Sqrt((p.X - pointAr.X) * (p.X - pointAr.X) + (p.Y - pointAr.Y) * (p.Y - pointAr.Y));
            if (d < best)
            {
                best = d;
                nearest = candidate;
            }
        }

        if (nearest == null)
            return "";
        var level = ctx.Ar.Doc.GetElement(nearest.LevelId) as Level;
        return Loc.Get("Heat_NearestNumPrefix") + (nearest.Number ?? "?") + " «" + (nearest.Name ?? "") + Loc.Get("Common_Into") + (best * 304.8).ToString("0") + Loc.Get("Heat_LevelSuffix") + (level?.Name ?? "?") + ")";
    }

    /// <summary>Точка (host coords) внутри любого пространства хоста — внутренняя пустота (шахта), не улица.</summary>
    private static bool InsideHostSpace(AnalysisContext ctx, XYZ pointHost)
    {
        foreach (var poly in ctx.HostSpacePolys)
        {
            if (SpatialQuery.PointInPolygonXY(poly, pointHost.X, pointHost.Y))
                return true;
        }

        return false;
    }

    /// <summary>Смежное помещение — плановый контур; только тот же этаж (отметка ±1 м или то же имя уровня).
    /// Кросс-этажный fallback убран: фасадная стена получала «соседа» из подвала/первого этажа
    /// и уходила в RequiresCheck — терялась вся наружная стена типового этажа.</summary>
    private Room FindNeighborRoomPlanar(AnalysisContext ctx, Room current, XYZ pointAr)
    {
        var currentLevel = ctx.Ar.Doc.GetElement(current.LevelId) as Level;
        var currentElev = currentLevel?.Elevation ?? 0.0;
        var currentLevelName = currentLevel?.Name;
        foreach (var candidate in ctx.Rooms)
        {
            if (candidate.Id == current.Id)
                continue;

            var poly = PolygonOf(ctx, candidate);
            if (poly.Count < 3 || !SpatialQuery.PointInPolygonXY(poly, pointAr.X, pointAr.Y))
                continue;

            var candidateLevel = ctx.Ar.Doc.GetElement(candidate.LevelId) as Level;
            var elev = candidateLevel?.Elevation ?? 0.0;
            if (Math.Abs(elev - currentElev) < 3.3 // ~1 м
                || string.Equals(candidateLevel?.Name, currentLevelName, StringComparison.OrdinalIgnoreCase))
                return candidate;
        }

        return null; // за границей на этом этаже никого — улица
    }

    /// <summary>Первое помещение любого этажа, пересечённое лучом наружу от стены.</summary>
    private Room FindAnyRoomAlongRay(AnalysisContext ctx, Room current, XYZ midHost, XYZ outward, out double hitDistance)
    {
        var candidates = ctx.Rooms.Where(candidate => candidate.Id != current.Id).ToList();
        var polygons = candidates
            .Select(candidate => (IReadOnlyList<(double X, double Y)>)PolygonOf(ctx, candidate))
            .ToList();
        var startAr = ctx.Ar.ToAr.OfPoint(midHost);
        var directionAr = ctx.Ar.ToAr.OfVector(outward);
        var index = PlanarProbeRules.FindFirstPolygonAlongRay(
            polygons,
            startAr.X, startAr.Y,
            directionAr.X, directionAr.Y,
            ShaftProbeMinFeet, ShaftProbeMaxFeet, ShaftProbeStepFeet,
            out hitDistance);
        return index >= 0 ? candidates[index] : null;
    }

    private static List<(double X, double Y)> PolygonOf(AnalysisContext ctx, Room room)
    {
        if (!ctx.RoomPolygons.TryGetValue(room.Id, out var polygon))
        {
            polygon = SpatialQuery.OuterPolygon(room);
            ctx.RoomPolygons[room.Id] = polygon;
        }

        return polygon;
    }

    private static Phase LastPhase(Document doc)
    {
        return doc.Phases.Cast<Phase>().LastOrDefault();
    }

    private static string LevelName(Document doc, ElementId levelId)
    {
        return doc.GetElement(levelId) is Level level ? level.Name : "";
    }

    /// <summary>Наименование конструкции по виду и классу (П7).</summary>
    private static string NameFor(ConstructionKind kind, ConstructionClass cls)
    {
        var exterior = cls == ConstructionClass.Exterior;
        switch (kind)
        {
            case ConstructionKind.Wall: return exterior ? Loc.Get("Heat_ExternalWall") : Loc.Get("Heat_InternalWall");
            case ConstructionKind.InteriorWall: return Loc.Get("Heat_InternalWall");
            case ConstructionKind.Window: return exterior ? Loc.Get("Common_Window") : Loc.Get("Heat_InternalWindow");
            case ConstructionKind.Door: return exterior ? Loc.Get("Heat_ExternalDoor") : Loc.Get("Heat_InternalDoor");
            case ConstructionKind.Gate: return exterior ? Loc.Get("Heat_ExternalGate") : Loc.Get("Heat_InternalGate");
            case ConstructionKind.Skylight: return Loc.Get("Heat_Skylight");
            case ConstructionKind.Roof: return Loc.Get("Common_Roof");
            case ConstructionKind.Floor: return Loc.Get("Common_FloorSlab");
            case ConstructionKind.GroundFloor: return Loc.Get("Heat_FloorOnGround");
            case ConstructionKind.GroundWall: return Loc.Get("Heat_WallOnGround");
            default: return Loc.Get("Results_Construction");
        }
    }

    private static bool CountsFor(ConstructionClass cls, double? roomTemp, double? adjacentTemp)
    {
        if (cls == ConstructionClass.Exterior || cls == ConstructionClass.Interior)
            return true;
        if (cls == ConstructionClass.ForWarmerRoom)
            return roomTemp.HasValue && adjacentTemp.HasValue;
        return false; // RequiresCheck — в проблемных, в расчёт не включается
    }

    private double NorthOffset(Document doc, List<ProblemItem> problems, out bool blocked)
    {
        blocked = false;
        if (_profile.North == NorthMode.ProjectNorth)
            return 0.0;

        var position = doc.ActiveProjectLocation?.GetProjectPosition(XYZ.Zero);
        if (position == null)
        {
            problems.Add(new ProblemItem
            {
                Kind = ProblemKind.NorthMissing,
                Message = Loc.Get("Heat_TrueNorthNotSet"),
            });
            blocked = true;
            return 0.0;
        }

        return -position.Angle * 180.0 / Math.PI;
    }

    /// <summary>Уровень земли: топотело/отметка/0.000 в документе АР, результат — в координатах хоста, м.</summary>
    private double GroundLevelInHost(ArSource ar)
    {
        var zAr = DetectGroundLevel(ar.Doc, SpaceService.CollectRooms(ar.Doc));
        var hostPoint = ar.ToHost.OfPoint(new XYZ(0.0, 0.0, Feet(zAr)));
        return Meters(hostPoint.Z);
    }

    private double DetectGroundLevel(Document doc, List<Room> rooms)
    {
        var minX = double.MaxValue; var minY = double.MaxValue;
        var maxX = double.MinValue; var maxY = double.MinValue;
        foreach (var room in rooms)
        {
            var box = room.get_BoundingBox(null);
            if (box == null)
                continue;
            minX = Math.Min(minX, box.Min.X); minY = Math.Min(minY, box.Min.Y);
            maxX = Math.Max(maxX, box.Max.X); maxY = Math.Max(maxY, box.Max.Y);
        }

        double? ground = null;
        if (maxX > minX)
        {
            var pad = 30.0;
            foreach (var topo in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_Topography))
            {
                foreach (var geometry in topo.get_Geometry(new Options()))
                {
                    IEnumerable<GeometryObject> objects = geometry is GeometryInstance instance
                        ? instance.GetSymbolGeometry()
                        : new[] { geometry };
                    foreach (var obj in objects)
                    {
                        if (!(obj is Mesh mesh))
                            continue;
                        foreach (var vertex in mesh.Vertices)
                        {
                            if (vertex.X < minX - pad || vertex.X > maxX + pad || vertex.Y < minY - pad || vertex.Y > maxY + pad)
                                continue;
                            var z = Meters(vertex.Z);
                            ground = ground.HasValue ? Math.Max(ground.Value, z) : z;
                        }
                    }
                }
            }
        }

        return ground ?? _profile.GroundLevelOffset ?? 0.0;
    }

    private static ElementId BottomLevelId(Document doc, List<Space> spaces)
    {
        Level best = null;
        foreach (var space in spaces)
        {
            if (doc.GetElement(space.LevelId) is Level level && (best == null || level.Elevation < best.Elevation))
                best = level;
        }

        return best?.Id;
    }

    private double? ReadTemperature(Space space)
    {
        var parameter = space.LookupParameter(_profile.Mapping.TemperatureParam);
        return parameter != null && ParamValue.TryReadDouble(parameter, SpecTypeId.HvacTemperature, out var value) ? value : (double?)null;
    }

    private ConstructionKind KindOf(string code)
    {
        foreach (var type in _profile.ConstructionTypes)
        {
            if (type.Code == code)
                return type.Kind;
        }

        return ConstructionKind.Wall;
    }

    private string InteriorWallCode()
    {
        foreach (var type in _profile.ConstructionTypes)
        {
            if (type.Approved && type.Kind == ConstructionKind.InteriorWall)
                return type.Code;
        }

        return null;
    }

    private (string groundFloorNew, string groundWallNew, Func<int, string> floorZone, Func<int, string> wallZone) GroundCodes()
    {
        string Find(ConstructionKind kind, string fallback)
        {
            foreach (var type in _profile.ConstructionTypes)
            {
                if (type.Approved && type.Kind == kind)
                    return type.Code;
            }

            return fallback;
        }

        string ZoneCode(ConstructionKind kind, string prefix, int zone)
        {
            foreach (var type in _profile.ConstructionTypes)
            {
                if (type.Kind == kind && string.Equals(type.Code, prefix + zone, StringComparison.OrdinalIgnoreCase))
                    return type.Code;
            }

            return prefix + zone;
        }

        return (
            Find(ConstructionKind.GroundFloor, "ПЛ"),
            Find(ConstructionKind.GroundWall, "НСГ"),
            zone => ZoneCode(ConstructionKind.GroundFloor, "ПЛ", zone),
            zone => ZoneCode(ConstructionKind.GroundWall, "НСГ", zone));
    }

    private static bool HasOrientation(ConstructionKind kind)
    {
        return kind == ConstructionKind.Wall || kind == ConstructionKind.Window
            || kind == ConstructionKind.Door || kind == ConstructionKind.Gate;
    }

    private static bool BuriedSideHasNeighbor(
        AnalysisContext ctx, ConstructionCollector.CollectedSegment cs, double wallBottomM, double groundLevelM)
    {
        var mid = cs.Curve.Evaluate(0.5, true);
        var buriedZFeet = Feet((wallBottomM + groundLevelM) / 2.0);
        var testHost = new XYZ(mid.X + cs.OutwardNormal.X * OffsetFeet, mid.Y + cs.OutwardNormal.Y * OffsetFeet, buriedZFeet);
        var testAr = ctx.Ar.ToAr.OfPoint(testHost);
        return SpatialQuery.FindRoomAnyLevel(ctx.Rooms, testAr) != null;
    }

    private ConstructionSegment GroundWallSegment(ConstructionCollector.CollectedSegment cs, string code, double buriedDepthM, double? roomTemp)
    {
        var result = cs.Segment.Clone();
        result.ClassName = "наружная";
        result.ConstructionName = Loc.Get("Heat_WallOnGround");
        result.TypeCode = code;
        result.Orientation = null;
        result.B = Math.Round(buriedDepthM, 3);
        result.FOverride = null;
        result.BoundaryId = cs.Segment.RoomInstanceId + ":ground-wall:" + cs.Segment.SourceId;
        result.BoundaryEnvironment = BoundaryEnvironment.Ground;
        result.RoomTemperature = roomTemp;
        result.SourceElementId = cs.Element?.UniqueId;
        return result;
    }

    /// <summary>Старая редакция СП 50: зоны стены по высоте заглублённой части от уровня земли вниз, полосы по 2 м.</summary>
    private static IEnumerable<ConstructionSegment> WallZones(
        ConstructionCollector.CollectedSegment cs, (string groundFloorNew, string groundWallNew, Func<int, string> floorZone, Func<int, string> wallZone) codes,
        double buriedDepthM, double? roomTemp)
    {
        for (var zone = 1; zone <= 4; zone++)
        {
            var fromGround = zone * Sp50GroundZones.StripWidth;
            var strip = Math.Min(buriedDepthM, fromGround) - Math.Min(buriedDepthM, (zone - 1) * Sp50GroundZones.StripWidth);
            if (strip <= ToleranceM)
                break;

            var result = cs.Segment.Clone();
            result.ClassName = "наружная";
            result.ConstructionName = Loc.Get("Heat_WallOnGround");
            result.TypeCode = codes.wallZone(zone);
            result.Orientation = null;
            result.B = Math.Round(strip, 3);
            result.FOverride = null;
            result.BoundaryId = cs.Segment.RoomInstanceId + ":ground-wall:" + cs.Segment.SourceId + ":" + zone;
            result.BoundaryEnvironment = BoundaryEnvironment.Ground;
            result.RoomTemperature = roomTemp;
            result.SourceElementId = cs.Element?.UniqueId;
            yield return result;
        }
    }

    /// <summary>Строки пола по грунту помещения: новая редакция — одна строка ПЛ общей площадью; старая — зоны ПЛ1–ПЛ4.</summary>
    private void EmitGroundFloor(
        List<ConstructionSegment> output, Space space, List<Curve> floorCurves, List<double> buriedWallHeights,
        AnalysisContext ctx)
    {
        if (floorCurves == null || floorCurves.Count < 3)
            return;

        var levelName = ctx.HostDoc.GetElement(space.LevelId) is Level level ? level.Name : "";
        var roomNumber = space.Number ?? "";
        var roomName = space.Name ?? "";
        var roomTemp = ctx.Temperatures.TryGetValue(space.UniqueId, out var temperature) ? temperature : null;
        var area = FloorLoopArea(floorCurves);
        if (!area.HasValue)
        {
            _log.Problems.Add(Loc.Get("Heat_FloorOnGroundRoom") + roomNumber + Loc.Get("Heat_FloorContourOpen"));
            return;
        }

        if (_profile.GroundEdition == Sp50Edition.New)
        {
            output.Add(new ConstructionSegment
            {
                ClassName = "наружная",
                ConstructionName = Loc.Get("Heat_FloorOnGround"),
                LevelName = levelName,
                RoomNumber = roomNumber,
                RoomName = roomName,
                TypeCode = ctx.GroundCodes.groundFloorNew,
                Orientation = null,
                A = 0.0,
                B = 0.0,
                FOverride = Math.Round(area.Value, 3),
                SourceId = "ground-floor:" + space.UniqueId,
                RoomInstanceId = space.UniqueId,
                BoundaryId = "ground-floor:" + space.UniqueId,
                BoundaryEnvironment = BoundaryEnvironment.Ground,
                RoomTemperature = roomTemp,
            });
            return;
        }

        var effective = buriedWallHeights.Count > 0 ? buriedWallHeights.Average() / 2.0 : Sp50GroundZones.StripWidth;
        var offsets = new[]
        {
            0.0,
            effective,
            effective + Sp50GroundZones.StripWidth,
            effective + 2.0 * Sp50GroundZones.StripWidth,
        };

        double? previous = area;
        for (var zone = 1; zone <= 4; zone++)
        {
            double inner;
            if (zone == 4)
            {
                inner = 0.0; // зона IV — остальная площадь
            }
            else
            {
                inner = InsetArea(floorCurves, offsets[zone]) ?? 0.0;
            }

            var zoneArea = Math.Max((previous ?? 0.0) - inner, 0.0);
            previous = inner;
            if (zoneArea <= ToleranceM)
                break;

            var width = zone == 1 ? effective : Sp50GroundZones.StripWidth;
            output.Add(new ConstructionSegment
            {
                ClassName = "наружная",
                ConstructionName = Loc.Get("Heat_FloorOnGround"),
                LevelName = levelName,
                RoomNumber = roomNumber,
                RoomName = roomName,
                TypeCode = ctx.GroundCodes.floorZone(zone),
                Orientation = null,
                A = Math.Round(width, 3),
                B = Math.Round(zoneArea / width, 3),
                FOverride = Math.Round(zoneArea, 3),
                SourceId = "ground-floor:" + space.UniqueId + ":" + zone,
                RoomInstanceId = space.UniqueId,
                BoundaryId = "ground-floor:" + space.UniqueId + ":" + zone,
                BoundaryEnvironment = BoundaryEnvironment.Ground,
                RoomTemperature = roomTemp,
            });
        }
    }

    /// <summary>Площадь контура пола, вдвинутого внутрь на offset м; null — если offset неприменим.</summary>
    private static double? InsetArea(List<Curve> curves, double offsetM)
    {
        if (curves.Count == 0 || offsetM <= 0.0)
            return null;

        try
        {
            var loop = CurveLoop.Create(curves);
            var fullArea = LoopAreaM2(loop);
            var inset = CurveLoop.CreateViaOffset(loop, Feet(-offsetM), XYZ.BasisZ);
            var area = LoopAreaM2(inset);
            if (area >= fullArea)
            {
                inset = CurveLoop.CreateViaOffset(loop, Feet(offsetM), XYZ.BasisZ);
                area = LoopAreaM2(inset);
            }

            return area < fullArea ? area : (double?)null;
        }
        catch
        {
            return null;
        }
    }

    private static double? FloorLoopArea(List<Curve> curves)
    {
        if (curves.Count < 3)
            return null;

        try
        {
            return LoopAreaM2(CurveLoop.Create(curves));
        }
        catch
        {
            return null;
        }
    }

    private static double LoopAreaM2(CurveLoop loop)
    {
        var points = new List<(double X, double Y)>();
        foreach (var curve in loop)
        {
            foreach (var point in curve.Tessellate())
                points.Add((Meters(point.X), Meters(point.Y)));
        }

        return PolygonArea.Shoelace(points);
    }

    /// <summary>Сложные конструкции (несколько плоскостей): участки одного элемента в одном секторе объединяются (ТЗ п. 3.8.6).</summary>
    private static List<ConstructionSegment> GroupComplexSegments(List<ConstructionSegment> segments)
    {
        var merged = new List<ConstructionSegment>();
        var index = new Dictionary<string, ConstructionSegment>();
        foreach (var segment in segments)
        {
            if (string.IsNullOrEmpty(segment.SourceId) || segment.Orientation == null)
            {
                merged.Add(segment);
                continue;
            }

            var key = segment.LevelName + "|" + segment.RoomInstanceId + "|" + segment.TypeCode + "|"
                      + segment.Orientation.Value + "|" + segment.SourceId + "|" + segment.AdjacentZoneId;
            if (index.TryGetValue(key, out var existing))
            {
                var actualArea = (existing.FOverride ?? existing.A * existing.B) + (segment.FOverride ?? segment.A * segment.B);
                existing.A += segment.A;
                existing.B = Math.Max(existing.B, segment.B);
                existing.FOverride = actualArea;
            }
            else
            {
                index[key] = segment;
                merged.Add(segment);
            }
        }

        return merged;
    }

    private static double Meters(double feet)
    {
        return UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Meters);
    }

    private static double Feet(double meters)
    {
        return UnitUtils.ConvertToInternalUnits(meters, UnitTypeId.Meters);
    }
}
