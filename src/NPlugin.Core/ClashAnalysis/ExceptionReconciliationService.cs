using System;
using System.Collections.Generic;
using System.Linq;

namespace NPlugin.Core.ClashAnalysis;

public sealed class ExceptionReconciliationService
{
    public List<ExceptionReconciliationRecord> Reconcile(ClashAnalysisSnapshot current, ClashAnalysisSnapshot previous)
    {
        if (current == null) throw new ArgumentNullException(nameof(current));
        var output = new List<ExceptionReconciliationRecord>();
        if (previous == null || current.Manifest.AnalysisRunId == previous.Manifest.AnalysisRunId) return output;
        var currentResults = current.Results.ToDictionary(item => item.ResultId, StringComparer.Ordinal);
        var currentSources = current.Results.Select(item => item.Record.Source).ToList();
        foreach (var old in previous.Results.Where(ClashAnalysisReportWriter.IsAuthorizedException))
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
            record.State = currentResult.Review.State == ReviewState.Pending ?
                record.TestOrToleranceChanged ? "MatchedChangedReviewRequired" : "MatchedReviewRequired" : "MatchedExistingReviewPreserved";
            record.Reason = "Совпадение по " + match.Method + ". Предыдущий Approved сохранён в audit и не наследуется автоматически.";
            if (currentResult.Review.State == ReviewState.Pending)
            {
                currentResult.Review.Resolution = ResolutionState.RecheckRequired;
                currentResult.Record.DataWarnings.Add("Предыдущее исключение " + previous.Manifest.AnalysisRunId + "/" + old.ResultId +
                    " сопоставлено по " + match.Method + "; требуется новое подтверждение. Текущий NativeStatus=" + currentResult.NativeStatusAfter + ".");
            }
            output.Add(record);
        }
        if (output.Count > 0)
            current.Warnings.Add("Reconciliation " + previous.Manifest.AnalysisRunId + ": совпадений=" + output.Count(item => item.CurrentResultId != "") +
                ", не найдено=" + output.Count(item => item.State == "NotFound") + ", неоднозначно=" + output.Count(item => item.State == "Ambiguous") +
                ". Исключения не наследуются автоматически.");
        return output;
    }

    private static ExceptionReconciliationRecord Base(ClashAnalysisSnapshot current, ClashAnalysisSnapshot previous, AnalyticalResult old) => new ExceptionReconciliationRecord
    {
        ProjectId = current.Manifest.ProjectId,
        PreviousSourceRunId = previous.Manifest.SourceRunId,
        PreviousAnalysisRunId = previous.Manifest.AnalysisRunId,
        CurrentSourceRunId = current.Manifest.SourceRunId,
        CurrentAnalysisRunId = current.Manifest.AnalysisRunId,
        PreviousResultId = old.ResultId,
        PreviousClassification = old.EffectiveClassification.ToString(),
        PreviousReasonCode = old.Review.ReasonCode,
        PreviousEvidenceReference = old.Review.EvidenceReference,
        PreviousAuthor = old.Review.Author,
        PreviousDecisionAtUtc = old.Review.AtUtc,
        PreviousPolicyVersion = previous.Manifest.PriorityPolicyId + ":v" + previous.Manifest.PriorityPolicyVersion,
        PreviousNativeStatus = old.NativeStatusAfter,
        AutomaticApprovalInherited = false,
    };
}
