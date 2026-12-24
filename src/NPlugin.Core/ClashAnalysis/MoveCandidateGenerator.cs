using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NPlugin.Core.Coordination;

namespace NPlugin.Core.ClashAnalysis;

public sealed class MoveCandidateGenerator
{
    private readonly IPriorityPolicyResolver _priorities;

    public MoveCandidateGenerator(IPriorityPolicyResolver priorities = null)
    {
        _priorities = priorities ?? new PriorityPolicyResolver();
    }

    public List<SolutionCandidate> Generate(AnalyticalResult result, AnalysisGeometrySnapshot geometry, ClashAnalysisProfile profile,
        string sourceRevisionHash, CancellationToken cancellationToken)
    {
        if (result == null) throw new ArgumentNullException(nameof(result));
        if (geometry == null) throw new ArgumentNullException(nameof(geometry));
        profile = profile ?? PriorityPolicyResolver.DefaultProfile();
        var options = profile.MoveSearch ?? new MoveSearchOptions();
        Validate(options);
        var output = new List<SolutionCandidate>();
        if (!options.Enabled || result.EffectiveClassification != ClashClassification.ActionableReal ||
            (result.Assessment.Disposition != ClashDisposition.Move && result.Assessment.Disposition != ClashDisposition.LocalReroute) ||
            result.Record.IsDuplicateReport) return output;

        var priorityA = _priorities.Resolve(result.Record.ElementA, profile.PriorityPolicy);
        var priorityB = _priorities.Resolve(result.Record.ElementB, profile.PriorityPolicy);
        var targets = Targets(result, priorityA, priorityB).Where(item => PriorityPolicyResolver.Allows(item.Priority, ClashDisposition.Move)).ToList();
        if (targets.Count == 0) return output;
        var index = new GeometrySnapshotIndex(geometry);
        var spatial = index.BuildSpatialIndex();
        var meshIndices = new Dictionary<string, TriangleMeshIndex>(StringComparer.Ordinal);
        var evaluated = new List<SolutionCandidate>();
        foreach (var target in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var element = index.Find(target.Element);
            if (!Supported(element, out var reason))
            {
                result.Assessment.Warnings.Add("Move для " + target.Element.Identity?.DisplayName + ": " + reason);
                continue;
            }
            var neighbors = spatial.Query(element.Bounds.Expand(options.MaximumTranslationMillimeters + options.ClearanceMillimeters))
                .Where(item => item.StableKey != element.StableKey).ToList();
            var axis = AxisIndex(element);
            if (axis < 0)
            {
                result.Assessment.Warnings.Add("Move поддерживает только прямой сегмент с осью, совпадающей с проектной X/Y/Z.");
                continue;
            }
            foreach (var direction in Directions(axis, options.AllowVerticalMove))
            {
                foreach (var distance in Offsets(element.Bounds, neighbors, direction, options))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var candidate = CreateCandidate(result, target.Element, element, direction, distance, sourceRevisionHash);
                    Evaluate(candidate, element, neighbors, geometry, options, meshIndices, result.Record.ConnectedClashCount > 0,
                        result.Assessment.RequiredDisciplineChecks);
                    evaluated.Add(candidate);
                }
            }
        }

        var valid = evaluated.Where(candidate => candidate.GeometryValidation == ProposalValidation.Approximate ||
                candidate.GeometryValidation == ProposalValidation.VerifiedWithinSnapshot)
            .OrderBy(candidate => candidate.Cost ?? double.PositiveInfinity).ThenBy(candidate => Length(candidate.Translation))
            .ThenBy(candidate => candidate.CandidateId, StringComparer.Ordinal).Take(Math.Max(1, Math.Min(3, options.MaximumCandidates))).ToList();
        foreach (var candidate in valid)
            candidate.AlternativeCandidateIds = valid.Where(item => item.CandidateId != candidate.CandidateId).Select(item => item.CandidateId).ToList();
        output.AddRange(valid);
        output.AddRange(evaluated.Where(candidate => candidate.GeometryValidation == ProposalValidation.Invalid || candidate.GeometryValidation == ProposalValidation.NeedsData)
            .GroupBy(candidate => candidate.GeometryValidation + "|" + string.Join("|", candidate.RejectionReasons), StringComparer.Ordinal)
            .Select(group => group.OrderBy(candidate => Length(candidate.Translation)).ThenBy(candidate => candidate.CandidateId, StringComparer.Ordinal).First())
            .OrderBy(candidate => Length(candidate.Translation)).Take(4));
        if (valid.Count == 0 && evaluated.Count > 0)
        {
            result.Assessment.Disposition = evaluated.Any(candidate => candidate.GeometryValidation == ProposalValidation.NeedsData)
                ? ClashDisposition.InsufficientData : ClashDisposition.NoFeasibleSolution;
            result.Assessment.Warnings.Add("В проверенной области и настройках Move нет подтверждённого варианта; альтернативы не выдумываются.");
        }
        else if (valid.Count > 0) result.Assessment.Disposition = ClashDisposition.Move;
        else if (evaluated.Count == 0) result.Assessment.Disposition = ClashDisposition.InsufficientData;
        return output;
    }

    private static IEnumerable<TargetSide> Targets(AnalyticalResult result, PriorityDecision a, PriorityDecision b)
    {
        if (a.Mobility == MobilityPolicy.Conditional && b.Mobility == MobilityPolicy.Conditional)
        {
            if (a.Rank == b.Rank)
            {
                yield return new TargetSide { Element = result.Record.ElementA, Priority = a };
                yield return new TargetSide { Element = result.Record.ElementB, Priority = b };
            }
            else if (a.Rank > b.Rank) yield return new TargetSide { Element = result.Record.ElementA, Priority = a };
            else yield return new TargetSide { Element = result.Record.ElementB, Priority = b };
        }
        else if (a.Mobility == MobilityPolicy.Conditional) yield return new TargetSide { Element = result.Record.ElementA, Priority = a };
        else if (b.Mobility == MobilityPolicy.Conditional) yield return new TargetSide { Element = result.Record.ElementB, Priority = b };
    }

    private static bool Supported(AnalysisGeometryElement element, out string reason)
    {
        if (element == null) { reason = "элемент не найден в снимке однозначно."; return false; }
        if (!element.IsStraightSegment || element.SegmentStart == null || element.SegmentEnd == null)
        { reason = "прямолинейность и центральная линия не подтверждены."; return false; }
        if (element.EndpointsAllowTranslation == false)
        { reason = "endpoints зафиксированы; необходим LocalReroute или ручное решение."; return false; }
        if (element.GeometryQuality != "SolidMesh" || element.Mesh?.IsValid() != true)
        { reason = "нужен полный SolidMesh, получено: " + element.GeometryQuality + "."; return false; }
        if (element.Bounds?.IsValid() != true) { reason = "габарит отсутствует."; return false; }
        reason = "";
        return true;
    }

    private static SolutionCandidate CreateCandidate(AnalyticalResult result, ClashElementAnalysis target, AnalysisGeometryElement geometry,
        Direction direction, double distance, string sourceRevisionHash)
    {
        var translation = new ClashVectorMillimeters { X = direction.X * distance, Y = direction.Y * distance, Z = direction.Z * distance };
        var identity = Json.Deserialize<ClashElementIdentity>(Json.Serialize(target.Identity));
        var idText = result.ResultId + "|" + geometry.StableKey + "|" + translation.X.ToString("R") + "|" + translation.Y.ToString("R") + "|" + translation.Z.ToString("R");
        var hash = Convert.FromBase64String(ClashAnalysisHash.Text(idText));
        return new SolutionCandidate
        {
            CandidateId = "MOVE-" + BitConverter.ToString(hash, 0, 12).Replace("-", "").ToLowerInvariant(),
            Kind = ClashDisposition.Move,
            Target = identity,
            AffectedElementIds = new List<string> { target.Identity?.UniqueId ?? target.Identity?.StableItemGuid ?? geometry.StableKey },
            Translation = translation,
            ProposedCenterline = new List<ClashPointMillimeters> { Translate(geometry.SegmentStart, translation), Translate(geometry.SegmentEnd, translation) },
            OriginalBounds = geometry.Bounds,
            ProposedBounds = geometry.Bounds.Translate(translation),
            SourceRevisionHash = sourceRevisionHash ?? "",
            EngineeringRisk = "Unknown",
        };
    }

    private static void Evaluate(SolutionCandidate candidate, AnalysisGeometryElement target, List<AnalysisGeometryElement> neighbors,
        AnalysisGeometrySnapshot geometry, MoveSearchOptions options, IDictionary<string, TriangleMeshIndex> meshIndices,
        bool groupRequiresCheck, IEnumerable<string> requiredChecks)
    {
        candidate.ConstraintChecks.Add(Check("hard-lock-target", "Passed", "Цель имеет Conditional в PriorityPolicy.", "PriorityPolicy"));
        var movedBounds = target.Bounds.Translate(candidate.Translation);
        var state = ProposalValidation.VerifiedWithinSnapshot;
        var required = new List<string>();
        foreach (var neighbor in neighbors)
        {
            if (!movedBounds.Intersects(neighbor.Bounds, options.ClearanceMillimeters)) continue;
            if (neighbor.GeometryQuality != "SolidMesh" || neighbor.Mesh?.IsValid() != true)
            {
                state = ProposalValidation.NeedsData;
                candidate.ConstraintChecks.Add(Check("neighbor-mesh", "NeedsData", "Нет полного SolidMesh: " + neighbor.StableKey, "AnalysisGeometrySnapshot"));
                continue;
            }
            if (!meshIndices.TryGetValue(neighbor.StableKey, out var meshIndex))
                meshIndices[neighbor.StableKey] = meshIndex = new TriangleMeshIndex(neighbor.Mesh);
            var intersection = meshIndex.Check(target.Mesh, candidate.Translation, options.ClearanceMillimeters, options.MaximumTrianglePairsPerCandidate);
            if (intersection.State == "Intersect" || intersection.State == "Clearance")
            {
                state = ProposalValidation.Invalid;
                candidate.RejectionReasons.Add((intersection.State == "Intersect" ? "Новое пересечение: " : "Нарушение зазора: ") + neighbor.StableKey +
                    (double.IsPositiveInfinity(intersection.MinimumDistanceMillimeters) ? "" : "; расстояние " + intersection.MinimumDistanceMillimeters.ToString("0.###") + " мм."));
                candidate.ConstraintChecks.Add(Check("neighbor-" + neighbor.StableKey, "Failed", candidate.RejectionReasons.Last(), "MeshIntersection"));
            }
            else if (intersection.State == "Incomplete")
            {
                if (state != ProposalValidation.Invalid) state = ProposalValidation.NeedsData;
                candidate.ConstraintChecks.Add(Check("neighbor-" + neighbor.StableKey, "NeedsData", intersection.Details, "MeshIntersection"));
            }
        }
        if (state == ProposalValidation.Invalid) { candidate.GeometryValidation = state; candidate.EligibleForExecutionHandoff = false; return; }

        candidate.ConstraintChecks.Add(Check("all-neighbors", state == ProposalValidation.NeedsData ? "NeedsData" : "Passed",
            "Проверены все элементы, чьи габариты попали в область поиска.", "SpatialGeometryIndex+MeshIntersection"));
        candidate.ConstraintChecks.Add(Check("connector-topology", target.ConnectorTopologyVerified == true ? "Passed" : "NeedsData",
            target.ConnectorTopologyVerified == true ? "Топология подтверждена." : "Read-only Revit sidecar/подтверждённая топология отсутствует.", "AnalysisGeometrySnapshot"));
        candidate.ConstraintChecks.Add(Check("endpoints", target.EndpointsAllowTranslation == true ? "Passed" : "NeedsData",
            target.EndpointsAllowTranslation == true ? "Перенос endpoints разрешён." : "Разрешение endpoints не подтверждено.", "AnalysisGeometrySnapshot"));
        candidate.ConstraintChecks.Add(Check("axis-source", target.AxisSource == "RevitSidecar" ? "Passed" : "NeedsData",
            "Источник оси: " + target.AxisSource, "RevitTopologySidecar"));
        candidate.ConstraintChecks.Add(Check("source-revision", target.RevisionVerified ? "Passed" : "NeedsData",
            target.RevisionVerified ? "RVT SHA-256 и время экспорта совпадают со снимком." : "RVT hash/время экспорта не подтверждены.", "RevitTopologySidecar"));
        candidate.ConstraintChecks.Add(Check("coverage", geometry.CoverageComplete ? "Passed" : "NeedsData",
            geometry.CoverageComplete ? "Покрытие сборки подтверждено." : "Покрытие сборки неполное.", "AnalysisGeometrySnapshot"));
        candidate.ConstraintChecks.Add(Check("group-compatibility", groupRequiresCheck ? "NeedsData" : "Passed",
            groupRequiresCheck ? "Совместимость с другими кандидатами группы проверяется отдельным этапом E2.4." : "Одиночная проблема.", "GroupValidator"));
        if (state != ProposalValidation.NeedsData && (target.ConnectorTopologyVerified != true || target.EndpointsAllowTranslation != true || target.AxisSource != "RevitSidecar"))
            state = ProposalValidation.Approximate;
        if (state == ProposalValidation.Approximate && target.ConnectorTopologyVerified != true) required.Add("Профильная проверка соединений");
        required.AddRange((requiredChecks ?? Enumerable.Empty<string>()).Where(item => !string.IsNullOrWhiteSpace(item)));
        candidate.RequiredDisciplineChecks = required.Distinct(StringComparer.Ordinal).ToList();
        if (state != ProposalValidation.NeedsData &&
            (candidate.ConstraintChecks.Any(check => check.State == "NeedsData") || candidate.RequiredDisciplineChecks.Count > 0))
            state = ProposalValidation.Approximate;
        if (target.ConnectorTopologyVerified == true && target.EndpointsAllowTranslation == true)
        {
            candidate.CostComponents["normalized_translation"] = Length(candidate.Translation) / options.MaximumTranslationMillimeters;
            candidate.CostComponents["changed_elements"] = 1;
        }
        if (state == ProposalValidation.VerifiedWithinSnapshot)
        {
            candidate.EngineeringRisk = "EvaluatedWithinSnapshot";
            candidate.Cost = candidate.CostComponents.Values.Sum();
        }
        candidate.GeometryValidation = state;
        candidate.EligibleForExecutionHandoff = false;
    }

    private static List<double> Offsets(GeometryBoundingBox target, List<AnalysisGeometryElement> neighbors, Direction direction,
        MoveSearchOptions options)
    {
        var boundaries = new HashSet<double>();
        foreach (var neighbor in neighbors)
        {
            if (!target.Intersects(neighbor.Bounds, options.ClearanceMillimeters)) continue;
            var distance = direction.Axis == 0
                ? direction.Sign > 0 ? neighbor.Bounds.Max.X - target.Min.X + options.ClearanceMillimeters : target.Max.X - neighbor.Bounds.Min.X + options.ClearanceMillimeters
                : direction.Axis == 1
                    ? direction.Sign > 0 ? neighbor.Bounds.Max.Y - target.Min.Y + options.ClearanceMillimeters : target.Max.Y - neighbor.Bounds.Min.Y + options.ClearanceMillimeters
                    : direction.Sign > 0 ? neighbor.Bounds.Max.Z - target.Min.Z + options.ClearanceMillimeters : target.Max.Z - neighbor.Bounds.Min.Z + options.ClearanceMillimeters;
            if (distance > 0 && distance <= options.MaximumTranslationMillimeters) boundaries.Add(Round(distance));
        }
        var prioritized = boundaries.OrderBy(value => value).ToList();
        foreach (var boundary in boundaries.OrderBy(value => value))
            foreach (var step in options.SearchGridMillimeters)
                if (boundary + step <= options.MaximumTranslationMillimeters) prioritized.Add(Round(boundary + step));
        foreach (var step in options.SearchGridMillimeters)
            for (var distance = step; distance <= options.MaximumTranslationMillimeters; distance += step)
                prioritized.Add(Round(distance));
        return prioritized.Where(value => value > 0 && value <= options.MaximumTranslationMillimeters).Distinct()
            .Take(options.MaximumCandidatesPerDirection).ToList();
    }

    private static List<Direction> Directions(int axis, bool vertical)
    {
        var result = new List<Direction>();
        for (var other = 0; other < 3; other++)
        {
            if (other == axis || other == 2 && !vertical) continue;
            result.Add(new Direction { Axis = other, Sign = -1 });
            result.Add(new Direction { Axis = other, Sign = 1 });
        }
        return result;
    }

    private static int AxisIndex(AnalysisGeometryElement element)
    {
        var x = element.SegmentEnd.X - element.SegmentStart.X;
        var y = element.SegmentEnd.Y - element.SegmentStart.Y;
        var z = element.SegmentEnd.Z - element.SegmentStart.Z;
        var length = Math.Sqrt(x * x + y * y + z * z);
        if (length <= 0) return -1;
        if (Math.Abs(y) / length < 1e-6 && Math.Abs(z) / length < 1e-6) return 0;
        if (Math.Abs(x) / length < 1e-6 && Math.Abs(z) / length < 1e-6) return 1;
        if (Math.Abs(x) / length < 1e-6 && Math.Abs(y) / length < 1e-6) return 2;
        return -1;
    }

    private static CandidateConstraintCheck Check(string id, string state, string details, string source) =>
        new CandidateConstraintCheck { CheckId = id, State = state, Details = details, Source = source };

    private static ClashPointMillimeters Translate(ClashPointMillimeters point, ClashVectorMillimeters value) =>
        new ClashPointMillimeters { X = point.X + value.X, Y = point.Y + value.Y, Z = point.Z + value.Z };

    private static double Length(ClashVectorMillimeters value) => value == null ? double.PositiveInfinity :
        Math.Sqrt(value.X * value.X + value.Y * value.Y + value.Z * value.Z);

    private static double Round(double value) => Math.Round(value, 6, MidpointRounding.AwayFromZero);

    private static void Validate(MoveSearchOptions options)
    {
        if (options.MaximumTranslationMillimeters <= 0 || options.ClearanceMillimeters < 0 || options.MaximumCandidatesPerDirection < 1 ||
            options.MaximumTrianglePairsPerCandidate < 1 || options.SearchGridMillimeters == null ||
            options.SearchGridMillimeters.Any(value => value <= 0 || double.IsNaN(value) || double.IsInfinity(value)))
            throw new InvalidOperationException("Некорректные ограничения Move: проверьте зазор, сетку, лимиты и максимальное смещение.");
    }

    private sealed class TargetSide
    {
        public ClashElementAnalysis Element { get; set; }
        public PriorityDecision Priority { get; set; }
    }

    private sealed class Direction
    {
        public int Axis { get; set; }
        public int Sign { get; set; }
        public double X => Axis == 0 ? Sign : 0;
        public double Y => Axis == 1 ? Sign : 0;
        public double Z => Axis == 2 ? Sign : 0;
    }
}
