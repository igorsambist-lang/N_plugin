using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NPlugin.Core.Coordination;

namespace NPlugin.Core.ClashAnalysis;

public sealed class GridRerouteCandidateGenerator
{
    private readonly IPriorityPolicyResolver _priorities;
    public GridRerouteCandidateGenerator(IPriorityPolicyResolver priorities = null) { _priorities = priorities ?? new PriorityPolicyResolver(); }

    public List<SolutionCandidate> Generate(AnalyticalResult result, AnalysisGeometrySnapshot geometry, ClashAnalysisProfile profile,
        string sourceRevisionHash, CancellationToken cancellationToken)
    {
        var output = new List<SolutionCandidate>();
        if (!profile.AStarSearch.Enabled || result.EffectiveClassification != ClashClassification.ActionableReal) return output;
        var a = _priorities.Resolve(result.Record.ElementA, profile.PriorityPolicy);
        var b = _priorities.Resolve(result.Record.ElementB, profile.PriorityPolicy);
        var allowA = PriorityPolicyResolver.Allows(a, ClashDisposition.LocalReroute);
        var allowB = PriorityPolicyResolver.Allows(b, ClashDisposition.LocalReroute);
        var targetElement = allowA && (!allowB || a.Rank >= b.Rank) ? result.Record.ElementA : allowB ? result.Record.ElementB : null;
        var target = new GeometrySnapshotIndex(geometry).Find(targetElement);
        if (target == null || !target.IsStraightSegment || target.SegmentStart == null || target.SegmentEnd == null ||
            target.GeometryQuality != "SolidMesh" || target.Mesh?.IsValid() != true) return output;
        var path = FindPath(target, geometry, profile, cancellationToken);
        if (path == null) return output;
        var candidate = Create(result, target, path, sourceRevisionHash);
        Validate(candidate, target, geometry, profile.MoveSearch);
        output.Add(candidate);
        return output;
    }

    private static List<ClashPointMillimeters> FindPath(AnalysisGeometryElement target, AnalysisGeometrySnapshot geometry,
        ClashAnalysisProfile profile, CancellationToken cancellationToken)
    {
        var options = profile.AStarSearch;
        if (options.MaximumExpandedNodes < 1) return null;
        var start = target.SegmentStart;
        var goal = target.SegmentEnd;
        var x = target.Bounds.Max.X - target.Bounds.Min.X;
        var y = target.Bounds.Max.Y - target.Bounds.Min.Y;
        var z = target.Bounds.Max.Z - target.Bounds.Min.Z;
        var perpendicular = Math.Max(25, Math.Min(x, Math.Min(y, z)) / 2);
        var cell = perpendicular;
        var delta = new ClashVectorMillimeters { X = goal.X - start.X, Y = goal.Y - start.Y, Z = goal.Z - start.Z };
        var goalGrid = new Int3(Round(delta.X / cell), Round(delta.Y / cell), Round(delta.Z / cell));
        if (Math.Abs(goalGrid.X * cell - delta.X) > 1e-5 || Math.Abs(goalGrid.Y * cell - delta.Y) > 1e-5 || Math.Abs(goalGrid.Z * cell - delta.Z) > 1e-5)
            return null;
        var axis = new ClashVectorMillimeters { X = delta.X, Y = delta.Y, Z = delta.Z };
        var radius = Math.Abs(axis.X) >= Math.Abs(axis.Y) && Math.Abs(axis.X) >= Math.Abs(axis.Z)
            ? Math.Max(y, z) / 2
            : Math.Abs(axis.Y) >= Math.Abs(axis.Z) ? Math.Max(x, z) / 2 : Math.Max(x, y) / 2;
        var clearance = profile.MoveSearch.ClearanceMillimeters;
        var obstacles = geometry.Elements.Where(item => item.StableKey != target.StableKey && item.Bounds?.IsValid() == true)
            .Where(item => item.Bounds.Intersects(target.Bounds.Expand(profile.MoveSearch.MaximumTranslationMillimeters + profile.RerouteSearch.MaximumAddedLengthMillimeters)))
            .Select(item => item.Bounds.Expand(radius + clearance)).ToList();
        var maximumSteps = Math.Min(100, (int)Math.Ceiling(profile.MoveSearch.MaximumTranslationMillimeters / cell) + 10);
        bool InRegion(Int3 point) => Math.Abs(point.X) <= maximumSteps + Math.Abs(goalGrid.X) && Math.Abs(point.Y) <= maximumSteps + Math.Abs(goalGrid.Y) && Math.Abs(point.Z) <= maximumSteps + Math.Abs(goalGrid.Z);
        bool Free(Int3 point)
        {
            if (!InRegion(point)) return false;
            if (point.Equals(Int3.Zero) || point.Equals(goalGrid)) return true;
            var world = new ClashPointMillimeters { X = start.X + point.X * cell, Y = start.Y + point.Y * cell, Z = start.Z + point.Z * cell };
            return !obstacles.Any(box => box.Intersects(new GeometryBoundingBox { Min = world, Max = world }));
        }
        var startState = new State(Int3.Zero, -1);
        var best = new Dictionary<State, double> { [startState] = 0 };
        var parent = new Dictionary<State, State>();
        var open = new SortedSet<OpenNode>(OpenNode.Comparer);
        open.Add(new OpenNode(startState, Heuristic(Int3.Zero, goalGrid) * cell, 0, 0));
        var expanded = 0;
        State? found = null;
        while (open.Count > 0 && expanded < options.MaximumExpandedNodes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var currentNode = open.Min;
            open.Remove(currentNode);
            if (!best.TryGetValue(currentNode.State, out var currentCost) || currentCost != currentNode.Cost) continue;
            if (currentNode.State.Point.Equals(goalGrid)) { found = currentNode.State; break; }
            expanded++;
            foreach (var direction in Directions(profile.MoveSearch.AllowVerticalMove))
            {
                if (currentNode.State.Heading >= 0 && currentNode.State.Heading == Opposite(direction)) continue;
                var next = currentNode.State.Point + direction;
                if (!Free(next)) continue;
                var turn = currentNode.State.Heading >= 0 && currentNode.State.Heading != direction;
                var nextState = new State(next, direction);
                var cost = currentCost + cell * (turn ? 1.25 : 1);
                if (best.TryGetValue(nextState, out var previous) && previous <= cost) continue;
                best[nextState] = cost;
                parent[nextState] = currentNode.State;
                open.Add(new OpenNode(nextState, cost + Heuristic(next, goalGrid) * cell, cost, open.Count + expanded));
            }
        }
        if (found == null) return null;
        var states = new List<State>();
        var current = found.Value;
        states.Add(current);
        while (!current.Equals(startState)) { current = parent[current]; states.Add(current); }
        states.Reverse();
        var points = states.Select(state => new ClashPointMillimeters
        {
            X = start.X + state.Point.X * cell,
            Y = start.Y + state.Point.Y * cell,
            Z = start.Z + state.Point.Z * cell,
        }).ToList();
        var compressed = Compress(points);
        if (compressed.Zip(compressed.Skip(1), (left, right) => left.DistanceTo(right)).Any(length => length < profile.RerouteSearch.MinimumStraightMillimeters)) return null;
        var length = points.Zip(points.Skip(1), (left, right) => left.DistanceTo(right)).Sum();
        return length - start.DistanceTo(goal) <= profile.RerouteSearch.MaximumAddedLengthMillimeters ? compressed : null;
    }

    private static SolutionCandidate Create(AnalyticalResult result, AnalysisGeometryElement target, List<ClashPointMillimeters> path, string sourceRevisionHash)
    {
        var added = path.Zip(path.Skip(1), (left, right) => left.DistanceTo(right)).Sum() - target.SegmentStart.DistanceTo(target.SegmentEnd);
        var candidate = new SolutionCandidate
        {
            Kind = ClashDisposition.LocalReroute,
            Target = Json.Deserialize<ClashElementIdentity>(Json.Serialize(target.Identity)),
            AffectedElementIds = new List<string> { target.Identity?.UniqueId ?? target.StableKey },
            ProposedCenterline = path,
            OriginalBounds = target.Bounds,
            FixedAnchors = new List<ClashPointMillimeters> { path.First(), path.Last() },
            AddedLengthMillimeters = added,
            SourceRevisionHash = sourceRevisionHash,
            GeometryValidation = ProposalValidation.Approximate,
            RequiredFittingAnglesDegrees = path.Count > 2 ? new List<double> { 90 } : new List<double>(),
            RequiredFittingCount = path.Count - 2,
            RequiredFittings = new List<string> { "A* 90° grid; доступные fittings не подтверждены" },
            EngineeringRisk = "Unknown",
        };
        candidate.ProposedBounds = CandidateMeshFactory.Bounds(CandidateMeshFactory.Meshes(candidate, new AnalysisGeometrySnapshot { Elements = { target } }));
        var id = Convert.FromBase64String(ClashAnalysisHash.Text(result.ResultId + "|" + string.Join("|", path.Select(point => point.X + ":" + point.Y + ":" + point.Z))));
        candidate.CandidateId = "ASTAR-" + BitConverter.ToString(id, 0, 12).Replace("-", "").ToLowerInvariant();
        candidate.ConstraintChecks.Add(Check("grid-search", "Passed", "A* ограниченной 3D-сетки; путь подлежит mesh-проверке.", "GridReroute"));
        candidate.ConstraintChecks.Add(Check("source-revision", target.RevisionVerified ? "Passed" : "NeedsData", "RVT revision: " + target.RevisionVerified, "RevitTopologySidecar"));
        candidate.ConstraintChecks.Add(Check("group-compatibility", result.Record.ConnectedClashCount > 0 ? "NeedsData" : "Passed", "Групповая совместимость проверяется отдельно.", "GroupValidator"));
        CandidateEngineeringValidator.ApplyReroute(candidate, target);
        return candidate;
    }

    private static void Validate(SolutionCandidate candidate, AnalysisGeometryElement target, AnalysisGeometrySnapshot geometry, MoveSearchOptions options)
    {
        var meshes = CandidateMeshFactory.Meshes(candidate, geometry);
        foreach (var mesh in meshes)
            foreach (var neighbor in geometry.Elements.Where(item => item.StableKey != target.StableKey))
            {
                if (!GeometryBoundingBox.FromPoints(mesh.Vertices).Intersects(neighbor.Bounds, options.ClearanceMillimeters)) continue;
                if (neighbor.GeometryQuality != "SolidMesh" || neighbor.Mesh?.IsValid() != true)
                {
                    candidate.GeometryValidation = ProposalValidation.NeedsData;
                    continue;
                }
                var intersection = new TriangleMeshIndex(neighbor.Mesh).Check(mesh, new ClashVectorMillimeters(), options.ClearanceMillimeters, options.MaximumTrianglePairsPerCandidate);
                if (intersection.State == "Intersect" || intersection.State == "Clearance")
                {
                    candidate.GeometryValidation = ProposalValidation.Invalid;
                    candidate.RejectionReasons.Add("A* путь создаёт конфликт: " + neighbor.StableKey);
                    return;
                }
                if (intersection.State == "Incomplete") candidate.GeometryValidation = ProposalValidation.NeedsData;
            }
        candidate.ConstraintChecks.Add(Check("swept-segments", candidate.GeometryValidation == ProposalValidation.Approximate ? "Passed" : "NeedsData",
            "Финальный путь проверен swept mesh по всем соседям.", "CandidateMeshFactory"));
        if (candidate.ConstraintChecks.Any(check => check.State == "Failed")) candidate.GeometryValidation = ProposalValidation.Invalid;
        candidate.EligibleForExecutionHandoff = false;
    }

    private static List<ClashPointMillimeters> Compress(List<ClashPointMillimeters> points)
    {
        if (points.Count <= 2) return points;
        var result = new List<ClashPointMillimeters> { points[0] };
        for (var i = 1; i < points.Count - 1; i++)
        {
            var before = new ClashVectorMillimeters { X = points[i].X - result.Last().X, Y = points[i].Y - result.Last().Y, Z = points[i].Z - result.Last().Z };
            var after = new ClashVectorMillimeters { X = points[i + 1].X - points[i].X, Y = points[i + 1].Y - points[i].Y, Z = points[i + 1].Z - points[i].Z };
            if (Math.Abs(before.X * after.Y - before.Y * after.X) > 1e-6 || Math.Abs(before.X * after.Z - before.Z * after.X) > 1e-6 || Math.Abs(before.Y * after.Z - before.Z * after.Y) > 1e-6)
                result.Add(points[i]);
        }
        result.Add(points.Last());
        return result;
    }

    private static IEnumerable<int> Directions(bool vertical)
    {
        for (var direction = 0; direction < 6; direction++) if (vertical || direction < 4) yield return direction;
    }
    private static int Opposite(int direction) => direction % 2 == 0 ? direction + 1 : direction - 1;
    private static int Heuristic(Int3 a, Int3 b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) + Math.Abs(a.Z - b.Z);
    private static int Round(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);
    private static CandidateConstraintCheck Check(string id, string state, string details, string source) => new CandidateConstraintCheck { CheckId = id, State = state, Details = details, Source = source };

    private struct Int3 : IEquatable<Int3>
    {
        public Int3(int x, int y, int z) { X = x; Y = y; Z = z; }
        public int X { get; }
        public int Y { get; }
        public int Z { get; }
        public static Int3 Zero => new Int3(0, 0, 0);
        public static Int3 operator +(Int3 point, int direction) => new Int3(point.X + (direction == 0 ? 1 : direction == 1 ? -1 : 0), point.Y + (direction == 2 ? 1 : direction == 3 ? -1 : 0), point.Z + (direction == 4 ? 1 : direction == 5 ? -1 : 0));
        public bool Equals(Int3 other) => X == other.X && Y == other.Y && Z == other.Z;
        public override bool Equals(object obj) => obj is Int3 other && Equals(other);
        public override int GetHashCode() => (X * 397 ^ Y) * 397 ^ Z;
    }

    private struct State : IEquatable<State>
    {
        public State(Int3 point, int heading) { Point = point; Heading = heading; }
        public Int3 Point { get; }
        public int Heading { get; }
        public bool Equals(State other) => Point.Equals(other.Point) && Heading == other.Heading;
        public override bool Equals(object obj) => obj is State other && Equals(other);
        public override int GetHashCode() => Point.GetHashCode() * 397 ^ Heading;
    }

    private struct OpenNode
    {
        public OpenNode(State state, double score, double cost, int sequence) { State = state; Score = score; Cost = cost; Sequence = sequence; }
        public State State { get; }
        public double Score { get; }
        public double Cost { get; }
        public int Sequence { get; }
        public static IComparer<OpenNode> Comparer => Comparer<OpenNode>.Create((left, right) =>
        {
            var result = left.Score.CompareTo(right.Score);
            if (result != 0) return result;
            result = left.Cost.CompareTo(right.Cost);
            if (result != 0) return result;
            result = left.Sequence.CompareTo(right.Sequence);
            if (result != 0) return result;
            return left.State.GetHashCode().CompareTo(right.State.GetHashCode());
        });
    }
}
