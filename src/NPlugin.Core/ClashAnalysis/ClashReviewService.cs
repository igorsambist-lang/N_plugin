using System;
using System.Collections.Generic;
using System.Linq;

namespace NPlugin.Core.ClashAnalysis;

public sealed class ClashReviewService : IReviewService
{
    private readonly ClashAnalysisStore _store;

    public ClashReviewService(ClashAnalysisStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    public ClashAnalysisSnapshot Apply(string projectId, string sourceRunId, string analysisRunId, ReviewAction action)
    {
        if (action == null) throw new ArgumentNullException(nameof(action));
        action.ProjectId = projectId;
        action.SourceRunId = sourceRunId;
        action.AnalysisRunId = analysisRunId;
        if (string.IsNullOrWhiteSpace(action.Scope)) action.Scope = "Result";
        return _store.Apply(action, snapshot => Apply(snapshot, action));
    }

    internal static void Apply(ClashAnalysisSnapshot snapshot, ReviewAction action)
    {
        if (snapshot.Manifest.State == ClashAnalysisState.Stale || snapshot.Results.Where(item => action.ResultIds.Contains(item.ResultId)).Any(item => item.IsStale))
            throw new InvalidOperationException("Снимок устарел. Создайте новый AnalysisRunId для актуального RunId.");
        if (action.Kind == "ApproveGroup")
        {
            ApproveGroup(snapshot, action);
            return;
        }
        if (action.Kind == "SplitGroup")
        {
            SplitGroup(snapshot, action);
            return;
        }
        if (action.Kind == "MergeGroups")
        {
            MergeGroups(snapshot, action);
            return;
        }
        foreach (var id in action.ResultIds)
        {
            var result = snapshot.Results.Single(item => item.ResultId == id);
            var wasSynchronizedException = result.Review.Resolution == ResolutionState.AuthorizedException &&
                result.Review.SynchronizationState == "Synchronized" && result.NativeStatusAfter == Coordination.NativeClashStatus.Approved;
            switch (action.Kind)
            {
                case "ConfirmClassification":
                    Require(action.Classification.HasValue, "Укажите подтверждаемый класс.");
                    SetMetadata(result, action);
                    result.Review.Classification = action.Classification;
                    result.Review.Severity = action.Severity ?? result.Review.Severity ?? result.Assessment.Severity;
                    result.Review.State = action.Classification == result.Assessment.Classification ? ReviewState.Confirmed : ReviewState.Edited;
                    result.Review.Resolution = ResolutionState.Open;
                    result.Review.SynchronizationState = "NotRequired";
                    break;
                case "ConfirmReal":
                    SetMetadata(result, action);
                    result.Review.Classification = ClashClassification.ActionableReal;
                    result.Review.Severity = action.Severity ?? result.Review.Severity ?? result.Assessment.Severity;
                    result.Review.State = ReviewState.Confirmed;
                    result.Review.Resolution = ResolutionState.Open;
                    result.Review.SynchronizationState = "NotRequired";
                    break;
                case "AuthorizeException":
                    AuthorizeException(snapshot, result, action);
                    break;
                case "Defer":
                    SetMetadata(result, action);
                    result.Review.State = ReviewState.Deferred;
                    result.Review.Resolution = ResolutionState.Open;
                    break;
                case "RejectCandidate":
                    Require(!string.IsNullOrWhiteSpace(action.CandidateId), "Укажите отклоняемый CandidateId.");
                    Require(result.Candidates.Any(item => item.CandidateId == action.CandidateId), "CandidateId не принадлежит результату.");
                    Require(!string.IsNullOrWhiteSpace(action.ReasonCode) && !string.IsNullOrWhiteSpace(action.Comment), "Отклонение кандидата требует код причины и комментарий.");
                    SetMetadata(result, action);
                    result.Review.State = ReviewState.Rejected;
                    result.Review.SelectedCandidateId = action.CandidateId;
                    result.Review.Resolution = ResolutionState.Open;
                    break;
                case "ApproveCandidate":
                    ApproveCandidate(snapshot, result, action);
                    break;
                case "RequestOpening":
                    Require((action.Classification ?? result.EffectiveClassification) == ClashClassification.PlannedOpening, "Запрос отверстия доступен только для PlannedOpening.");
                    SetMetadata(result, action);
                    result.Review.Classification = ClashClassification.PlannedOpening;
                    result.Review.State = ReviewState.Confirmed;
                    result.Review.Resolution = ResolutionState.ActionPlanned;
                    result.Review.SynchronizationState = "NotRequired";
                    var openingCandidate = result.Candidates.FirstOrDefault(item => item.Kind == ClashDisposition.OpeningRequest) ??
                        OpeningRequestFactory.Create(result, snapshot.Manifest.SourceSnapshotSha256);
                    if (!result.Candidates.Contains(openingCandidate)) result.Candidates.Add(openingCandidate);
                    result.Review.SelectedCandidateId = openingCandidate.CandidateId;
                    result.Review.Comment = Append(result.Review.Comment, "Отверстие не создано; требуется согласование " +
                        (string.IsNullOrWhiteSpace(result.Record.Opening.ResponsibleDiscipline) ? "КР/АР" : result.Record.Opening.ResponsibleDiscipline) + ".");
                    break;
                case "Reset":
                    SetMetadata(result, action);
                    result.Review.State = ReviewState.Pending;
                    result.Review.Classification = null;
                    result.Review.Severity = null;
                    result.Review.Resolution = ResolutionState.Open;
                    result.Review.SelectedCandidateId = "";
                    result.Review.SynchronizationState = "NotRequired";
                    break;
                default:
                    throw new InvalidOperationException("Неизвестное действие координатора: " + action.Kind);
            }
            if (wasSynchronizedException && action.Kind != "AuthorizeException")
            {
                result.Review.SynchronizationState = "PendingSync";
                result.Review.Resolution = ResolutionState.RecheckRequired;
                result.Review.Comment = Append(result.Review.Comment, "Ранее записанный Approved требует отдельной проверки/коррекции NWF; автоматический отзыв не выполнялся.");
            }
        }
    }

    private static void AuthorizeException(ClashAnalysisSnapshot snapshot, AnalyticalResult result, ReviewAction action)
    {
        Require(snapshot.Manifest.PublicationAllowed && !snapshot.Manifest.IsIncomplete, "Неполный анализ допускает только чтение и разметку; авторизация исключения запрещена.");
        var classification = action.Classification ?? result.EffectiveClassification;
        Require(classification == ClashClassification.SuspectedFalsePositive || classification == ClashClassification.IntentionalAllowed,
            "Approved допускается только для SuspectedFalsePositive или IntentionalAllowed.");
        Require(!string.IsNullOrWhiteSpace(action.ReasonCode), "Укажите код причины исключения.");
        Require(!string.IsNullOrWhiteSpace(action.Comment), "Укажите инженерное обоснование исключения.");
        Require(!string.IsNullOrWhiteSpace(action.EvidenceReference), "Укажите ссылку на доказательства.");
        Require(!string.IsNullOrWhiteSpace(action.Scope), "Укажите область исключения.");
        SetMetadata(result, action);
        result.Review.Classification = classification;
        result.Review.Severity = action.Severity ?? result.Review.Severity ?? result.Assessment.Severity;
        result.Review.State = ReviewState.Confirmed;
        result.Review.Resolution = ResolutionState.AuthorizedException;
        result.Review.SynchronizationState = "PendingSync";
    }

    private static void SplitGroup(ClashAnalysisSnapshot snapshot, ReviewAction action)
    {
        var groups = snapshot.Groups.Where(group => group.ResultIds.Any(action.ResultIds.Contains)).Distinct().ToList();
        Require(groups.Count == 1, "Разбиение требует одну исходную аналитическую группу.");
        var source = groups[0];
        var selected = source.ResultIds.Where(action.ResultIds.Contains).Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToList();
        Require(selected.Count == action.ResultIds.Count && selected.Count < source.ResultIds.Count, "Разбиение должно выделять непустое подмножество, оставляя остаток.");
        source.ResultIds = source.ResultIds.Where(id => !selected.Contains(id)).ToList();
        source.IsManuallyEdited = true;
        var hash = Convert.FromBase64String(ClashAnalysisHash.Text("split|" + action.ActionId));
        var target = new AnalyticalGroup
        {
            GroupId = "MANUAL-" + BitConverter.ToString(hash, 0, 12).Replace("-", "").ToLowerInvariant(),
            DisplayName = "Ручная группа · " + selected.Count,
            Kind = "Manual",
            ResultIds = selected,
            SourceGroupIds = source.SourceGroupIds.ToList(),
            Reasons = new List<string> { "Создано координатором " + action.Author + "; исходная группировка этапа 1 не изменена." },
            IsManuallyEdited = true,
        };
        snapshot.Groups.Add(target);
        foreach (var result in snapshot.Results.Where(item => selected.Contains(item.ResultId)))
        {
            result.AnalyticalGroupId = target.GroupId;
            SetMetadata(result, action);
        }
        snapshot.GroupPlans.RemoveAll(plan => plan.GroupId == source.GroupId || plan.GroupId == target.GroupId);
    }

    private static void MergeGroups(ClashAnalysisSnapshot snapshot, ReviewAction action)
    {
        var target = snapshot.Groups.SingleOrDefault(group => group.GroupId == action.CandidateId);
        Require(target != null, "Целевая группа не найдена.");
        var sources = snapshot.Groups.Where(group => group.GroupId != target.GroupId && group.ResultIds.Any(action.ResultIds.Contains)).ToList();
        Require(sources.Count > 0, "Нет исходных групп для объединения.");
        Require(sources.SelectMany(group => group.ResultIds).Where(action.ResultIds.Contains).Distinct(StringComparer.Ordinal).Count() == action.ResultIds.Count,
            "Не все ResultId принадлежат исходным группам.");
        foreach (var source in sources)
        {
            source.ResultIds = source.ResultIds.Where(id => !action.ResultIds.Contains(id)).ToList();
            source.IsManuallyEdited = true;
        }
        snapshot.Groups.RemoveAll(group => group.GroupId != target.GroupId && group.ResultIds.Count == 0);
        target.ResultIds = target.ResultIds.Concat(action.ResultIds).Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToList();
        target.IsManuallyEdited = true;
        target.Reasons.Add("Объединено координатором " + action.Author + "; исходные группы этапа 1 сохранены в SourceGroupIds.");
        foreach (var result in snapshot.Results.Where(item => action.ResultIds.Contains(item.ResultId)))
        {
            result.AnalyticalGroupId = target.GroupId;
            SetMetadata(result, action);
        }
        var affected = new HashSet<string>(sources.Select(group => group.GroupId).Append(target.GroupId), StringComparer.Ordinal);
        snapshot.GroupPlans.RemoveAll(plan => affected.Contains(plan.GroupId));
    }

    private static void ApproveGroup(ClashAnalysisSnapshot snapshot, ReviewAction action)
    {
        var plan = snapshot.GroupPlans.SingleOrDefault(item => item.PlanId == action.CandidateId && item.State == "Compatible");
        Require(plan != null, "Совместимый GroupCompatibilityPlan не найден.");
        Require(plan.SourceSnapshotSha256 == snapshot.Manifest.SourceSnapshotSha256, "План группы устарел.");
        Require(plan.Selections.Select(item => item.ResultId).OrderBy(id => id, StringComparer.Ordinal)
            .SequenceEqual(action.ResultIds.OrderBy(id => id, StringComparer.Ordinal)), "Состав плана не совпадает с фиксированным списком ResultId.");
        foreach (var selection in plan.Selections)
        {
            var result = snapshot.Results.Single(item => item.ResultId == selection.ResultId);
            var candidate = result.Candidates.Single(item => item.CandidateId == selection.CandidateId);
            SetMetadata(result, action);
            result.Review.State = ReviewState.Confirmed;
            result.Review.Classification = ClashClassification.ActionableReal;
            result.Review.SelectedCandidateId = candidate.CandidateId;
            result.Review.Resolution = ResolutionState.ActionPlanned;
            result.Review.SynchronizationState = "NotRequired";
            UpdateHandoff(snapshot, candidate);
        }
    }

    private static void ApproveCandidate(ClashAnalysisSnapshot snapshot, AnalyticalResult result, ReviewAction action)
    {
        Require(!string.IsNullOrWhiteSpace(action.CandidateId), "Выберите CandidateId.");
        var candidate = result.Candidates.SingleOrDefault(item => item.CandidateId == action.CandidateId);
        Require(candidate != null, "CandidateId не принадлежит результату.");
        Require(candidate.GeometryValidation != ProposalValidation.Invalid && candidate.GeometryValidation != ProposalValidation.NotEvaluated,
            "Кандидат без геометрической проверки нельзя утвердить как план.");
        Require(candidate.GeometryValidation == ProposalValidation.VerifiedWithinSnapshot || !string.IsNullOrWhiteSpace(action.Comment),
            "Приблизительный кандидат требует явного комментария ручного проектного задания.");
        SetMetadata(result, action);
        result.Review.State = ReviewState.Confirmed;
        result.Review.Classification = ClashClassification.ActionableReal;
        result.Review.SelectedCandidateId = candidate.CandidateId;
        result.Review.Resolution = ResolutionState.ActionPlanned;
        result.Review.SynchronizationState = "NotRequired";
        UpdateHandoff(snapshot, candidate);
    }

    private static void UpdateHandoff(ClashAnalysisSnapshot snapshot, SolutionCandidate candidate)
    {
        candidate.EligibleForExecutionHandoff = candidate.GeometryValidation == ProposalValidation.VerifiedWithinSnapshot &&
            candidate.RequiredDisciplineChecks.Count == 0 && candidate.ConstraintChecks.All(check => check.State == "Passed") &&
            !string.IsNullOrWhiteSpace(candidate.SourceRevisionHash) && candidate.SourceRevisionHash == snapshot.Manifest.SourceSnapshotSha256;
    }

    private static void SetMetadata(AnalyticalResult result, ReviewAction action)
    {
        result.Review.ReasonCode = action.ReasonCode ?? "";
        result.Review.Comment = action.Comment ?? "";
        result.Review.EvidenceReference = action.EvidenceReference ?? "";
        result.Review.Scope = action.Scope;
        result.Review.Author = action.Author;
        result.Review.AtUtc = DateTime.UtcNow;
    }

    private static string Append(string left, string right) => string.IsNullOrWhiteSpace(left) ? right : left + "\n" + right;

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
