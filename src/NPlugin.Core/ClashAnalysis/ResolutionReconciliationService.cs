using System;
using System.Collections.Generic;
using System.Linq;

namespace NPlugin.Core.ClashAnalysis;

public sealed class ResolutionReconciliationService
{
    public List<ResolutionReconciliationRecord> Reconcile(ClashAnalysisSnapshot current, ClashAnalysisSnapshot previous)
    {
        if (current == null) throw new ArgumentNullException(nameof(current));
        var output = new List<ResolutionReconciliationRecord>();
        if (previous == null || current.Manifest.AnalysisRunId == previous.Manifest.AnalysisRunId) return output;
        var currentResults = current.Results.ToDictionary(item => item.ResultId, StringComparer.Ordinal);
        var currentSources = current.Results.Select(item => item.Record.Source).ToList();
        foreach (var old in previous.Results.Where(item =>
            (item.Review.Resolution == ResolutionState.ActionPlanned || item.Review.Resolution == ResolutionState.ActionIssued) &&
            (item.Review.State == ReviewState.Confirmed || item.Review.State == ReviewState.Edited)))
        {
            var match = ClashIdentityMatcher.Match(old.Record.Source, currentSources);
            var record = Base(current, previous, old);
            record.MatchMethod = match.Method;
            record.Reason = match.Reason;
            if (match.Current == null)
            {
                record.State = match.IsAmbiguous ? "Ambiguous" : "NotFound";
                output.Add(record);
                continue;
            }
            if (!currentResults.TryGetValue(match.Current.ResultId, out var currentResult))
            {
                record.State = "NotFound";
                record.Reason = "Сопоставленный ResultId отсутствует в текущем snapshot.";
                output.Add(record);
                continue;
            }
            record.CurrentResultId = currentResult.ResultId;
            record.CurrentNativeStatus = currentResult.NativeStatusAfter;
            record.TestOrToleranceChanged = old.Record.Source.Kind != currentResult.Record.Source.Kind ||
                Math.Abs(old.Record.ToleranceMillimeters - currentResult.Record.ToleranceMillimeters) > 1e-6;
            record.NativeResolvedConfirmed = currentResult.NativeStatusAfter == Coordination.NativeClashStatus.Resolved &&
                currentResult.Record.Source.Status == Coordination.NativeClashStatus.Resolved;
            if (currentResult.Review.State != ReviewState.Pending)
            {
                record.State = "MatchedExistingReviewPreserved";
                record.Reason = "Нативный статус и совпадение зафиксированы; существующее решение не изменено.";
                output.Add(record);
                continue;
            }
            if (!record.NativeResolvedConfirmed || record.TestOrToleranceChanged)
            {
                record.State = record.NativeResolvedConfirmed ? "ResolvedChangedNeedsReview" : "NotResolved";
                record.Reason = record.TestOrToleranceChanged ? "Тест/допуск изменились; VerifiedResolved запрещён." : "Текущий нативный статус не является Resolved.";
                if (record.NativeResolvedConfirmed) currentResult.Review.Resolution = ResolutionState.RecheckRequired;
                output.Add(record);
                continue;
            }
            record.State = "VerifiedResolved";
            record.Reason = "Однозначное совпадение + подтверждённый текущий NativeStatus=Resolved + согласованный прошлый план.";
            currentResult.Review.State = ReviewState.Confirmed;
            currentResult.Review.Classification = old.EffectiveClassification;
            currentResult.Review.Severity = old.EffectiveSeverity;
            currentResult.Review.Resolution = ResolutionState.VerifiedResolved;
            currentResult.Review.SelectedCandidateId = currentResult.Candidates.Any(item => item.CandidateId == old.Review.SelectedCandidateId)
                ? old.Review.SelectedCandidateId : "";
            currentResult.Review.ReasonCode = "NATIVE_RESOLVED_MATCHED";
            currentResult.Review.Comment = old.Review.Comment + "\nПодтверждено повторным тестом " + current.Manifest.SourceRunId +
                "; прежний AnalysisRunId=" + previous.Manifest.AnalysisRunId + "; CandidateId=" + old.Review.SelectedCandidateId + ".";
            currentResult.Review.EvidenceReference = old.Review.EvidenceReference;
            currentResult.Review.Author = old.Review.Author;
            currentResult.Review.AtUtc = old.Review.AtUtc;
            currentResult.Review.SynchronizationState = "NotRequired";
            currentResult.Record.DataWarnings.Add("VerifiedResolved по нативному Resolved и прошлому согласованию " + previous.Manifest.AnalysisRunId +
                "; физическое исполнение этим событием не выполняется.");
            output.Add(record);
        }
        if (output.Count > 0)
            current.Warnings.Add("Resolution reconciliation " + previous.Manifest.AnalysisRunId + ": VerifiedResolved=" +
                output.Count(item => item.State == "VerifiedResolved") + ", NotResolved=" + output.Count(item => item.State == "NotResolved") +
                ", NotFound=" + output.Count(item => item.State == "NotFound") + ", Ambiguous=" + output.Count(item => item.State == "Ambiguous") + ".");
        return output;
    }

    private static ResolutionReconciliationRecord Base(ClashAnalysisSnapshot current, ClashAnalysisSnapshot previous, AnalyticalResult old) => new ResolutionReconciliationRecord
    {
        ProjectId = current.Manifest.ProjectId,
        PreviousSourceRunId = previous.Manifest.SourceRunId,
        PreviousAnalysisRunId = previous.Manifest.AnalysisRunId,
        CurrentSourceRunId = current.Manifest.SourceRunId,
        CurrentAnalysisRunId = current.Manifest.AnalysisRunId,
        PreviousResultId = old.ResultId,
        PreviousResolution = old.Review.Resolution,
        PreviousCandidateId = old.Review.SelectedCandidateId,
        PreviousAuthor = old.Review.Author,
        PreviousDecisionAtUtc = old.Review.AtUtc,
        PreviousNativeStatus = old.NativeStatusAfter,
    };
}
