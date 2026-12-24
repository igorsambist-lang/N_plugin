using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NPlugin.Core.Coordination;

namespace NPlugin.Core.ClashAnalysis;

public sealed class GroupCompatibilityPlanner
{
    private const int MaximumCombinations = 10000;

    public GroupCompatibilityPlan Find(AnalyticalGroup group, ClashAnalysisSnapshot snapshot, AnalysisGeometrySnapshot geometry,
        CancellationToken cancellationToken)
    {
        if (group == null || snapshot == null || geometry == null) throw new ArgumentNullException(nameof(group));
        var results = group.ResultIds.Select(id => snapshot.Results.Single(item => item.ResultId == id)).ToList();
        var plan = new GroupCompatibilityPlan { GroupId = group.GroupId, SourceSnapshotSha256 = snapshot.Manifest.SourceSnapshotSha256 };
        if (group.RequiresManualSplit)
        {
            plan.State = "NoCompatibleCombination";
            plan.Warnings.Add("Группа превышает лимит и требует ручного разбиения.");
            return plan;
        }
        var choices = results.Select(result =>
        {
            var candidates = result.Candidates.Where(Valid).ToList();
            if (!string.IsNullOrWhiteSpace(result.Review.SelectedCandidateId) && result.Review.Resolution == ResolutionState.ActionPlanned)
                candidates = candidates.Where(candidate => candidate.CandidateId == result.Review.SelectedCandidateId).ToList();
            return new Choice(result, candidates);
        }).OrderBy(item => item.Candidates.Count).ThenBy(item => item.Result.ResultId, StringComparer.Ordinal).ToList();
        if (choices.Any(choice => choice.Candidates.Count == 0))
        {
            plan.State = "NoCompatibleCombination";
            plan.Warnings.Add("Не каждый результат имеет допустимый кандидат; группа не считается решённой.");
            return plan;
        }
        var selected = new List<SelectedCandidate>();
        var found = Search(choices, 0, selected, geometry, plan, snapshot, cancellationToken);
        plan.State = found ? "Compatible" : "NoCompatibleCombination";
        plan.SearchExhausted = !plan.TimedOut;
        if (found)
        {
            plan.Selections = selected.Select(item => new GroupCandidateSelection
            {
                ResultId = item.Choice.Result.ResultId,
                CandidateId = item.Candidate.CandidateId,
                TargetKey = TargetKey(item.Candidate.Target),
            }).OrderBy(item => item.ResultId, StringComparer.Ordinal).ToList();
            var idBytes = Convert.FromBase64String(ClashAnalysisHash.Text(plan.GroupId + "|" + plan.SourceSnapshotSha256 + "|" + string.Join("|", plan.Selections.Select(item => item.ResultId + ":" + item.CandidateId))));
            plan.PlanId = "GPLAN-" + BitConverter.ToString(idBytes, 0, 12).Replace("-", "").ToLowerInvariant();
        }
        return plan;
    }

    private static bool Search(List<Choice> choices, int index, List<SelectedCandidate> selected, AnalysisGeometrySnapshot geometry,
        GroupCompatibilityPlan plan, ClashAnalysisSnapshot snapshot, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (index == choices.Count) return true;
        foreach (var candidate in choices[index].Candidates)
        {
            if (plan.CombinationsEvaluated >= MaximumCombinations)
            {
                plan.TimedOut = true;
                plan.Warnings.Add("Достигнут лимит 10000 комбинаций; полный охват не подтверждён.");
                return false;
            }
            plan.CombinationsEvaluated++;
            if (!Compatible(candidate, selected, geometry, plan, snapshot)) continue;
            selected.Add(new SelectedCandidate(choices[index], candidate));
            if (Search(choices, index + 1, selected, geometry, plan, snapshot, cancellationToken)) return true;
            selected.RemoveAt(selected.Count - 1);
        }
        return false;
    }

    private static bool Compatible(SolutionCandidate candidate, List<SelectedCandidate> selected, AnalysisGeometrySnapshot geometry,
        GroupCompatibilityPlan plan, ClashAnalysisSnapshot snapshot)
    {
        var target = TargetKey(candidate.Target);
        var sameTarget = selected.Where(item => TargetKey(item.Candidate.Target) == target).ToList();
        if (sameTarget.Any(item => !SameChange(item.Candidate, candidate)))
        {
            plan.Conflicts.Add("Один элемент получил противоречивые изменения: " + target);
            return false;
        }
        var meshes = CandidateMeshFactory.Meshes(candidate, geometry);
        if (meshes.Count == 0)
        {
            plan.Warnings.Add("Mesh кандидата недоступен: " + candidate.CandidateId);
            return false;
        }
        foreach (var existing in selected)
        {
            if (TargetKey(existing.Candidate.Target) == target) continue;
            var otherMeshes = CandidateMeshFactory.Meshes(existing.Candidate, geometry);
            foreach (var left in meshes)
                foreach (var right in otherMeshes)
                {
                    if (!GeometryBoundingBox.FromPoints(left.Vertices).Intersects(GeometryBoundingBox.FromPoints(right.Vertices),
                            snapshot.Results.Select(item => item.Record.ToleranceMillimeters).DefaultIfEmpty(0).Max())) continue;
                    var result = new TriangleMeshIndex(right).Check(left, new ClashVectorMillimeters(), 0, 250000);
                    if (result.State != "Clear")
                    {
                        plan.Conflicts.Add("Виртуальные кандидаты конфликтуют: " + candidate.CandidateId + " / " + existing.Candidate.CandidateId);
                        return false;
                    }
                }
        }
        return true;
    }

    private static bool Valid(SolutionCandidate candidate) => candidate.GeometryValidation == ProposalValidation.Approximate ||
        candidate.GeometryValidation == ProposalValidation.VerifiedWithinSnapshot;

    private static bool SameChange(SolutionCandidate left, SolutionCandidate right)
    {
        return left.Kind == right.Kind && Json.SerializeCompact(left.Translation) == Json.SerializeCompact(right.Translation) &&
               Json.SerializeCompact(left.ProposedCenterline) == Json.SerializeCompact(right.ProposedCenterline);
    }

    private static string TargetKey(ClashElementIdentity identity) => identity == null ? "" :
        identity.ModelId + "|" + identity.LinkInstanceId + "|" + identity.UniqueId + "|" + identity.InstancePath + "|" + identity.StableItemGuid;

    private sealed class Choice
    {
        public Choice(AnalyticalResult result, List<SolutionCandidate> candidates) { Result = result; Candidates = candidates; }
        public AnalyticalResult Result { get; }
        public List<SolutionCandidate> Candidates { get; }
    }

    private sealed class SelectedCandidate
    {
        public SelectedCandidate(Choice choice, SolutionCandidate candidate) { Choice = choice; Candidate = candidate; }
        public Choice Choice { get; }
        public SolutionCandidate Candidate { get; }
    }
}
