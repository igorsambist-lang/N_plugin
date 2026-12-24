using System;
using System.Collections.Generic;
using System.Linq;

namespace NPlugin.Core.ClashAnalysis;

public static class ClashPublicationPlanner
{
    public static PublicationPreview CreatePreview(ClashAnalysisSnapshot snapshot, IEnumerable<string> fixedResultIds,
        string workingNwfPath, string workingNwfSha256)
    {
        if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
        var manifest = snapshot.Manifest;
        if (!manifest.PublicationAllowed || manifest.IsIncomplete || manifest.State == ClashAnalysisState.Stale)
            throw new InvalidOperationException("Публикация разрешена только для полного актуального анализа.");
        if (string.IsNullOrWhiteSpace(workingNwfPath) || string.IsNullOrWhiteSpace(workingNwfSha256))
            throw new InvalidOperationException("Публикация требует проверенного рабочего NWF и его SHA-256.");
        var ids = (fixedResultIds ?? Enumerable.Empty<string>()).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToList();
        if (ids.Count == 0) throw new InvalidOperationException("Выберите фиксированный список ResultId для публикации.");
        var preview = new PublicationPreview
        {
            ProjectId = manifest.ProjectId,
            SourceRunId = manifest.SourceRunId,
            AnalysisRunId = manifest.AnalysisRunId,
            WorkingNwfPath = workingNwfPath,
            WorkingNwfSha256 = workingNwfSha256,
            SourceSnapshotSha256 = manifest.SourceSnapshotSha256,
        };
        foreach (var id in ids)
        {
            var result = snapshot.Results.SingleOrDefault(item => item.ResultId == id);
            if (result == null) throw new InvalidOperationException("ResultId отсутствует в снимке: " + id);
            var error = EligibilityError(result);
            if (error != null) throw new InvalidOperationException(error);
            if (result.Review.SynchronizationState == "Synchronized" && result.NativeStatusAfter == Coordination.NativeClashStatus.Approved)
            {
                preview.Warnings.Add("Уже синхронизировано: " + id);
                continue;
            }
            var responseId = "analysis:" + manifest.AnalysisRunId + ":" + id + ":" + result.Review.LastActionId;
            preview.ExpectedRevisions[id] = result.Revision;
            preview.Items.Add(new PublicationPreviewItem
            {
                ResultId = id,
                TestId = result.Record.Source.TestId,
                ResultGuid = result.Record.Source.NativeGuid,
                StatusBefore = result.NativeStatusAfter,
                ResponseId = responseId,
                Author = result.Review.Author,
                Comment = "NPlugin.AnalysisRunId=" + manifest.AnalysisRunId +
                          "\nNPlugin.SourceRunId=" + manifest.SourceRunId +
                          "\nNPlugin.Classification=" + result.EffectiveClassification +
                          "\nNPlugin.ReasonCode=" + result.Review.ReasonCode +
                          "\nNPlugin.Evidence=" + result.Review.EvidenceReference +
                          "\nNPlugin.Scope=" + result.Review.Scope +
                          "\nNPlugin.PolicyVersion=" + manifest.PriorityPolicyId + ":v" + manifest.PriorityPolicyVersion +
                          "\n" + result.Review.Comment,
            });
        }
        return preview;
    }

    public static string EligibilityError(AnalyticalResult result)
    {
        if (result == null) return "Пустой результат не публикуется.";
        var id = result.ResultId;
        if (result.IsStale || result.Review.State == ReviewState.Stale || result.Review.State == ReviewState.Conflict)
            return "Устаревший или конфликтный результат не публикуется: " + id;
        if (result.Review.Resolution != ResolutionState.AuthorizedException || result.Review.State != ReviewState.Confirmed)
            return "Результат не является подтверждённым исключением: " + id;
        if (result.EffectiveClassification != ClashClassification.SuspectedFalsePositive && result.EffectiveClassification != ClashClassification.IntentionalAllowed)
            return "Класс результата не допускает Approved: " + id;
        if (new[] { result.Review.ReasonCode, result.Review.Comment, result.Review.EvidenceReference, result.Review.Author, result.Review.Scope }.Any(string.IsNullOrWhiteSpace) || !result.Review.AtUtc.HasValue)
            return "Не заполнены причина, доказательства, автор, время или область: " + id;
        if (string.IsNullOrWhiteSpace(result.Record.Source.NativeGuid)) return "Для записи требуется NativeGuid: " + id;
        return null;
    }
}
