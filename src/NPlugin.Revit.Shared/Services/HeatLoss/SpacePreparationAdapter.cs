using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Mechanical;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Rules;
using NPlugin.Infrastructure;

namespace NPlugin.Services;

/// <summary>Преобразование Revit Room/Space в независимые снимки СИ; никаких изменений документа.</summary>
internal static class SpacePreparationAdapter
{
    private const double FeetToMeters = 0.3048;
    private const double SquareFeetToMeters = FeetToMeters * FeetToMeters;
    private const double CubicFeetToMeters = SquareFeetToMeters * FeetToMeters;

    public static List<SpatialElementSnapshot> Rooms(ArSource source, Document hostDoc, IEnumerable<Room> rooms, IReadOnlyDictionary<string, SpatialLevelMapping> mappings = null)
    {
        var hostLevels = new FilteredElementCollector(hostDoc).OfClass(typeof(Level)).Cast<Level>().ToList();
        var hostPhases = hostDoc.Phases.Cast<Phase>().ToList();
        var documentKey = DocumentKey(source.Doc);
        var linkId = source.Link?.UniqueId ?? "";
        return rooms.Select(room => Snapshot(room, source.Doc, source.ToHost, documentKey, linkId, room.UniqueId, hostLevels, hostPhases, hostDoc, mappings)).ToList();
    }

    public static List<SpatialElementSnapshot> Spaces(Document hostDoc, IEnumerable<Space> spaces)
    {
        var documentKey = DocumentKey(hostDoc);
        return spaces.Select(space => Snapshot(space, hostDoc, Transform.Identity, documentKey, "", space.UniqueId, null, null)).ToList();
    }

    private static SpatialElementSnapshot Snapshot(
        SpatialElement element,
        Document document,
        Transform toHost,
        string documentKey,
        string linkId,
        string uniqueId,
        List<Level> hostLevels,
        List<Phase> hostPhases, Document hostDoc = null, IReadOnlyDictionary<string, SpatialLevelMapping> mappings = null)
    {
        var location = (element.Location as LocationPoint)?.Point;
        var hostLocation = location == null ? null : toHost.OfPoint(location);
        var phaseId = element.get_Parameter(BuiltInParameter.ROOM_PHASE)?.AsElementId();
        var phase = phaseId == null || phaseId == ElementId.InvalidElementId ? null : document.GetElement(phaseId) as Phase;
        var level = document.GetElement(element.LevelId) as Level;
        var levelHostElevation = level == null ? 0.0 : toHost.OfPoint(new XYZ(0.0, 0.0, level.ProjectElevation)).Z;
        var boundary = Boundary(element, toHost);
        GetVerticalInterval(element, toHost, hostLocation, out var zMin, out var zMax);
        var area = SafeDouble(() => element.Area) * SquareFeetToMeters;
        var volume = (element is Room room
            ? SafeDouble(() => room.Volume)
            : element is Space space ? SafeDouble(() => space.Volume) : 0.0) * CubicFeetToMeters;
        var snapshot = new SpatialElementSnapshot
        {
            Key = SpatialElementKey.Create(documentKey, linkId, uniqueId, phase?.UniqueId ?? ""),
            UniqueId = uniqueId,
            DocumentKey = documentKey,
            LinkInstanceId = linkId,
            PhaseId = phase?.UniqueId ?? "",
            PhaseName = phase?.Name ?? "",
            LevelId = level?.UniqueId ?? "",
            LevelName = level?.Name ?? "",
            LevelElevation = levelHostElevation * FeetToMeters,
            ZMin = zMin,
            ZMax = zMax,
            Area = area,
            Volume = volume,
            IsPlaced = location != null,
            HasVolume = volume > 1e-8,
            Number = element.Number ?? "",
            Name = element.Name ?? "",
            Boundary = boundary,
            Location = hostLocation == null ? null : new PlanarPoint(hostLocation.X * FeetToMeters, hostLocation.Y * FeetToMeters),
        };

        if (hostLevels != null && level != null)
        {
            var mappingKey = LevelMappingKey(hostDoc, documentKey, linkId, level.UniqueId);
            SpatialLevelMapping manual = null;
            mappings?.TryGetValue(mappingKey, out manual);
            var match = SpatialLevelMatcher.Resolve(level.Name, snapshot.LevelElevation,
                hostLevels.Select(LevelOption), manual);
            if (match != null)
            {
                snapshot.HostLevelId = match.Id;
                snapshot.HostLevelName = match.Name;
            }
        }
        if (hostPhases != null && phase != null)
        {
            var phaseCandidates = hostPhases.Where(candidate => string.Equals(candidate.Name, phase.Name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (phaseCandidates.Count == 1)
            {
                snapshot.HostPhaseId = phaseCandidates[0].UniqueId;
                snapshot.HostPhaseName = phaseCandidates[0].Name;
            }
        }

        return snapshot;
    }

    private static PlanarPolygon Boundary(SpatialElement element, Transform toHost)
    {
        var result = new PlanarPolygon();
        try
        {
            var loops = element.GetBoundarySegments(new SpatialElementBoundaryOptions
            {
                SpatialElementBoundaryLocation = SpatialElementBoundaryLocation.Finish,
            });
            if (loops == null)
                return result;

            foreach (var loop in loops)
            {
                var points = new List<PlanarPoint>();
                foreach (var segment in loop)
                {
                    foreach (var point in segment.GetCurve().Tessellate())
                    {
                        var host = toHost.OfPoint(point);
                        var planar = new PlanarPoint(host.X * FeetToMeters, host.Y * FeetToMeters);
                        if (points.Count == 0 || Distance(points[points.Count - 1], planar) > 1e-7)
                            points.Add(planar);
                    }
                }
                if (points.Count > 1 && Distance(points[0], points[points.Count - 1]) <= 1e-7)
                    points.RemoveAt(points.Count - 1);
                if (points.Count >= 3)
                    result.Loops.Add(new PlanarLoop { Points = points });
            }

            var outer = result.Loops
                .Select((loop, index) => new { index, area = PolygonArea.Shoelace(loop.Points.Select(point => (point.X, point.Y)).ToList()) })
                .OrderByDescending(item => item.area)
                .FirstOrDefault();
            if (outer != null)
            {
                for (var i = 0; i < result.Loops.Count; i++)
                    result.Loops[i].IsHole = i != outer.index;
            }
        }
        catch
        {
            result.Loops.Clear();
        }

        return result;
    }

    private static void GetVerticalInterval(SpatialElement element, Transform toHost, XYZ hostLocation, out double zMin, out double zMax)
    {
        zMin = hostLocation?.Z * FeetToMeters ?? 0.0;
        zMax = zMin;
        try
        {
            var box = element.get_BoundingBox(null);
            if (box == null)
                return;
            var values = new List<double>();
            foreach (var x in new[] { box.Min.X, box.Max.X })
            {
                foreach (var y in new[] { box.Min.Y, box.Max.Y })
                {
                    foreach (var z in new[] { box.Min.Z, box.Max.Z })
                        values.Add(toHost.OfPoint(new XYZ(x, y, z)).Z * FeetToMeters);
                }
            }
            zMin = values.Min();
            zMax = values.Max();
        }
        catch
        {
            // Точка размещения остаётся доступной для диагностики, нулевой интервал запрещает автопривязку.
        }
    }

    private static double SafeDouble(Func<double> getter)
    {
        try
        {
            var value = getter();
            return double.IsNaN(value) || double.IsInfinity(value) ? 0.0 : value;
        }
        catch
        {
            return 0.0;
        }
    }

    public static string DecisionKey(Document document, SpatialElement element, string linkInstanceId = "")
    {
        var phaseId = element.get_Parameter(BuiltInParameter.ROOM_PHASE)?.AsElementId();
        var phase = phaseId == null || phaseId == ElementId.InvalidElementId ? null : document.GetElement(phaseId) as Phase;
        return SpatialElementKey.Create(DocumentKey(document), linkInstanceId, element.UniqueId, phase?.UniqueId ?? "");
    }

    internal static SpatialLevelOption LevelOption(Level level) => new SpatialLevelOption
    {
        Id = level.UniqueId,
        Name = level.Name,
        ElevationM = level.ProjectElevation * FeetToMeters,
    };

    internal static string LevelMappingKey(Document host, string sourceDocument, string linkId, string levelId)
        => SpatialElementKey.Create(DocumentKey(host), linkId, sourceDocument + "|" + levelId, "level");

    private static string DocumentKey(Document document) => string.IsNullOrEmpty(document.PathName) ? document.Title : document.PathName;

    private static double Distance(PlanarPoint first, PlanarPoint second)
    {
        var dx = first.X - second.X;
        var dy = first.Y - second.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}
