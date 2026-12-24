using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NPlugin.Core.Geometry;
using NPlugin.Core.Coordination;

namespace NPlugin.Core.ClashAnalysis;

public sealed class LocalRerouteCandidateGenerator
{
    private readonly IPriorityPolicyResolver _priorities;

    public LocalRerouteCandidateGenerator(IPriorityPolicyResolver priorities = null) { _priorities = priorities ?? new PriorityPolicyResolver(); }

    public List<SolutionCandidate> Generate(AnalyticalResult result, AnalysisGeometrySnapshot geometry, ClashAnalysisProfile profile,
        string sourceRevisionHash, CancellationToken cancellationToken)
    {
        var output = new List<SolutionCandidate>();
        var options = profile.RerouteSearch ?? new RerouteSearchOptions();
        if (!options.Enabled || result.EffectiveClassification != ClashClassification.ActionableReal ||
            (result.Assessment.Disposition != ClashDisposition.LocalReroute && result.Assessment.Disposition != ClashDisposition.Move)) return output;
        Validate(options);
        var a = _priorities.Resolve(result.Record.ElementA, profile.PriorityPolicy);
        var b = _priorities.Resolve(result.Record.ElementB, profile.PriorityPolicy);
        var targets = new[] { new { Element = result.Record.ElementA, Priority = a }, new { Element = result.Record.ElementB, Priority = b } }
            .Where(item => PriorityPolicyResolver.Allows(item.Priority, ClashDisposition.LocalReroute)).ToList();
        if (targets.Count == 2 && a.Rank != b.Rank) targets = targets.Where(item => item.Priority.Rank == Math.Max(a.Rank, b.Rank)).ToList();
        var index = new GeometrySnapshotIndex(geometry);
        var spatial = index.BuildSpatialIndex();
        var meshIndices = new Dictionary<string, TriangleMeshIndex>(StringComparer.Ordinal);
        var evaluated = new List<SolutionCandidate>();
        foreach (var target in targets)
        {
            var element = index.Find(target.Element);
            if (!Supported(element)) continue;
            var start = Point3(element.SegmentStart);
            var end = Point3(element.SegmentEnd);
            var axis = (end - start).Normalized();
            var radius = PerpendicularRadius(element.Bounds, axis);
            var neighbors = spatial.Query(element.Bounds.Expand(profile.MoveSearch.MaximumTranslationMillimeters + options.MaximumAddedLengthMillimeters))
                .Where(item => item.StableKey != element.StableKey).ToList();
            var obstacles = neighbors.Select(item => new BypassBox { Min = Point3(item.Bounds.Min), Max = Point3(item.Bounds.Max) }).ToList();
            foreach (var side in Sides(axis, profile.MoveSearch.AllowVerticalMove))
                foreach (var angle in options.FittingAnglesDegrees)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!BypassPlanner.TryPlan(start, end, radius, profile.MoveSearch.ClearanceMillimeters, obstacles, side, angle,
                            out var plan, out _)) continue;
                    var offset = Math.Abs(plan.Offset);
                    var added = AddedLength(plan.Points, start, end);
                    if (offset > profile.MoveSearch.MaximumTranslationMillimeters || added > options.MaximumAddedLengthMillimeters ||
                        plan.Points.Zip(plan.Points.Skip(1), (left, right) => left.DistanceTo(right)).Any(length => length < options.MinimumStraightMillimeters)) continue;
                    var candidate = Create(result, target.Element, element, plan, angle, added, sourceRevisionHash);
                    Evaluate(candidate, element, neighbors, geometry, profile.MoveSearch, meshIndices, result.Record.ConnectedClashCount > 0);
                    evaluated.Add(candidate);
                }
        }
        var valid = evaluated.Where(candidate => candidate.GeometryValidation == ProposalValidation.Approximate)
            .OrderBy(candidate => candidate.AddedLengthMillimeters).ThenBy(candidate => candidate.CandidateId, StringComparer.Ordinal)
            .Take(Math.Max(1, Math.Min(3, options.MaximumCandidates))).ToList();
        foreach (var candidate in valid) candidate.AlternativeCandidateIds = valid.Where(item => item.CandidateId != candidate.CandidateId).Select(item => item.CandidateId).ToList();
        output.AddRange(valid);
        output.AddRange(evaluated.Where(candidate => candidate.GeometryValidation == ProposalValidation.Invalid || candidate.GeometryValidation == ProposalValidation.NeedsData)
            .GroupBy(candidate => candidate.GeometryValidation + string.Join("|", candidate.RejectionReasons), StringComparer.Ordinal)
            .Select(group => group.First()).Take(2));
        if (valid.Count > 0) result.Assessment.Disposition = ClashDisposition.LocalReroute;
        return output;
    }

    private static SolutionCandidate Create(AnalyticalResult result, ClashElementAnalysis element, AnalysisGeometryElement geometry,
        BypassPlan plan, double angle, double added, string sourceRevisionHash)
    {
        var path = plan.Points.Select(Point).ToList();
        var candidate = new SolutionCandidate
        {
            Kind = ClashDisposition.LocalReroute,
            Target = Json.Deserialize<ClashElementIdentity>(Json.Serialize(element.Identity)),
            AffectedElementIds = new List<string> { element.Identity?.UniqueId ?? geometry.StableKey },
            ProposedCenterline = path,
            OriginalBounds = geometry.Bounds,
            FixedAnchors = new List<ClashPointMillimeters> { Point(plan.Points.First()), Point(plan.Points.Last()) },
            SourceRevisionHash = sourceRevisionHash ?? "",
            AddedLengthMillimeters = added,
            GeometryValidation = ProposalValidation.Approximate,
            RequiredFittingAnglesDegrees = new List<double> { angle },
            RequiredFittingCount = path.Count - 2,
            RequiredFittings = new List<string> { $"Dogleg {angle:0.###}°; совместимые типы не подтверждены" },
            EngineeringRisk = "Unknown",
        };
        candidate.DependentOperations.Add("Виртуально: заменить исходный прямой участок на " + (path.Count - 1) + " связанных сегментов с сохранением endpoints.");
        candidate.CostComponents["added_length_mm"] = added;
        candidate.CostComponents["segment_count"] = path.Count - 1;
        candidate.ProposedBounds = CandidateMeshFactory.Bounds(CandidateMeshFactory.Meshes(candidate, new AnalysisGeometrySnapshot { Elements = { geometry } }));
        var idText = result.ResultId + "|" + geometry.StableKey + "|" + string.Join("|", path.Select(point => point.X + ":" + point.Y + ":" + point.Z));
        var hash = Convert.FromBase64String(ClashAnalysisHash.Text(idText));
        candidate.CandidateId = "REROUTE-" + BitConverter.ToString(hash, 0, 12).Replace("-", "").ToLowerInvariant();
        CandidateEngineeringValidator.ApplyReroute(candidate, geometry);
        return candidate;
    }

    private static void Evaluate(SolutionCandidate candidate, AnalysisGeometryElement target, List<AnalysisGeometryElement> neighbors,
        AnalysisGeometrySnapshot geometry, MoveSearchOptions options, IDictionary<string, TriangleMeshIndex> meshIndices, bool group)
    {
        if (candidate.ConstraintChecks.Any(check => check.State == "Failed"))
        {
            candidate.GeometryValidation = ProposalValidation.Invalid;
            candidate.EligibleForExecutionHandoff = false;
            return;
        }
        var meshes = CandidateMeshFactory.Meshes(candidate, geometry);
        if (meshes.Count == 0 || meshes.Any(mesh => !mesh.IsValid()))
        {
            candidate.GeometryValidation = ProposalValidation.NeedsData;
            candidate.RejectionReasons.Add("Не удалось построить swept mesh всех сегментов.");
            return;
        }
        var state = ProposalValidation.Approximate;
        foreach (var mesh in meshes)
            foreach (var neighbor in neighbors)
            {
                var meshBounds = GeometryBoundingBox.FromPoints(mesh.Vertices);
                if (!meshBounds.Intersects(neighbor.Bounds, options.ClearanceMillimeters)) continue;
                if (neighbor.GeometryQuality != "SolidMesh" || neighbor.Mesh?.IsValid() != true)
                {
                    state = ProposalValidation.NeedsData;
                    continue;
                }
                if (!meshIndices.TryGetValue(neighbor.StableKey, out var index)) meshIndices[neighbor.StableKey] = index = new TriangleMeshIndex(neighbor.Mesh);
                var intersection = index.Check(mesh, new ClashVectorMillimeters(), options.ClearanceMillimeters, options.MaximumTrianglePairsPerCandidate);
                if (intersection.State == "Intersect" || intersection.State == "Clearance")
                {
                    candidate.GeometryValidation = ProposalValidation.Invalid;
                    candidate.RejectionReasons.Add("Dogleg создаёт конфликт/нарушает зазор: " + neighbor.StableKey);
                    candidate.ConstraintChecks.Add(Check("neighbor-" + neighbor.StableKey, "Failed", candidate.RejectionReasons.Last(), "SweptMesh+MeshIntersection"));
                    return;
                }
                if (intersection.State == "Incomplete") state = ProposalValidation.NeedsData;
            }
        candidate.ConstraintChecks.Add(Check("swept-segments", state == ProposalValidation.NeedsData ? "NeedsData" : "Passed",
            "Каждый сегмент проверен как swept mesh по всем соседям.", "CandidateMeshFactory"));
        candidate.ConstraintChecks.Add(Check("connector-topology", target.ConnectorTopologyVerified == true ? "Passed" : "NeedsData",
            "Топология коннекторов: " + (target.ConnectorTopologyVerified == true ? "подтверждена" : "неизвестна"), "RevitTopologySidecar"));
        candidate.ConstraintChecks.Add(Check("source-revision", target.RevisionVerified ? "Passed" : "NeedsData",
            "Совместимость RVT/NWC: " + (target.RevisionVerified ? "подтверждена" : "неизвестна"), "RevitTopologySidecar"));
        candidate.ConstraintChecks.Add(Check("group-compatibility", group ? "NeedsData" : "Passed",
            group ? "Требуется проверка совместимости группы." : "Одиночная проблема.", "GroupValidator"));
        candidate.ConstraintChecks.Add(Check("coverage", geometry.CoverageComplete ? "Passed" : "NeedsData", "Покрытие сборки: " + geometry.CoverageComplete, "AnalysisGeometrySnapshot"));
        if (candidate.ConstraintChecks.Any(check => check.State == "Failed")) state = ProposalValidation.Invalid;
        candidate.GeometryValidation = state;
        candidate.EligibleForExecutionHandoff = false;
    }

    private static bool Supported(AnalysisGeometryElement element) => element != null && element.IsStraightSegment && element.SegmentStart != null &&
        element.SegmentEnd != null && element.GeometryQuality == "SolidMesh" && element.Mesh?.IsValid() == true && element.Bounds?.IsValid() == true;

    private static List<Point3> Sides(Point3 axis, bool vertical)
    {
        var result = new List<Point3> { BypassPlanner.GetSideDirection(axis, false), BypassPlanner.GetSideDirection(axis, true) };
        if (vertical && Math.Abs(axis.Z) < 0.999)
        {
            result.Add(new Point3(0, 0, 1));
            result.Add(new Point3(0, 0, -1));
        }
        return result.Where(item => item.Length() > 0.9).GroupBy(item => Tuple.Create(Math.Round(item.X, 6), Math.Round(item.Y, 6), Math.Round(item.Z, 6))).Select(group => group.First()).ToList();
    }

    private static double AddedLength(IList<Point3> points, Point3 start, Point3 end)
    {
        var length = 0.0;
        for (var i = 1; i < points.Count; i++) length += points[i - 1].DistanceTo(points[i]);
        return Math.Max(0, length - start.DistanceTo(end));
    }

    private static double PerpendicularRadius(GeometryBoundingBox bounds, Point3 axis)
    {
        if (Math.Abs(axis.X) > 0.999) return Math.Max(bounds.Max.Y - bounds.Min.Y, bounds.Max.Z - bounds.Min.Z) / 2;
        if (Math.Abs(axis.Y) > 0.999) return Math.Max(bounds.Max.X - bounds.Min.X, bounds.Max.Z - bounds.Min.Z) / 2;
        return Math.Max(bounds.Max.X - bounds.Min.X, bounds.Max.Y - bounds.Min.Y) / 2;
    }

    private static void Validate(RerouteSearchOptions options)
    {
        if (options.MinimumStraightMillimeters < 0 || options.MaximumAddedLengthMillimeters <= 0 || options.FittingAnglesDegrees == null ||
            options.FittingAnglesDegrees.Any(angle => angle <= 0 || angle > 90)) throw new InvalidOperationException("Некорректные ограничения LocalReroute.");
    }

    private static CandidateConstraintCheck Check(string id, string state, string details, string source) => new CandidateConstraintCheck { CheckId = id, State = state, Details = details, Source = source };
    private static Point3 Point3(ClashPointMillimeters point) => new Point3(point.X, point.Y, point.Z);
    private static ClashPointMillimeters Point(Point3 point) => new ClashPointMillimeters { X = point.X, Y = point.Y, Z = point.Z };
}
