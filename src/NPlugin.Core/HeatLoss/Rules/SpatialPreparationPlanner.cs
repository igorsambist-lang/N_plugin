using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NPlugin.Core.HeatLoss.Domain;

namespace NPlugin.Core.HeatLoss.Rules;

/// <summary>Только чтение снимков: строит однозначные соответствия, диагностику и план явно применяемых операций.</summary>
public static class SpatialPreparationPlanner
{
    private const double MinimumOverlapArea = 1e-6;
    private const double MinimumCoverage = 0.8;

    public static SpacePreparationPlan Build(
        IEnumerable<SpatialElementSnapshot> roomInput,
        IEnumerable<SpatialElementSnapshot> spaceInput,
        IEnumerable<SpaceBindingRecord> savedBindings = null,
        bool includeCreateOperations = true)
    {
        var plan = new SpacePreparationPlan
        {
            Rooms = (roomInput ?? Enumerable.Empty<SpatialElementSnapshot>()).Where(room => room != null).ToList(),
            Spaces = (spaceInput ?? Enumerable.Empty<SpatialElementSnapshot>()).Where(space => space != null).ToList(),
        };
        foreach (var element in plan.Rooms.Concat(plan.Spaces))
            SpatialElementFingerprint.Refresh(element);

        var roomsByKey = plan.Rooms.GroupBy(room => room.Key ?? "").ToDictionary(group => group.Key, group => group.First());
        var spacesByKey = plan.Spaces.GroupBy(space => space.Key ?? "").ToDictionary(group => group.Key, group => group.First());
        var matchedRooms = new HashSet<string>();
        var matchedSpaces = new HashSet<string>();
        var blockedRooms = new HashSet<string>();
        var blockedSpaces = new HashSet<string>();
        var diagnostics = new HashSet<string>(StringComparer.Ordinal);

        foreach (var binding in (savedBindings ?? Enumerable.Empty<SpaceBindingRecord>()).Where(binding => binding != null && binding.IsManual))
        {
            if (binding.RoomKey == null || binding.SpaceKey == null
                || !roomsByKey.TryGetValue(binding.RoomKey, out var room)
                || !spacesByKey.TryGetValue(binding.SpaceKey, out var space))
            {
                AddDiagnostic(plan, diagnostics, new SpacePreparationDiagnostic
                {
                    Code = SpacePreparationDiagnosticCode.StaleManualBinding,
                    RoomKey = binding.RoomKey,
                    SpaceKey = binding.SpaceKey,
                    Details = "Room или Space отсутствует в текущем снимке.",
                });
                continue;
            }

            if (!string.Equals(binding.RoomGeometryHash, room.GeometryHash, StringComparison.Ordinal)
                || !string.Equals(binding.SpaceGeometryHash, space.GeometryHash, StringComparison.Ordinal))
            {
                blockedRooms.Add(room.Key);
                blockedSpaces.Add(space.Key);
                AddDiagnostic(plan, diagnostics, Diagnostic(SpacePreparationDiagnosticCode.StaleManualBinding, room, space,
                    "Геометрия или фаза изменились; ручная связь сохранена, но требует повторного подтверждения."));
                continue;
            }

            var error = ValidateManualBinding(room, space);
            if (error.HasValue)
            {
                blockedRooms.Add(room.Key);
                blockedSpaces.Add(space.Key);
                AddDiagnostic(plan, diagnostics, Diagnostic(error.Value, room, space, "Ручная связь не прошла проверку текущей геометрии."));
                continue;
            }

            AddMatch(plan, room, space, true, matchedRooms, matchedSpaces);
        }

        foreach (var binding in (savedBindings ?? Enumerable.Empty<SpaceBindingRecord>()).Where(binding => binding != null && !binding.IsManual))
        {
            if (binding.RoomKey == null || binding.SpaceKey == null
                || !roomsByKey.TryGetValue(binding.RoomKey, out var room)
                || !spacesByKey.TryGetValue(binding.SpaceKey, out var space)
                || !string.Equals(binding.RoomGeometryHash, room.GeometryHash, StringComparison.Ordinal)
                || !string.Equals(binding.SpaceGeometryHash, space.GeometryHash, StringComparison.Ordinal)
                || ValidateManualBinding(room, space).HasValue)
                continue;
            if (matchedRooms.Contains(room.Key) && matchedSpaces.Contains(space.Key))
                continue;
            AddMatch(plan, room, space, false, matchedRooms, matchedSpaces);
        }

        var roomCandidates = new Dictionary<string, List<Overlap>>();
        var spaceCandidates = new Dictionary<string, List<Overlap>>();
        foreach (var room in plan.Rooms)
        {
            if (matchedRooms.Contains(room.Key) || blockedRooms.Contains(room.Key) || !HasGeometry(room))
                continue;
            foreach (var space in plan.Spaces)
            {
                if (matchedSpaces.Contains(space.Key) || blockedSpaces.Contains(space.Key) || !HasGeometry(space))
                    continue;
                if (!PhasesMatch(room, space) || VerticalOverlap(room, space) <= 0.0 || !BoundsOverlap(room.Boundary, space.Boundary))
                    continue;

                var intersection = PlanarPolygonGeometry.IntersectionArea(room.Boundary, space.Boundary);
                if (intersection <= MinimumOverlapArea)
                    continue;
                var overlap = new Overlap(room, space, intersection);
                AddCandidate(roomCandidates, room.Key, overlap);
                AddCandidate(spaceCandidates, space.Key, overlap);
            }
        }

        foreach (var room in plan.Rooms)
        {
            if (matchedRooms.Contains(room.Key) || blockedRooms.Contains(room.Key))
                continue;
            roomCandidates.TryGetValue(room.Key, out var candidates);
            candidates = candidates ?? new List<Overlap>();
            var strong = candidates.Where(candidate => candidate.IsStrong).ToList();
            if (strong.Count == 1 && candidates.All(candidate => candidate == strong[0] || candidate.IsBoundarySliver))
            {
                var strongOverlap = strong[0];
                if (spaceCandidates.TryGetValue(strongOverlap.Space.Key, out var otherCandidates)
                    && otherCandidates.All(candidate => candidate == strongOverlap || candidate.IsBoundarySliver))
                {
                    AddMatch(plan, room, strongOverlap.Space, false, matchedRooms, matchedSpaces);
                    continue;
                }
            }
            if (candidates.Count != 1)
                continue;

            var overlap = candidates[0];
            if (!spaceCandidates.TryGetValue(overlap.Space.Key, out var reverse) || reverse.Count != 1)
                continue;
            if (!overlap.IsStrong)
            {
                AddDiagnostic(plan, diagnostics, Diagnostic(SpacePreparationDiagnosticCode.InsufficientOverlap, room, overlap.Space,
                    OverlapDetails(overlap)));
                blockedRooms.Add(room.Key);
                blockedSpaces.Add(overlap.Space.Key);
                continue;
            }

            AddMatch(plan, room, overlap.Space, false, matchedRooms, matchedSpaces);
        }

        foreach (var room in plan.Rooms)
        {
            if (!room.HasVolume)
                AddDiagnostic(plan, diagnostics, Diagnostic(SpacePreparationDiagnosticCode.RoomWithoutVolume, room, null,
                    "Объём недоступен; проверьте вычисление объёмов и высотные границы."));
            if (matchedRooms.Contains(room.Key))
                continue;

            if (!room.IsPlaced || room.Location == null)
            {
                AddDiagnostic(plan, diagnostics, Diagnostic(SpacePreparationDiagnosticCode.UnplacedRoom, room, null, null));
                continue;
            }
            if (!HasGeometry(room))
            {
                AddDiagnostic(plan, diagnostics, Diagnostic(SpacePreparationDiagnosticCode.RoomWithoutBoundary, room, null, null));
                continue;
            }
            if (blockedRooms.Contains(room.Key))
                continue;

            roomCandidates.TryGetValue(room.Key, out var candidates);
            if (candidates != null && candidates.Count > 1)
            {
                AddDiagnostic(plan, diagnostics, Diagnostic(SpacePreparationDiagnosticCode.AmbiguousMatch, room, null,
                    "Пересечение с пространствами: " + candidates.Count + ". Автоматический выбор не выполнен."));
                continue;
            }
            if (candidates != null && candidates.Count == 1)
            {
                var space = candidates[0].Space;
                if (spaceCandidates.TryGetValue(space.Key, out var reverse) && reverse.Count > 1)
                    AddDiagnostic(plan, diagnostics, Diagnostic(SpacePreparationDiagnosticCode.AmbiguousMatch, room, space,
                        "Пространство пересекает несколько помещений; требуется ручная связь 1:N/N:1."));
                continue;
            }

            if (AddRejectedOverlapDiagnostic(plan, diagnostics, room, plan.Spaces))
                continue;

            AddDiagnostic(plan, diagnostics, Diagnostic(SpacePreparationDiagnosticCode.MissingSpace, room, null, null));
            if (!includeCreateOperations)
                continue;
            if (string.IsNullOrEmpty(room.HostLevelId))
            {
                AddDiagnostic(plan, diagnostics, Diagnostic(SpacePreparationDiagnosticCode.MissingHostLevel, room, null,
                    "Не найден единственный уровень хоста на преобразованной отметке помещения."));
                continue;
            }
            if (string.IsNullOrEmpty(room.HostPhaseId))
            {
                AddDiagnostic(plan, diagnostics, Diagnostic(SpacePreparationDiagnosticCode.MissingHostPhase, room, null,
                    "В хосте не найдена фаза с именем фазы помещения."));
                continue;
            }

            plan.Operations.Add(new SpacePreparationOperation
            {
                OperationId = OperationId(SpacePreparationOperationKind.CreateSpace, room, null),
                Kind = SpacePreparationOperationKind.CreateSpace,
                RoomKey = room.Key,
                RoomId = room.UniqueId,
                RoomNumber = room.Number ?? "",
                RoomName = room.Name ?? "",
                HostLevelId = room.HostLevelId,
                LevelName = room.HostLevelName,
                HostPhaseId = room.HostPhaseId,
                PhaseName = room.HostPhaseName,
                LocationX = room.Location.X,
                LocationY = room.Location.Y,
            });
        }

        foreach (var space in plan.Spaces)
        {
            if (!space.HasVolume)
                AddDiagnostic(plan, diagnostics, Diagnostic(SpacePreparationDiagnosticCode.SpaceWithoutVolume, space: space, room: null,
                    details: "Объём недоступен; проверьте вычисление объёмов и высотные границы."));
            if (matchedSpaces.Contains(space.Key))
                continue;
            if (!space.IsPlaced || space.Location == null)
            {
                AddDiagnostic(plan, diagnostics, Diagnostic(SpacePreparationDiagnosticCode.UnplacedSpace, null, space, null));
                continue;
            }
            if (!HasGeometry(space))
            {
                AddDiagnostic(plan, diagnostics, Diagnostic(SpacePreparationDiagnosticCode.SpaceWithoutBoundary, null, space, null));
                continue;
            }
            if (blockedSpaces.Contains(space.Key))
                continue;

            spaceCandidates.TryGetValue(space.Key, out var candidates);
            if (candidates != null && candidates.Count > 0)
            {
                if (candidates.Count > 1)
                    AddDiagnostic(plan, diagnostics, Diagnostic(SpacePreparationDiagnosticCode.AmbiguousMatch, null, space,
                        "Пересечение с помещениями: " + candidates.Count + ". Автоматический выбор не выполнен."));
                continue;
            }

            AddDiagnostic(plan, diagnostics, Diagnostic(SpacePreparationDiagnosticCode.SpaceWithoutRoom, null, space,
                "Пространство сохранено и не предложено к удалению."));
        }

        foreach (var match in plan.Matches)
        {
            var room = roomsByKey[match.RoomKey];
            var space = spacesByKey[match.SpaceKey];
            if (string.Equals(room.Number ?? "", space.Number ?? "", StringComparison.Ordinal)
                && string.Equals(room.Name ?? "", space.Name ?? "", StringComparison.Ordinal))
                continue;

            plan.Operations.Add(new SpacePreparationOperation
            {
                OperationId = OperationId(SpacePreparationOperationKind.UpdateIdentity, room, space),
                Kind = SpacePreparationOperationKind.UpdateIdentity,
                RoomKey = room.Key,
                SpaceKey = space.Key,
                RoomId = room.UniqueId,
                SpaceId = space.UniqueId,
                RoomNumber = room.Number ?? "",
                RoomName = room.Name ?? "",
                SpaceNumber = space.Number ?? "",
                SpaceName = space.Name ?? "",
                LevelName = space.LevelName,
                PhaseName = space.PhaseName,
                ExpectedSpaceNumber = space.Number ?? "",
                ExpectedSpaceName = space.Name ?? "",
            });
        }

        return plan;
    }

    public static List<SpacePreparationOperation> SelectOperations(
        SpacePreparationPlan plan,
        IEnumerable<string> selectedOperationIds)
    {
        if (plan == null)
            return new List<SpacePreparationOperation>();

        var selectedIds = new HashSet<string>(selectedOperationIds ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
        return plan.Operations.Where(operation => selectedIds.Contains(operation.OperationId)).ToList();
    }

    public static SpacePreparationDiagnosticCode? ValidateManualBinding(SpatialElementSnapshot room, SpatialElementSnapshot space)
    {
        if (room == null || space == null)
            return SpacePreparationDiagnosticCode.StaleManualBinding;
        if (!room.IsPlaced || room.Location == null)
            return SpacePreparationDiagnosticCode.UnplacedRoom;
        if (!space.IsPlaced || space.Location == null)
            return SpacePreparationDiagnosticCode.UnplacedSpace;
        if (!HasGeometry(room))
            return SpacePreparationDiagnosticCode.RoomWithoutBoundary;
        if (!HasGeometry(space))
            return SpacePreparationDiagnosticCode.SpaceWithoutBoundary;
        if (!PhasesMatch(room, space))
            return SpacePreparationDiagnosticCode.PhaseMismatch;
        if (VerticalOverlap(room, space) <= 0.0)
            return SpacePreparationDiagnosticCode.VerticalMismatch;
        return PlanarPolygonGeometry.IntersectionArea(room.Boundary, space.Boundary) > MinimumOverlapArea
            ? (SpacePreparationDiagnosticCode?)null
            : SpacePreparationDiagnosticCode.InsufficientOverlap;
    }

    private static bool AddRejectedOverlapDiagnostic(
        SpacePreparationPlan plan,
        HashSet<string> diagnostics,
        SpatialElementSnapshot room,
        IEnumerable<SpatialElementSnapshot> spaces)
    {
        var found = false;
        foreach (var space in spaces.Where(candidate => HasGeometry(candidate) && BoundsOverlap(room.Boundary, candidate.Boundary)))
        {
            if (PlanarPolygonGeometry.IntersectionArea(room.Boundary, space.Boundary) <= MinimumOverlapArea)
                continue;
            if (VerticalOverlap(room, space) <= 0.0
                && !string.IsNullOrEmpty(room.HostLevelId) && !string.IsNullOrEmpty(space.LevelId)
                && room.HostLevelId != space.LevelId
                && Math.Abs(room.LevelElevation - space.LevelElevation) > SpatialLevelMatcher.ToleranceM)
                continue;
            if (!PhasesMatch(room, space))
            {
                AddDiagnostic(plan, diagnostics, Diagnostic(SpacePreparationDiagnosticCode.PhaseMismatch, room, space, null));
                found = true;
            }
            else if (VerticalOverlap(room, space) <= 0.0)
            {
                AddDiagnostic(plan, diagnostics, Diagnostic(SpacePreparationDiagnosticCode.VerticalMismatch, room, space, null));
                found = true;
            }
        }

        return found;
    }

    private static void AddMatch(
        SpacePreparationPlan plan,
        SpatialElementSnapshot room,
        SpatialElementSnapshot space,
        bool manual,
        HashSet<string> matchedRooms,
        HashSet<string> matchedSpaces)
    {
        if (plan.Matches.Any(match => match.RoomKey == room.Key && match.SpaceKey == space.Key))
            return;
        plan.Matches.Add(new SpacePreparationMatch { RoomKey = room.Key, SpaceKey = space.Key, IsManual = manual });
        plan.Bindings.Add(new SpaceBindingRecord
        {
            RoomKey = room.Key,
            SpaceKey = space.Key,
            RoomId = room.UniqueId,
            SpaceId = space.UniqueId,
            LinkInstanceId = room.LinkInstanceId,
            PhaseId = room.PhaseId,
            IsManual = manual,
            RoomGeometryHash = room.GeometryHash,
            SpaceGeometryHash = space.GeometryHash,
        });
        matchedRooms.Add(room.Key);
        matchedSpaces.Add(space.Key);
    }

    private static bool HasGeometry(SpatialElementSnapshot element)
    {
        return element.Boundary != null && PlanarPolygonGeometry.Area(element.Boundary) > MinimumOverlapArea;
    }

    private static bool PhasesMatch(SpatialElementSnapshot room, SpatialElementSnapshot space)
    {
        if (!string.IsNullOrEmpty(room.PhaseId) && string.Equals(room.PhaseId, space.PhaseId, StringComparison.Ordinal))
            return true;
        return !string.IsNullOrEmpty(room.PhaseName)
               && string.Equals(room.PhaseName, space.PhaseName, StringComparison.OrdinalIgnoreCase);
    }

    private static double VerticalOverlap(SpatialElementSnapshot room, SpatialElementSnapshot space)
    {
        return Math.Min(room.ZMax, space.ZMax) - Math.Max(room.ZMin, space.ZMin);
    }

    private static bool BoundsOverlap(PlanarPolygon first, PlanarPolygon second)
    {
        return PlanarPolygonGeometry.TryGetBounds(first, out var aMinX, out var aMinY, out var aMaxX, out var aMaxY)
               && PlanarPolygonGeometry.TryGetBounds(second, out var bMinX, out var bMinY, out var bMaxX, out var bMaxY)
               && aMaxX > bMinX && bMaxX > aMinX && aMaxY > bMinY && bMaxY > aMinY;
    }

    private static void AddCandidate(Dictionary<string, List<Overlap>> candidates, string key, Overlap overlap)
    {
        if (!candidates.TryGetValue(key, out var list))
            candidates[key] = list = new List<Overlap>();
        list.Add(overlap);
    }

    private static string OverlapDetails(Overlap overlap)
    {
        return string.Format(CultureInfo.InvariantCulture,
            "Пересечение {0:0.###} м²; покрытие Room {1:P1}, Space {2:P2}; высотное покрытие {3:P1}/{4:P1}.",
            overlap.IntersectionArea, overlap.RoomCoverage, overlap.SpaceCoverage, overlap.RoomVerticalCoverage, overlap.SpaceVerticalCoverage);
    }

    private static string OperationId(SpacePreparationOperationKind kind, SpatialElementSnapshot room, SpatialElementSnapshot space)
    {
        return kind + ":" + room.Key + ":" + (space?.Key ?? "");
    }

    private static SpacePreparationDiagnostic Diagnostic(
        SpacePreparationDiagnosticCode code,
        SpatialElementSnapshot room,
        SpatialElementSnapshot space,
        string details)
    {
        return new SpacePreparationDiagnostic
        {
            Code = code,
            RoomKey = room?.Key,
            SpaceKey = space?.Key,
            RoomLabel = room?.DisplayName,
            SpaceLabel = space?.DisplayName,
            LevelName = room?.LevelName ?? space?.LevelName,
            Details = details,
        };
    }

    private static void AddDiagnostic(SpacePreparationPlan plan, HashSet<string> keys, SpacePreparationDiagnostic diagnostic)
    {
        var key = diagnostic.Code + "|" + diagnostic.RoomKey + "|" + diagnostic.SpaceKey;
        if (keys.Add(key))
            plan.Diagnostics.Add(diagnostic);
    }

    private sealed class Overlap
    {
        public Overlap(SpatialElementSnapshot room, SpatialElementSnapshot space, double intersectionArea)
        {
            Room = room;
            Space = space;
            IntersectionArea = intersectionArea;
            var vertical = VerticalOverlap(room, space);
            var roomArea = PlanarPolygonGeometry.Area(room.Boundary);
            var spaceArea = PlanarPolygonGeometry.Area(space.Boundary);
            RoomCoverage = intersectionArea / roomArea;
            SpaceCoverage = intersectionArea / spaceArea;
            RoomVerticalCoverage = vertical / Math.Max(MinimumOverlapArea, room.ZMax - room.ZMin);
            SpaceVerticalCoverage = vertical / Math.Max(MinimumOverlapArea, space.ZMax - space.ZMin);
        }

        public SpatialElementSnapshot Room { get; }
        public SpatialElementSnapshot Space { get; }
        public double IntersectionArea { get; }
        public double RoomCoverage { get; }
        public double SpaceCoverage { get; }
        public double RoomVerticalCoverage { get; }
        public double SpaceVerticalCoverage { get; }
        public bool IsBoundarySliver => IntersectionArea <= 0.05 && RoomCoverage <= 0.01 && SpaceCoverage <= 0.01;
        public bool IsStrong => RoomCoverage >= MinimumCoverage && SpaceCoverage >= MinimumCoverage
                                && RoomVerticalCoverage >= MinimumCoverage && SpaceVerticalCoverage >= MinimumCoverage;
    }
}
