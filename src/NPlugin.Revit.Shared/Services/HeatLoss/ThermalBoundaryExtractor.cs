using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Mechanical;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Rules;
using NPlugin.Core.HeatLoss.Settings;
using NPlugin.Infrastructure;

namespace NPlugin.Services;

internal sealed class ThermalBoundaryExtractor : IDisposable
{
    private const double AreaEpsilon = 0.000001;
    private readonly HeatLossProfile _profile;
    private readonly SessionLog _log;
    private readonly List<ConstructionTypeDef> _approved;
    private readonly List<ConstructionTypeDef> _unapproved;
    private readonly List<PhysicalBoundarySnapshot> _boundaries = new List<PhysicalBoundarySnapshot>();
    private readonly Dictionary<string, string> _roomBySpace = new Dictionary<string, string>(StringComparer.Ordinal);
    private Document _hostDoc;
    private BoundarySourceIndex _sources;
    private ConstructionCollector.CollectionResult _result;
    private List<SpaceGeometry> _spaces;
    private List<Space> _pendingSpaces;
    private SpatialElementGeometryCalculator _calculator;
    private ArSource _ar;
    private int _preparedSpaces;
    public int PreparationTotal => _pendingSpaces?.Count ?? 0;
    public int PreparedSpaces => _preparedSpaces;
    private int _faceIndex;
    private int _nextSpace;
    public int TotalSpaces => _spaces?.Count ?? 0;
    public int ProcessedSpaces => _nextSpace;
    private double? _confirmedGroundPlaneFeet;

    public ThermalBoundaryExtractor(HeatLossProfile profile, SessionLog log)
    {
        _profile = profile;
        _log = log;
        _approved = profile.ConstructionTypes.Where(item => item.Approved).ToList();
        _unapproved = profile.ConstructionTypes.Where(item => !item.Approved).ToList();
    }

    public ConstructionCollector.CollectionResult Collect(Document hostDoc, ArSource ar)
    {
        try
        {
            BeginCollect(hostDoc, ar);
            while (PrepareNextSpace()) { }
            FinishPreparation();
            while (ProcessNextSpace()) { }
            return FinishCollect();
        }
        finally { Dispose(); }
    }

    public void BeginCollect(Document hostDoc, ArSource ar)
    {
        _hostDoc = hostDoc;
        _result = new ConstructionCollector.CollectionResult();
        _result.SpaceProblems.AddRange(SpaceService.CheckBoundaryLinks(hostDoc, ar));
        _result.SpaceProblems.AddRange(SpaceService.CheckSpaceWarnings(hostDoc));
        _boundaries.Clear();
        _roomBySpace.Clear();
        _faceIndex = 0;
        _nextSpace = 0;
        _ar = ar;
        _spaces = new List<SpaceGeometry>();
        _pendingSpaces = SpatialCollector.Spaces(_hostDoc).ToList();
        _preparedSpaces = 0;
        _calculator = new SpatialElementGeometryCalculator(_hostDoc, new SpatialElementBoundaryOptions
        {
            SpatialElementBoundaryLocation = SpatialElementBoundaryLocation.Finish,
        });
    }

    public void FinishPreparation()
    {
        Dispose();
        var ar = _ar;
        var hostDoc = _hostDoc;
        if (ar?.Doc != null)
        {
            var rooms = SpaceService.CollectRooms(ar.Doc);
            var pairs = SpaceService.PairRoomsSpaces(ar, hostDoc, rooms, SpatialCollector.Spaces(hostDoc), out _, _profile.SpaceBindings);
            foreach (var pair in pairs)
                _roomBySpace[pair.Space.UniqueId] = pair.Room.UniqueId;
        }
        _sources = new BoundarySourceIndex(hostDoc, ar?.Doc, _log);
        _confirmedGroundPlaneFeet = _profile.GroundLevelOffset.HasValue
            ? (ar?.ToHost ?? Transform.Identity).OfPoint(new XYZ(0, 0, BoundarySurfaceFrame.ToFeet(_profile.GroundLevelOffset.Value))).Z : (double?)null;

    }

    public bool ProcessNextSpace()
    {
        if (_nextSpace >= _spaces.Count)
            return false;
        var space = _spaces[_nextSpace++];
        {
            foreach (Face face in space.Solid.Faces)
            {
                _faceIndex++;
                List<SpatialElementBoundarySubface> infos;
                try
                {
                    infos = space.Results.GetBoundaryFaceInfo(face)?.ToList() ?? new List<SpatialElementBoundarySubface>();
                }
                catch
                {
                    infos = new List<SpatialElementBoundarySubface>();
                }
                if (infos.Count == 0)
                {
                    ProcessFace(space, face, null, _faceIndex);
                    continue;
                }

                var pieces = infos.Select(info => new { Info = info, Face = info.GetSubface() }).Where(item => item.Face != null).ToList();
                if (face is PlanarFace parent && pieces.All(item => item.Face is PlanarFace))
                {
                    var frame = BoundarySurfaceFrame.From(parent, OutwardNormal(parent));
                    var parentPolygon = BoundaryGeometrySolids.ToPolygon(parent, frame);
                    var polygons = pieces.Select(item => BoundaryGeometrySolids.ToPolygon(item.Face, frame)).ToList();
                    if (!BoundaryAreaCalculator.HasDisjointCoverage(parentPolygon, polygons))
                    {
                        EmitResidual(space, face, AreaM2(face), InferFaceKind(frame.Normal), BoundaryEnvironment.Unknown, null,
                            "Площади subfaces перекрываются или выходят за исходную грань.", BoundaryDiagnosticCode.AreaMismatch,
                            "Не удалось разделить исходную грань без двойного учёта площади.", "overlap:" + space.Space.UniqueId + ":" + _faceIndex);
                        continue;
                    }
                    for (var i = 0; i < pieces.Count; i++) ProcessFace(space, pieces[i].Face, pieces[i].Info, _faceIndex * 1000 + i);
                    var remaining = PlanarPolygonSetGeometry.Difference(parentPolygon, polygons);
                    var recoveredIndex = 0;
                    foreach (var fragment in remaining)
                    {
                        var area = PlanarPolygonGeometry.Area(fragment);
                        if (area <= 0.0001) continue;
                        var fragmentFace = BoundaryGeometrySolids.FragmentFace(fragment, frame, _hostDoc.Application.ShortCurveTolerance);
                        if (fragmentFace != null && Math.Abs(AreaM2(fragmentFace) - area) <= Math.Max(0.0001, area * 0.00001))
                            ProcessFace(space, fragmentFace, null, -(_faceIndex * 1000 + ++recoveredIndex));
                        else EmitResidual(space, face, area, InferFaceKind(frame.Normal), BoundaryEnvironment.Unknown, null,
                            "Непокрытый участок не удалось восстановить в Revit.", BoundaryDiagnosticCode.IncompleteShell,
                            "Часть 3D-грани не покрыта subfaces.", "free:" + space.Space.UniqueId + ":" + _faceIndex + ":" + ++recoveredIndex);
                    }
                }
                else
                {
                    var covered = pieces.Sum(item => AreaM2(item.Face));
                    if (covered > AreaM2(face) + 0.0001)
                    {
                        EmitResidual(space, face, AreaM2(face), BoundaryFaceKind.Free, BoundaryEnvironment.Unknown, null,
                            "Перекрывающиеся неплоские subfaces.", BoundaryDiagnosticCode.AreaMismatch,
                            "Площадь subfaces больше исходной грани.", "overlap:" + space.Space.UniqueId + ":" + _faceIndex);
                        continue;
                    }
                    for (var i = 0; i < pieces.Count; i++) ProcessFace(space, pieces[i].Face, pieces[i].Info, _faceIndex * 1000 + i);
                    var uncovered = AreaM2(face) - covered;
                    if (uncovered > 0.0001)
                        EmitResidual(space, face, uncovered, BoundaryFaceKind.Free, BoundaryEnvironment.Unknown, null,
                            "Неплоская 3D-грань не покрыта subfaces.", BoundaryDiagnosticCode.IncompleteShell,
                            "Часть 3D-грани не покрыта subfaces.", "free:" + space.Space.UniqueId + ":" + _faceIndex);
                }
            }
        }

        return _nextSpace < _spaces.Count;
    }

    public ConstructionCollector.CollectionResult FinishCollect()
    {
        _result.PhysicalBoundaries = _boundaries.GroupBy(item => item.PhysicalBoundaryId, StringComparer.Ordinal)
            .Select(MergePhysicalBoundary).ToList();
        return _result;
    }

    public bool PrepareNextSpace()
    {
        if (_preparedSpaces >= PreparationTotal) return false;
        var space = _pendingSpaces[_preparedSpaces++];
        if (space.Area <= 0.0 || space.Volume <= 0.0)
        {
            AddProblem(space, "Пространство без положительной площади/объёма исключено из 3D-оболочки.");
            return _preparedSpaces < PreparationTotal;
        }
        try
        {
            if (!SpatialElementGeometryCalculator.CanCalculateGeometry(space))
                AddProblem(space, "Revit не может построить 3D-геометрию пространства.");
            else
            {
                var geometry = _calculator.CalculateSpatialElementGeometry(space);
                var solid = geometry.GetGeometry();
                if (solid == null || solid.Faces.Size == 0)
                    AddProblem(space, "3D-оболочка пространства пуста.");
                else
                    _spaces.Add(new SpaceGeometry { Space = space, Results = geometry, Solid = solid,
                        Box = BoundarySourceGeometry.WorldBounds(solid.GetBoundingBox()),
                        PhaseId = space.get_Parameter(BuiltInParameter.ROOM_PHASE)?.AsElementId() });
            }
        }
        catch (Exception ex)
        {
            AddProblem(space, "Ошибка SpatialElementGeometryCalculator: " + ex.Message);
        }
        return _preparedSpaces < PreparationTotal;
    }

    public void Dispose()
    {
        _calculator?.Dispose();
        _calculator = null;
    }

    private void ProcessFace(SpaceGeometry zone, Face face, SpatialElementBoundarySubface info, int fragmentIndex)
    {
        var gross = AreaM2(face);
        if (gross <= AreaEpsilon)
            return;
        var normal = OutwardNormal(face);
        var kind = info == null ? InferFaceKind(normal) : FaceKind(info.SubfaceType);
        BoundarySourceGeometry source = null;
        var evidence = "SpatialElementGeometryCalculator/Finish";
        if (info != null)
        {
            Face boundingFace = null;
            try { boundingFace = info.GetBoundingElementFace(); } catch { }
            source = _sources.Resolve(info.SpatialBoundaryElement, boundingFace);
        }
        if (source == null && face is PlanarFace planar)
        {
            var frame = BoundarySurfaceFrame.From(planar, normal);
            var ambiguous = false;
            source = _sources.FindByIntersection(face, frame, out ambiguous);
            if (source != null)
                evidence += "; источник найден 3D-пересечением";
            if (ambiguous)
            {
                EmitResidual(zone, face, gross, kind, BoundaryEnvironment.Unknown, source,
                    "3D-пересечение дало несколько источников.",
                    BoundaryDiagnosticCode.AmbiguousSource, "Несколько физических элементов дают неоднозначное 3D-пересечение.",
                    FragmentKey(zone, source, face, kind, gross, fragmentIndex, normal));
                return;
            }
        }
        if (source == null)
        {
            EmitResidual(zone, face, gross, BoundaryFaceKind.Free, BoundaryEnvironment.Unknown, null,
                "Свободная 3D-грань без физического источника.", BoundaryDiagnosticCode.FreeFace,
                "Свободная грань без подтверждённого теплового ограждения.", "free:" + zone.Space.UniqueId + ":" + fragmentIndex);
            return;
        }

        if (!(face is PlanarFace planarFace))
        {
            ProcessNonPlanar(zone, face, source, kind, gross, normal, evidence, fragmentIndex);
            return;
        }

        var surfaceFrame = BoundarySurfaceFrame.From(planarFace, normal);
        var surface = BoundaryGeometrySolids.ToPolygon(face, surfaceFrame);
        var openingData = ReadOpenings(source, face, surfaceFrame, fragmentIndex);
        var diagnostic = openingData.Unresolved ? BoundaryDiagnosticCode.UnsupportedSurface : BoundaryDiagnosticCode.None;
        var contacts = FindAdjacent(zone, face, surfaceFrame, source);
        if (contacts.Count == 0)
        {
            if (kind == BoundaryFaceKind.Side && Math.Abs(normal.Z) < 0.001 && _sources.IsEnvelope(source)
                && EmitGroundWall(zone, source, surface, face, surfaceFrame, kind, openingData, evidence, diagnostic, fragmentIndex)) return;
            var ground = GroundContact(face, normal, source.DepthFrom(surfaceFrame));
            var environment = BoundaryEnvironment.Unknown;
            var message = diagnostic == BoundaryDiagnosticCode.None ? null : "Проём не удалось сопоставить с геометрией выреза.";
            if (ground == ContactCoverage.Full)
            {
                environment = BoundaryEnvironment.Ground;
                evidence += "; контакт с топографией подтверждён 3D-лучами";
            }
            else if (ground == ContactCoverage.Partial)
            {
                message = "Частичный контакт с грунтом требует разбиения для этапа 04.";
                diagnostic = BoundaryDiagnosticCode.IncompleteShell;
            }
            else if (_sources.IsEnvelope(source))
            {
                environment = BoundaryEnvironment.OutdoorAir;
                evidence += "; BuildingEnvelopeAnalyzer подтверждает наружную область";
            }
            else
            {
                message = "Среда за физическим ограждением не подтверждена 3D-оболочкой.";
                diagnostic = BoundaryDiagnosticCode.UnknownEnvironment;
            }
            var groundGeometry = environment == BoundaryEnvironment.Ground && kind == BoundaryFaceKind.Bottom
                ? ReadGroundFloor(source, face, surfaceFrame) : null;
            Emit(zone, source, surface, face, kind, environment, null, normal, openingData.Openings,
                evidence, diagnostic, message, FragmentKey(zone, source, face, kind, gross, fragmentIndex, normal), groundGeometry);
            return;
        }

        if (!BoundaryAreaCalculator.HasDisjointCoverage(surface, contacts.Select(contact => contact.Surface).ToList()))
        {
            Emit(zone, source, surface, face, kind, BoundaryEnvironment.Unknown, null, normal, openingData.Openings,
                evidence + "; перекрытие участков смежности или выход за границу грани", BoundaryDiagnosticCode.AreaMismatch,
                "Смежные пространства перекрывают один и тот же участок ограждения. Требуется проверить их границы.",
                FragmentKey(zone, source, face, kind, gross, fragmentIndex, normal));
            return;
        }
        var totals = BoundaryAreaCalculator.Calculate(surface, openingData.Openings);
        var assignedGross = 0.0;
        var assignedOpening = 0.0;
        var assignedNet = 0.0;
        var assignedFilling = 0.0;
        var assignedFillsById = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var contact in contacts)
        {
            var sameZone = IsSameZone(zone, contact.Zone);
            var environment = sameZone ? BoundaryEnvironment.SameZone : BoundaryEnvironment.AdjacentZone;
            var contactEvidence = evidence + "; площадь контакта получена пересечением 3D-solid пространств";
            var contactDiagnostic = diagnostic;
            string message = null;
            var temperature = ReadTemperature(contact.Zone.Space);
            if (!sameZone && !temperature.HasValue)
            {
                contactDiagnostic = BoundaryDiagnosticCode.MissingAdjacentTemperature;
                message = "У смежного пространства не задана температура.";
            }
            var areas = Emit(zone, source, contact.Surface, face, kind, environment, contact.Zone, normal,
                openingData.Openings, contactEvidence, contactDiagnostic, message,
                FragmentKey(zone, source, face, kind, contact.AreaM2, fragmentIndex, normal, contact.Centroid));
            assignedGross += areas.GrossAreaM2;
            assignedOpening += areas.OpeningUnionAreaM2;
            assignedNet += areas.OpaqueNetAreaM2;
            assignedFilling += areas.FillingAreaM2;
            foreach (var fill in areas.Fillings)
            {
                assignedFillsById.TryGetValue(fill.OpeningId, out var assigned);
                assignedFillsById[fill.OpeningId] = assigned + fill.AreaM2;
            }
        }

        var residualGross = Math.Max(0.0, totals.GrossAreaM2 - assignedGross);
        if (residualGross > 0.0001)
        {
            var residualOpening = Math.Max(0.0, totals.OpeningUnionAreaM2 - assignedOpening);
            var residualNet = Math.Max(0.0, totals.OpaqueNetAreaM2 - assignedNet);
            var residualFilling = Math.Max(0.0, totals.FillingAreaM2 - assignedFilling);
            var residualFills = totals.Fillings.Select(fill => new BoundaryFillingArea
            {
                OpeningId = fill.OpeningId,
                AreaM2 = Math.Max(0.0, fill.AreaM2 - (assignedFillsById.TryGetValue(fill.OpeningId, out var assigned) ? assigned : 0.0)),
            }).Where(fill => fill.AreaM2 > AreaEpsilon).ToList();
            var residualEnvironment = _sources.IsEnvelope(source) ? BoundaryEnvironment.OutdoorAir : BoundaryEnvironment.Unknown;
            var residualDiagnostic = residualEnvironment == BoundaryEnvironment.Unknown
                ? BoundaryDiagnosticCode.IncompleteShell : diagnostic;
            EmitResidual(zone, face, residualGross, kind, residualEnvironment, source,
                residualEnvironment == BoundaryEnvironment.OutdoorAir
                    ? evidence + "; остаток подтверждён наружной оболочкой"
                    : evidence + "; часть грани не покрыта соседними объёмами",
                residualDiagnostic, residualEnvironment == BoundaryEnvironment.Unknown ? "Неполная классификация 3D-оболочки." : null,
                FragmentKey(zone, source, face, kind, residualGross, fragmentIndex, normal),
                residualOpening, residualNet, residualFilling, null, residualFills, openingData.Openings);
        }
    }

    private bool EmitGroundWall(SpaceGeometry zone, BoundarySourceGeometry source, PlanarPolygon surface, Face face,
        BoundarySurfaceFrame frame, BoundaryFaceKind kind, OpeningData openings, string evidence, BoundaryDiagnosticCode diagnostic, int fragmentIndex)
    {
        double groundM, slopeX = 0, slopeY = 0;
        string gradeSource;
        if (_sources.Topography.Count == 0 && _confirmedGroundPlaneFeet.HasValue)
        {
            groundM = BoundarySurfaceFrame.ToMeters(_confirmedGroundPlaneFeet.Value);
            gradeSource = "Подтверждённая плоскость грунта " + groundM.ToString("R", CultureInfo.InvariantCulture) + " м";
        }
        else if (TryReadLinearTerrain(source, surface, frame, out groundM, out slopeX, out slopeY))
            gradeSource = "Линейный профиль поверхности рельефа Revit (проверка отметок вдоль стены)";
        else return false;
        var originM = BoundarySurfaceFrame.ToMeters(frame.Origin.Z);
        var below = GroundPlaneGeometry.Below(surface, originM, frame.XAxis.Z - slopeX, frame.YAxis.Z - slopeY, groundM);
        if (below.Sum(PlanarPolygonGeometry.Area) <= AreaEpsilon) return false;
        var air = PlanarPolygonSetGeometry.Difference(surface, below);
        var parts = new List<(PlanarPolygon Polygon, int? GroundZone)>();
        parts.AddRange(air.Select(item => (item, (int?)null)));
        for (var i = 1; i <= 4; i++)
            parts.AddRange(GroundPlaneGeometry.Band(surface, originM, frame.XAxis.Z - slopeX, frame.YAxis.Z - slopeY, groundM, i).Select(item => (item, (int?)i)));
        var partPolygons = parts.Select(part => part.Polygon).ToList();
        if (!BoundaryAreaCalculator.HasDisjointCoverage(surface, partPolygons)
            || Math.Abs(partPolygons.Sum(PlanarPolygonGeometry.Area) - PlanarPolygonGeometry.Area(surface)) > 0.0001) return false;
        var index = 0;
        foreach (var part in parts)
        {
            var area = PlanarPolygonGeometry.Area(part.Polygon);
            var draft = part.GroundZone.HasValue ? new GroundGeometryDraft
            {
                Source = gradeSource + "; зона по Г.7",
                Zones = new List<GroundZoneArea> { new GroundZoneArea { Zone = part.GroundZone.Value } },
            } : null;
            Emit(zone, source, part.Polygon, face, kind, draft == null ? BoundaryEnvironment.OutdoorAir : BoundaryEnvironment.Ground,
                null, frame.Normal, openings.Openings, evidence + "; " + gradeSource, diagnostic,
                diagnostic == BoundaryDiagnosticCode.None ? null : "Проверьте геометрию проёмов.",
                FragmentKey(zone, source, face, kind, area, fragmentIndex, frame.Normal) + ":grade:" + index++, draft);
        }
        return true;
    }

    private bool TryReadLinearTerrain(BoundarySourceGeometry source, PlanarPolygon surface, BoundarySurfaceFrame frame,
        out double elevation, out double slopeX, out double slopeY)
    {
        elevation = slopeX = slopeY = 0;
        if (_sources.Topography.Count == 0) return false;
        var horizontal = XYZ.BasisZ.CrossProduct(frame.Normal).Normalize();
        var positions = surface.Loops.SelectMany(loop => loop.Points)
            .Select(point => frame.Restore(point).Subtract(frame.Origin).DotProduct(horizontal)).ToList();
        if (positions.Count == 0) return false;
        var start = positions.Min(); var end = positions.Max();
        if (end - start < BoundarySurfaceFrame.ToFeet(0.02)) return false;
        var count = Math.Max(4, (int)Math.Ceiling(BoundarySurfaceFrame.ToMeters(end - start) / 0.5));
        var heights = new List<double>();
        var offset = frame.Normal * source.DepthFrom(frame);
        for (var i = 0; i <= count; i++)
        {
            var point = frame.Origin + horizontal * (start + (end - start) * i / count) + offset;
            var height = TerrainHeight(point);
            if (!height.HasValue) return false;
            heights.Add(height.Value);
        }
        var slope = (heights[count] - heights[0]) / (end - start);
        for (var i = 1; i < count; i++)
            if (Math.Abs(heights[i] - (heights[0] + slope * (end - start) * i / count)) > BoundarySurfaceFrame.ToFeet(0.01))
                return false;
        elevation = BoundarySurfaceFrame.ToMeters(heights[0] - slope * start);
        slopeX = slope * frame.XAxis.DotProduct(horizontal);
        slopeY = slope * frame.YAxis.DotProduct(horizontal);
        return true;
    }

    private double? TerrainHeight(XYZ point)
    {
        double? height = null;
        foreach (var terrain in _sources.Topography)
        {
            var box = terrain.Box;
            if (box == null || point.X < box.Min.X || point.X > box.Max.X || point.Y < box.Min.Y || point.Y > box.Max.Y) continue;
            var low = new XYZ(point.X, point.Y, box.Min.Z - 1);
            var high = new XYZ(point.X, point.Y, box.Max.Z + 1);
            foreach (var solid in terrain.Solids)
            {
                try
                {
                    var intersection = solid.IntersectWithCurve(Line.CreateBound(low, high), new SolidCurveIntersectionOptions());
                    for (var i = 0; i < intersection.SegmentCount; i++)
                    {
                        var segment = intersection.GetCurveSegment(i);
                        var z = Math.Max(segment.GetEndPoint(0).Z, segment.GetEndPoint(1).Z);
                        if (!height.HasValue || z > height.Value) height = z;
                    }
                }
                catch { }
            }
            foreach (var triangle in terrain.Triangles)
            {
                var a = triangle[0]; var b = triangle[1]; var c = triangle[2];
                var normal = (b - a).CrossProduct(c - a);
                if (Math.Abs(normal.Z) < 1e-9 || !RayTriangle(low, XYZ.BasisZ, high.Z - low.Z, a, b, c)) continue;
                var z = a.Z - (normal.X * (point.X - a.X) + normal.Y * (point.Y - a.Y)) / normal.Z;
                if (!height.HasValue || z > height.Value) height = z;
            }
        }
        return height;
    }

    private static void ReadGroundInsulation(Element element, GroundGeometryDraft draft)
    {
        try
        {
            var type = element.Document.GetElement(element.GetTypeId()) as HostObjAttributes;
            var structure = type?.GetCompoundStructure();
            if (structure == null || structure.IsVerticallyCompound) return;
            var layers = structure.GetLayers().Where(layer => (int)layer.Function == 3 && layer.Width > 0).ToList();
            var thickness = 0.0; var resistance = 0.0; var complete = true;
            foreach (var layer in layers)
            {
                var width = BoundarySurfaceFrame.ToMeters(layer.Width);
                thickness += width;
                var material = element.Document.GetElement(layer.MaterialId) as Material;
                var asset = material == null ? null : (element.Document.GetElement(material.ThermalAssetId) as PropertySetElement)?.GetThermalAsset();
                var lambda = asset == null ? 0 : UnitUtils.ConvertFromInternalUnits(asset.ThermalConductivity, UnitTypeId.WattsPerMeterKelvin);
                if (lambda <= 0 || double.IsNaN(lambda) || double.IsInfinity(lambda)) complete = false;
                else resistance += width / lambda;
            }
            draft.InsulationThicknessM = thickness;
            draft.InsulationConductivityWPerMK = complete && resistance > 0 ? thickness / resistance : (double?)null;
            draft.InsulationSource = "Слои утепления типа Revit: " + type.Name;
        }
        catch { }
    }
    private GroundGeometryDraft ReadGroundFloor(BoundarySourceGeometry source, Face face, BoundarySurfaceFrame frame)
    {
        if (!(source.Element is Floor) || Math.Abs(frame.Normal.Z) < 0.999) return null;
        var xy = new BoundarySurfaceFrame { Origin = XYZ.Zero, XAxis = XYZ.BasisX, YAxis = XYZ.BasisY, Normal = XYZ.BasisZ };
        var footprint = BoundaryGeometrySolids.ToPolygon(face, xy);
        var outline = source.Faces.OfType<PlanarFace>().Where(item => item.FaceNormal.Z > 0.999
                && Math.Abs(item.Origin.Z - frame.Origin.Z) <= BoundarySurfaceFrame.ToFeet(0.05))
            .Select(item => BoundaryGeometrySolids.ToPolygon(item, xy)).OrderByDescending(PlanarPolygonGeometry.Area).FirstOrDefault();
        if (outline == null || Math.Abs(PlanarPolygonGeometry.IntersectionArea(footprint, outline) - PlanarPolygonGeometry.Area(footprint)) > 0.01) return null;
        return new GroundGeometryDraft { FloorFootprint = footprint, SlabOutline = outline,
            Source = "Горизонтальная грань Space и фактический контур плиты Revit",
            BuriedDepthM = _confirmedGroundPlaneFeet.HasValue && _sources.Topography.Count == 0
                ? Math.Max(0, BoundarySurfaceFrame.ToMeters(_confirmedGroundPlaneFeet.Value - frame.Origin.Z)) : (double?)null };
    }
    private void ProcessNonPlanar(SpaceGeometry zone, Face face, BoundarySourceGeometry source, BoundaryFaceKind kind,
        double gross, XYZ normal, string evidence, int fragmentIndex)
    {
        var candidates = NeighborsAtSamples(zone, face, normal, BoundarySurfaceFrame.ToFeet(1.0));
        var distinct = candidates.Distinct().ToList();
        var environment = BoundaryEnvironment.Unknown;
        SpaceGeometry adjacent = null;
        var diagnostic = BoundaryDiagnosticCode.UnsupportedSurface;
        var message = "Неплоская грань требует подтверждения; автоматическое разбиение не выполнялось.";
        if (distinct.Count == 1)
        {
            adjacent = distinct[0];
            environment = IsSameZone(zone, adjacent) ? BoundaryEnvironment.SameZone : BoundaryEnvironment.AdjacentZone;
            diagnostic = ReadTemperature(adjacent.Space).HasValue || environment == BoundaryEnvironment.SameZone
                ? BoundaryDiagnosticCode.None : BoundaryDiagnosticCode.MissingAdjacentTemperature;
            message = diagnostic == BoundaryDiagnosticCode.None ? null : "У смежного пространства не задана температура.";
            evidence += "; среда подтверждена 3D-пробами нескольких участков";
        }
        else if (distinct.Count == 0 && _sources.IsEnvelope(source))
        {
            environment = BoundaryEnvironment.OutdoorAir;
            diagnostic = BoundaryDiagnosticCode.None;
            message = null;
            evidence += "; BuildingEnvelopeAnalyzer подтверждает наружную область";
        }
        if (source.Element is Wall insertWall)
        {
            try
            {
                if (insertWall.FindInserts(true, false, false, false).Count > 0)
                {
                    diagnostic = BoundaryDiagnosticCode.UnsupportedSurface;
                    message = "Проёмы на неплоской грани требуют ручного подтверждения площадей.";
                }
            }
            catch { }
        }
        EmitResidual(zone, face, gross, kind, environment, source, evidence, diagnostic, message,
            FragmentKey(zone, source, face, kind, gross, fragmentIndex, normal), 0.0, gross, 0.0, adjacent);
    }

    private List<ContactFragment> FindAdjacent(SpaceGeometry zone, Face face, BoundarySurfaceFrame frame,
        BoundarySourceGeometry source)
    {
        var result = new List<ContactFragment>();
        var depth = Math.Min(source.DepthFrom(frame) + BoundarySurfaceFrame.ToFeet(0.25), BoundarySurfaceFrame.ToFeet(2.5));
        var probe = BoundaryGeometrySolids.Probe(face, frame, depth);
        if (probe == null)
            return result;
        var probeBox = BoundarySourceGeometry.WorldBounds(probe.GetBoundingBox());
        foreach (var candidate in _spaces)
        {
            if (candidate == zone || !BoundarySourceGeometry.BoxesOverlap(probeBox, candidate.Box) || !SamePhase(zone, candidate))
                continue;
            var intersection = BoundaryGeometrySolids.Boolean(probe, candidate.Solid, BooleanOperationsType.Intersect);
            if (intersection == null)
                continue;
            foreach (var polygon in BoundaryGeometrySolids.ContactPolygons(intersection, frame))
            {
                var area = PlanarPolygonGeometry.Area(polygon);
                if (area <= AreaEpsilon)
                    continue;
                result.Add(new ContactFragment
                {
                    Zone = candidate,
                    Surface = polygon,
                    AreaM2 = area,
                    Centroid = PolygonCentroid(polygon, frame),
                });
            }
        }
        return result.OrderBy(item => item.Zone.Space.UniqueId, StringComparer.Ordinal).ToList();
    }

    private List<SpaceGeometry> NeighborsAtSamples(SpaceGeometry zone, Face face, XYZ normal, double depth)
    {
        var result = new List<SpaceGeometry>();
        var mesh = face.Triangulate(0.5);
        if (mesh == null)
            return result;
        for (var i = 0; i < mesh.NumTriangles; i++)
        {
            var triangle = mesh.get_Triangle(i);
            var point = (triangle.get_Vertex(0) + triangle.get_Vertex(1) + triangle.get_Vertex(2)) / 3.0;
            var nearest = NearestSpaceAtPoint(zone, point, normal, depth);
            if (nearest != null && !result.Contains(nearest))
                result.Add(nearest);
        }
        return result;
    }

    private SpaceGeometry NearestSpaceAtPoint(SpaceGeometry zone, XYZ point, XYZ normal, double depth)
    {
        var line = Line.CreateBound(point + normal * 0.001, point + normal * depth);
        var firstPoint = line.GetEndPoint(0);
        var lastPoint = line.GetEndPoint(1);
        var lineBox = new BoundingBoxXYZ
        {
            Min = new XYZ(Math.Min(firstPoint.X, lastPoint.X), Math.Min(firstPoint.Y, lastPoint.Y), Math.Min(firstPoint.Z, lastPoint.Z)),
            Max = new XYZ(Math.Max(firstPoint.X, lastPoint.X), Math.Max(firstPoint.Y, lastPoint.Y), Math.Max(firstPoint.Z, lastPoint.Z)),
        };
        var best = double.MaxValue;
        SpaceGeometry result = null;
        foreach (var candidate in _spaces)
        {
            if (candidate == zone || !SamePhase(zone, candidate) || (candidate.Box != null && !BoundarySourceGeometry.BoxesOverlap(lineBox, candidate.Box)))
                continue;
            try
            {
                var intersection = candidate.Solid.IntersectWithCurve(line, new SolidCurveIntersectionOptions());
                if (intersection == null || intersection.SegmentCount == 0)
                    continue;
                var distance = intersection.GetCurveSegment(0).GetEndPoint(0).DistanceTo(point);
                if (distance < best)
                {
                    best = distance;
                    result = candidate;
                }
            }
            catch { }
        }
        return result;
    }

    private ContactCoverage GroundContact(Face face, XYZ normal, double depth)
    {
        if (_sources.Topography.Count == 0 && !_confirmedGroundPlaneFeet.HasValue)
            return ContactCoverage.None;
        var mesh = face.Triangulate(0.5);
        if (mesh == null || mesh.NumTriangles == 0)
            return ContactCoverage.None;
        var hits = 0;
        var total = 0;
        for (var i = 0; i < mesh.NumTriangles; i++)
        {
            var triangle = mesh.get_Triangle(i);
            var point = (triangle.get_Vertex(0) + triangle.get_Vertex(1) + triangle.get_Vertex(2)) / 3.0;
            total++;
            if (TopographyHit(point, normal, depth) || _confirmedGroundPlaneFeet.HasValue
                && (point + normal * Math.Max(0.0, depth - BoundarySurfaceFrame.ToFeet(0.15))).Z <= _confirmedGroundPlaneFeet.Value + BoundarySurfaceFrame.ToFeet(0.01))
                hits++;
        }
        if (hits == 0)
            return ContactCoverage.None;
        return hits == total ? ContactCoverage.Full : ContactCoverage.Partial;
    }

    private bool TopographyHit(XYZ point, XYZ normal, double depth)
    {
        var end = point + normal * depth;
        var line = Line.CreateBound(point + normal * 0.001, end);
        foreach (var topography in _sources.Topography)
        {
            foreach (var solid in topography.Solids)
            {
                try
                {
                    var intersection = solid.IntersectWithCurve(line, new SolidCurveIntersectionOptions());
                    if (intersection != null && intersection.SegmentCount > 0)
                        return true;
                }
                catch { }
            }
            foreach (var triangle in topography.Triangles)
            {
                if (RayTriangle(point + normal * 0.001, normal, depth, triangle[0], triangle[1], triangle[2]))
                    return true;
            }
        }
        return false;
    }

    private OpeningData ReadOpenings(BoundarySourceGeometry source, Face face, BoundarySurfaceFrame frame, int fragmentIndex)
    {
        var result = new OpeningData();
        if (!(source.Element is Wall wall) || wall.WallType?.Kind == WallKind.Curtain)
            return result;
        var surface = BoundaryGeometrySolids.ToPolygon(face, frame);
        var parallel = source.Faces.OfType<PlanarFace>()
            .Where(candidate => candidate.FaceNormal.DotProduct(frame.Normal) < -0.999)
            .Select(candidate => new { Face = candidate, Depth = Math.Abs((candidate.Origin - frame.Origin).DotProduct(frame.Normal)) })
            .Where(candidate => candidate.Depth <= BoundarySurfaceFrame.ToFeet(0.02)).OrderBy(candidate => candidate.Depth).ToList();
        var wallFaces = parallel.Count == 0 ? new List<PlanarPolygon>() : parallel
            .Where(candidate => Math.Abs(candidate.Depth - parallel[0].Depth) <= BoundarySurfaceFrame.ToFeet(0.001))
            .Select(candidate => BoundaryGeometrySolids.ToPolygon(candidate.Face, frame)).ToList();
        var holes = wallFaces.SelectMany(polygon => polygon.Loops.Where(loop => loop.IsHole))
            .Select(loop => new PlanarPolygon { Loops = new List<PlanarLoop> { new PlanarLoop { Points = loop.Points } } }).ToList();
        var gaps = wallFaces.Count > 0 ? PlanarPolygonSetGeometry.Difference(surface, wallFaces) : new List<PlanarPolygon>();
        var cutSources = new List<PlanarPolygon>(holes);
        IList<ElementId> insertIds;
        try { insertIds = wall.FindInserts(true, false, false, false); }
        catch { result.Unresolved = true; return result; }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var insertId in insertIds)
        {
            var insert = source.Document.GetElement(insertId);
            if (insert == null || !seen.Add(insert.UniqueId)) continue;
            if (insert is Opening opening)
            {
                var outline = BoundaryGeometrySolids.ProjectOpening(opening, source.ToHost, frame);
                if (PlanarPolygonGeometry.Area(outline) > AreaEpsilon) cutSources.Add(outline);
                else result.Unresolved = true;
                continue;
            }
            var category = BoundarySourceIndex.CategoryInt(insert.Category);
            if (category != (int)BuiltInCategory.OST_Windows && category != (int)BuiltInCategory.OST_Doors) continue;
            var insertSource = _sources.FindByElement(source.Document, source.Link, insertId);
            if (insertSource == null) { result.Unresolved = true; continue; }
            var filling = BoundaryGeometrySolids.ProjectSolid(insertSource, frame);
            var fillingArea = PlanarPolygonGeometry.IntersectionArea(surface, filling);
            if (fillingArea <= AreaEpsilon) continue;
            // A window or door envelope only identifies a candidate. The actual void comes from the host's face.
            var verified = PlanarPolygonSetGeometry.Intersection(filling, gaps);
            cutSources.AddRange(verified);
            if (verified.Sum(PlanarPolygonGeometry.Area) <= AreaEpsilon) result.Unresolved = true;
            result.Openings.Add(new BoundaryOpeningSnapshot { OpeningId = "fill:" + insert.UniqueId,
                SourceElementId = insert.UniqueId, LinkInstanceId = source.Link?.UniqueId, Filling = filling });
        }
        var cutIndex = 0;
        foreach (var cut in cutSources)
            if (PlanarPolygonGeometry.IntersectionArea(surface, cut) > AreaEpsilon)
                result.Openings.Add(new BoundaryOpeningSnapshot { OpeningId = "cut:" + fragmentIndex + ":" + cutIndex++,
                    SourceElementId = wall.UniqueId, LinkInstanceId = source.Link?.UniqueId, Cut = cut });
        var gapArea = gaps.Sum(PlanarPolygonGeometry.Area);
        var accounted = PlanarPolygonSetGeometry.CommonArea(gaps, cutSources);
        if (gapArea - accounted > Math.Max(0.01, PlanarPolygonGeometry.Area(surface) * 0.001)) result.Unresolved = true;
        return result;
    }
    private BoundaryAreaSnapshot Emit(SpaceGeometry zone, BoundarySourceGeometry source, PlanarPolygon surface,
        Face originalFace, BoundaryFaceKind kind, BoundaryEnvironment environment, SpaceGeometry adjacent, XYZ normal,
        List<BoundaryOpeningSnapshot> openings, string evidence, BoundaryDiagnosticCode diagnostic, string message,
        string fragmentKey, GroundGeometryDraft groundGeometry = null)
    {
        var areas = BoundaryAreaCalculator.Calculate(surface, openings);
        if (groundGeometry?.Zones.Count == 1) groundGeometry.Zones[0].AreaM2 = areas.OpaqueNetAreaM2;
        EmitArea(zone, source, originalFace, kind, environment, adjacent, normal, openings, evidence, diagnostic,
            message, fragmentKey, areas, groundGeometry);
        return areas;
    }

    private void EmitResidual(SpaceGeometry zone, Face face, double gross, BoundaryFaceKind kind,
        BoundaryEnvironment environment, BoundarySourceGeometry source, string evidence, BoundaryDiagnosticCode diagnostic,
        string message, string fragmentKey, double opening = 0.0, double net = -1.0, double filling = 0.0,
        SpaceGeometry adjacent = null, List<BoundaryFillingArea> residualFills = null,
        List<BoundaryOpeningSnapshot> openings = null)
    {
        var areas = new BoundaryAreaSnapshot
        {
            GrossAreaM2 = gross,
            OpeningUnionAreaM2 = opening,
            OpaqueNetAreaM2 = net < 0.0 ? Math.Max(0.0, gross - opening) : net,
            FillingAreaM2 = filling,
            UnfilledOpeningAreaM2 = Math.Max(0.0, opening - filling),
            Fillings = residualFills ?? new List<BoundaryFillingArea>(),
        };
        EmitArea(zone, source, face, kind, environment, adjacent, OutwardNormal(face), openings ?? new List<BoundaryOpeningSnapshot>(),
            evidence, diagnostic, message, fragmentKey, areas);
    }

    private void EmitArea(SpaceGeometry zone, BoundarySourceGeometry source, Face originalFace, BoundaryFaceKind kind,
        BoundaryEnvironment environment, SpaceGeometry adjacent, XYZ normal, List<BoundaryOpeningSnapshot> openings,
        string evidence, BoundaryDiagnosticCode diagnostic, string message, string fragmentKey, BoundaryAreaSnapshot areas, GroundGeometryDraft groundGeometry = null)
    {
        var space = zone.Space;
        var adjacentId = adjacent?.Space.UniqueId;
        var physicalId = PhysicalBoundaryIdentity.CreatePhysicalId(
            source == null ? BoundarySourceIndex.DocumentKey(_hostDoc) : BoundarySourceIndex.DocumentKey(source.Document),
            source?.Link?.UniqueId, source?.Element.UniqueId, fragmentKey, space.UniqueId, adjacentId);
        var phaseId = space.get_Parameter(BuiltInParameter.ROOM_PHASE)?.AsElementId()?.ToString();
        var boundary = new PhysicalBoundarySnapshot
        {
            PhysicalBoundaryId = physicalId,
            ZoneAId = space.UniqueId,
            ZoneBId = adjacentId,
            Environment = environment,
            AdjacentTemperatureC = adjacent == null ? null : ReadTemperature(adjacent.Space),
            AdjacentRegime = ThermalRegime.Unknown,
            FaceKind = kind,
            GrossAreaM2 = areas.GrossAreaM2,
            OpeningUnionAreaM2 = areas.OpeningUnionAreaM2,
            OpaqueNetAreaM2 = areas.OpaqueNetAreaM2,
            FillingAreaM2 = areas.FillingAreaM2,
            UnfilledOpeningAreaM2 = areas.UnfilledOpeningAreaM2,
            NormalX = normal.X,
            NormalY = normal.Y,
            NormalZ = normal.Z,
            AzimuthDegrees = kind == BoundaryFaceKind.Side ? OrientationMath.Azimuth(normal.X, normal.Y) : (double?)null,
            SourceElementId = source?.Element.UniqueId,
            SourceDocumentKey = source == null ? BoundarySourceIndex.DocumentKey(_hostDoc) : BoundarySourceIndex.DocumentKey(source.Document),
            LinkInstanceId = source?.Link?.UniqueId,
            PhaseId = phaseId,
            TransformRevision = source?.TransformRevision ?? BoundarySourceIndex.TransformRevision(Transform.Identity),
            ClassificationEvidence = evidence,
            DiagnosticCode = environment == BoundaryEnvironment.Unknown && diagnostic == BoundaryDiagnosticCode.None
                ? BoundaryDiagnosticCode.UnknownEnvironment : diagnostic,
            DiagnosticMessage = message,
            Openings = openings,
            GroundGeometry = groundGeometry,
        };
        if (groundGeometry != null && source != null) ReadGroundInsulation(source.Element, groundGeometry);
        ReadBoundaryElevations(boundary, originalFace, normal, areas);
        boundary.GeometryRevision = PhysicalBoundaryIdentity.CreateGeometryRevision(boundary);
        _boundaries.Add(boundary);

        var wallType = source == null ? null : ConstructionCollector.MatchType(source.Element, _approved);
        if (wallType != null)
            boundary.ConstructionTypeCode = wallType.Code;
        if (source != null && wallType == null)
            AddUnapproved(source.Element);
        if (boundary.DiagnosticCode != BoundaryDiagnosticCode.None && !string.IsNullOrEmpty(message))
            AddProblem(space, message, source?.Element.UniqueId);
        if (areas.UnfilledOpeningAreaM2 > 0.0001)
            AddProblem(space, "Открытый проём без заполнения: " + areas.UnfilledOpeningAreaM2.ToString("0.###") + " м².", source?.Element.UniqueId);

        if (wallType != null && areas.OpaqueNetAreaM2 > AreaEpsilon)
        {
            AddSegment(zone, source, source.Element, wallType, boundary, areas.OpaqueNetAreaM2, false);
        }
        foreach (var fill in areas.Fillings)
        {
            var opening = openings.FirstOrDefault(item => item.OpeningId == fill.OpeningId);
            var insertSource = opening == null ? null : _sources.Sources.FirstOrDefault(item =>
                item.Element.UniqueId == opening.SourceElementId && item.Link?.UniqueId == opening.LinkInstanceId);
            var fillType = insertSource == null ? null : ConstructionCollector.MatchType(insertSource.Element, _approved);
            if (fillType == null)
            {
                if (insertSource != null)
                    AddUnapproved(insertSource.Element);
                continue;
            }
            AddSegment(zone, source, insertSource.Element, fillType, boundary, fill.AreaM2, true);
            if (fillType.Kind == ConstructionKind.Window)
                _result.WindowsEmitted++;
            else if (fillType.Kind == ConstructionKind.Door)
                _result.DoorsEmitted++;
        }
    }

    private void ReadBoundaryElevations(PhysicalBoundarySnapshot boundary, Face face, XYZ normal, BoundaryAreaSnapshot areas)
    {
        if (_confirmedGroundPlaneFeet.HasValue && _sources.Topography.Count == 0)
            boundary.GroundElevationM = BoundarySurfaceFrame.ToMeters(_confirmedGroundPlaneFeet.Value);
        try
        {
            var points = face.GetEdgesAsCurveLoops().SelectMany(loop => loop.SelectMany(curve => curve.Tessellate())).ToList();
            if (points.Count > 0)
            {
                boundary.MinElevationM = BoundarySurfaceFrame.ToMeters(points.Min(point => point.Z));
                boundary.MaxElevationM = BoundarySurfaceFrame.ToMeters(points.Max(point => point.Z));
            }
            if (!(face is PlanarFace planar)) return;
            var frame = BoundarySurfaceFrame.From(planar, normal);
            foreach (var fill in areas.Fillings)
            {
                var polygon = boundary.Openings.FirstOrDefault(opening => opening.OpeningId == fill.OpeningId)?.Filling;
                var elevations = polygon?.Loops.SelectMany(loop => loop.Points).Select(point => frame.Restore(point).Z).ToList();
                boundary.FillingAreas.Add(new BoundaryFillingArea { OpeningId = fill.OpeningId, AreaM2 = fill.AreaM2,
                    ElevationM = elevations?.Count > 0 ? BoundarySurfaceFrame.ToMeters((elevations.Min() + elevations.Max()) / 2) : (double?)null });
            }
        }
        catch { }
    }
    private void AddSegment(SpaceGeometry zone, BoundarySourceGeometry hostSource, Element element,
        ConstructionTypeDef type, PhysicalBoundarySnapshot boundary, double area, bool opening)
    {
        var space = zone.Space;
        var segment = new ConstructionSegment
        {
            LevelName = _hostDoc.GetElement(space.LevelId) is Level level ? level.Name : "",
            RoomNumber = space.Number ?? "",
            RoomName = space.Name ?? "",
            TypeCode = type.Code,
            A = Math.Round(area, 6),
            B = 1.0,
            FOverride = Math.Round(area, 6),
            SourceId = element.UniqueId,
            FamilyType = element.Document.GetElement(element.GetTypeId())?.Name,
            RoomInstanceId = space.UniqueId,
            BoundaryId = boundary.PhysicalBoundaryId + "|side:" + space.UniqueId + (opening ? "|fill:" + element.UniqueId : "|opaque"),
            BoundaryEnvironment = boundary.Environment,
            AdjacentZoneId = boundary.ZoneBId,
            AdjacentTemperature = boundary.AdjacentTemperatureC,
            AdjacentRegime = boundary.AdjacentRegime,
        };
        _result.Segments.Add(new ConstructionCollector.CollectedSegment
        {
            Segment = segment,
            SpaceId = space.UniqueId,
            Approved = true,
            TypeDisplay = type.Code,
            Element = element,
            ElementDoc = element.Document,
            OutwardNormal = new XYZ(boundary.NormalX, boundary.NormalY, boundary.NormalZ),
            IsVertical = boundary.FaceKind == BoundaryFaceKind.Side,
            IsHostedOpening = opening,
            Has3DShell = true,
            PhysicalBoundaryId = boundary.PhysicalBoundaryId,
            Environment = boundary.Environment,
            AdjacentZoneId = boundary.ZoneBId,
            AdjacentTemperatureC = boundary.AdjacentTemperatureC,
            AdjacentRegime = boundary.AdjacentRegime,
            ClassificationEvidence = boundary.ClassificationEvidence,
            FaceKind = boundary.FaceKind,
            GrossAreaM2 = boundary.GrossAreaM2,
            OpeningUnionAreaM2 = boundary.OpeningUnionAreaM2,
            OpaqueNetAreaM2 = boundary.OpaqueNetAreaM2,
            FillingAreaM2 = boundary.FillingAreaM2,
            GeometryRevision = boundary.GeometryRevision,
            TransformRevision = boundary.TransformRevision,
            DiagnosticCode = boundary.DiagnosticCode,
        });
    }

    private PhysicalBoundarySnapshot MergePhysicalBoundary(IGrouping<string, PhysicalBoundarySnapshot> group)
    {
        var items = group.ToList();
        var result = items[0];
        if (items.Count == 1)
            return result;
        var other = items.FirstOrDefault(item => item.ZoneAId != result.ZoneAId);
        if (other != null)
            result.ZoneBId = other.ZoneAId;
        if (items.Any(item => Math.Abs(item.GrossAreaM2 - result.GrossAreaM2) > 0.01))
        {
            result.DiagnosticCode = BoundaryDiagnosticCode.AreaMismatch;
            result.DiagnosticMessage = "Площади двух сторон общей физической границы различаются более чем на 0,01 м².";
        }
        return result;
    }

    private static bool SamePhase(SpaceGeometry first, SpaceGeometry second)
        => first.PhaseId != null && first.PhaseId != ElementId.InvalidElementId && first.PhaseId == second.PhaseId;

    private bool IsSameZone(SpaceGeometry first, SpaceGeometry second)
    {
        return _roomBySpace.TryGetValue(first.Space.UniqueId, out var firstRoom)
               && _roomBySpace.TryGetValue(second.Space.UniqueId, out var secondRoom)
               && firstRoom == secondRoom;
    }

    private double? ReadTemperature(Space space)
    {
        var parameter = space.LookupParameter(_profile.Mapping.TemperatureParam);
        return parameter != null && ParamValue.TryReadDouble(parameter, SpecTypeId.HvacTemperature, out var value) ? value : (double?)null;
    }

    private void AddUnapproved(Element element)
    {
        var unapproved = ConstructionCollector.MatchType(element, _unapproved);
        var display = unapproved != null
            ? unapproved.Code + " «" + (unapproved.Name ?? "") + "»"
            : element.Category?.Name + " / " + element.Document.GetElement(element.GetTypeId())?.Name;
        _result.Unapproved.TryGetValue(display, out var count);
        _result.Unapproved[display] = count + 1;
    }

    private void AddProblem(Space space, string message, string elementId = null)
    {
        _result.SpaceProblems.Add(new ProblemItem
        {
            Kind = ProblemKind.Unclassified,
            Message = message,
            ElementId = elementId ?? space.UniqueId,
            ZoneId = space.UniqueId,
            RoomNumber = space.Number ?? "",
        });
    }

    private static double AreaM2(Face face)
    {
        return face == null ? 0.0 : UnitUtils.ConvertFromInternalUnits(face.Area, UnitTypeId.SquareMeters);
    }

    private static XYZ OutwardNormal(Face face)
    {
        if (face is PlanarFace planar)
            return planar.FaceNormal.Normalize();
        var box = face.GetBoundingBox();
        return face.ComputeNormal((box.Min + box.Max) / 2.0).Normalize();
    }

    private static BoundaryFaceKind InferFaceKind(XYZ normal)
        => normal.Z > 0.707 ? BoundaryFaceKind.Top : normal.Z < -0.707 ? BoundaryFaceKind.Bottom : BoundaryFaceKind.Side;

    private static BoundaryFaceKind FaceKind(SubfaceType type)
    {
        switch (type)
        {
            case SubfaceType.Top: return BoundaryFaceKind.Top;
            case SubfaceType.Bottom: return BoundaryFaceKind.Bottom;
            case SubfaceType.Side: return BoundaryFaceKind.Side;
            default: return BoundaryFaceKind.Free;
        }
    }

    private static XYZ PolygonCentroid(PlanarPolygon polygon, BoundarySurfaceFrame frame)
    {
        var points = polygon.Loops.SelectMany(loop => loop.Points).ToList();
        if (points.Count == 0)
            return frame.Origin;
        return frame.Restore(new PlanarPoint(points.Average(point => point.X), points.Average(point => point.Y)));
    }

    private static string FragmentKey(SpaceGeometry zone, BoundarySourceGeometry source, Face face, BoundaryFaceKind kind,
        double area, int fragmentIndex, XYZ normal, XYZ centroid = null)
    {
        if (source == null)
            return zone.Space.UniqueId + ":" + fragmentIndex;
        var point = centroid ?? BoundarySourceIndex.FaceCentroid(face);
        if (source.Element is Wall wall && wall.Location is LocationCurve location)
        {
            try
            {
                var curve = location.Curve.CreateTransformed(source.ToHost);
                var projected = curve.Project(point)?.XYZPoint;
                if (projected != null) point = new XYZ(projected.X, projected.Y, point.Z);
            }
            catch { }
        }
        else if (source.Box != null)
        {
            var center = (source.Box.Min + source.Box.Max) / 2.0;
            point -= normal * ((point - center).DotProduct(normal));
        }
        return kind + ":" + Math.Round(BoundarySurfaceFrame.ToMeters(point.X), 2).ToString("0.00", CultureInfo.InvariantCulture)
               + ":" + Math.Round(BoundarySurfaceFrame.ToMeters(point.Y), 2).ToString("0.00", CultureInfo.InvariantCulture)
               + ":" + Math.Round(BoundarySurfaceFrame.ToMeters(point.Z), 2).ToString("0.00", CultureInfo.InvariantCulture)
               + ":" + area.ToString("0.00", CultureInfo.InvariantCulture);
    }

    private static bool RayTriangle(XYZ origin, XYZ direction, double length, XYZ a, XYZ b, XYZ c)
    {
        var edge1 = b - a;
        var edge2 = c - a;
        var h = direction.CrossProduct(edge2);
        var determinant = edge1.DotProduct(h);
        if (Math.Abs(determinant) < 1e-9)
            return false;
        var inverse = 1.0 / determinant;
        var s = origin - a;
        var u = inverse * s.DotProduct(h);
        if (u < 0.0 || u > 1.0)
            return false;
        var q = s.CrossProduct(edge1);
        var v = inverse * direction.DotProduct(q);
        if (v < 0.0 || u + v > 1.0)
            return false;
        var distance = inverse * edge2.DotProduct(q);
        return distance > 0.0001 && distance <= length;
    }

    private enum ContactCoverage
    {
        None,
        Partial,
        Full,
    }

    private sealed class SpaceGeometry
    {
        public Space Space;
        public ElementId PhaseId;
        public SpatialElementGeometryResults Results;
        public Solid Solid;
        public BoundingBoxXYZ Box;
    }

    private sealed class ContactFragment
    {
        public SpaceGeometry Zone;
        public PlanarPolygon Surface;
        public double AreaM2;
        public XYZ Centroid;
    }

    private sealed class OpeningData
    {
        public List<BoundaryOpeningSnapshot> Openings = new List<BoundaryOpeningSnapshot>();
        public bool Unresolved;
    }
}
