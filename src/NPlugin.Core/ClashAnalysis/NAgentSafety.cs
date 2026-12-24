using System;
using System.Collections.Generic;
using System.Linq;

namespace NPlugin.Core.ClashAnalysis;

public sealed class AgentActionRequest
{
    public string ActionId { get; set; } = Guid.NewGuid().ToString("N");
    public string AgentId { get; set; } = "NAgent";
    public string Action { get; set; } = "RequestReview";
    public string ProjectId { get; set; } = "";
    public string AnalysisRunId { get; set; } = "";
    public List<string> ResultIds { get; set; } = new List<string>();
    public ClashClassification? SuggestedClassification { get; set; }
    public string CandidateId { get; set; } = "";
    public string Explanation { get; set; } = "";
}

public sealed class AgentAuthorizationDecision
{
    public bool Allowed { get; set; }
    public bool RequiresHuman { get; set; } = true;
    public string Reason { get; set; } = "";
}

public sealed class NAgentActionAuthorizer
{
    public AgentAuthorizationDecision Authorize(ClashAnalysisSnapshot snapshot, AgentActionRequest request)
    {
        if (snapshot == null || request == null) return Deny("Пустой снимок или запрос.");
        if (!ClashAnalysisFeature.IsEnabled) return Deny("Модуль отключён feature flag.");
        if (string.IsNullOrWhiteSpace(request.AgentId) || string.IsNullOrWhiteSpace(request.ActionId) || string.IsNullOrWhiteSpace(request.Explanation))
            return Deny("AgentId, ActionId и объяснение обязательны.");
        if (request.ProjectId != snapshot.Manifest.ProjectId || request.AnalysisRunId != snapshot.Manifest.AnalysisRunId)
            return Deny("ProjectId/AnalysisRunId не совпадают со снимком.");
        if (snapshot.Manifest.State == ClashAnalysisState.Stale || request.ResultIds == null || request.ResultIds.Count == 0)
            return Deny("Снимок устарел или список ResultId пуст.");
        var results = request.ResultIds.Select(id => snapshot.Results.SingleOrDefault(item => item.ResultId == id && !item.IsStale)).ToList();
        if (results.Any(item => item == null) || results.Count != request.ResultIds.Distinct(StringComparer.Ordinal).Count())
            return Deny("ResultId отсутствует, устарел или повторяется.");
        if (request.Action == "Publish" || request.Action == "Approved" || request.Action == "AuthorizeException" ||
            request.Action == "ApproveCandidate" || request.Action == "ApproveGroup" || request.Action == "ModifyHardLock")
            return Deny("NAgent не имеет права публиковать, утверждать или изменять HardLock.");
        if (request.Action == "SuggestClassification")
        {
            if (!request.SuggestedClassification.HasValue) return Deny("Нет предлагаемого класса.");
            if (request.SuggestedClassification == ClashClassification.SuspectedFalsePositive || request.SuggestedClassification == ClashClassification.IntentionalAllowed)
                return Allow("Предложение класса сохранено для человека; исключение не авторизовано.");
            return Allow("Предложение класса сохранено для человека.");
        }
        if (request.Action == "SuggestCandidate")
        {
            var candidates = results.SelectMany(item => item.Candidates).Where(item => item.CandidateId == request.CandidateId).Take(2).ToList();
            if (candidates.Count != 1) return Deny("CandidateId отсутствует или неоднозначен в фиксированных результатах.");
            var candidate = candidates[0];
            if (candidate.GeometryValidation == ProposalValidation.Invalid || candidate.GeometryValidation == ProposalValidation.NotEvaluated)
                return Deny("Невалидный/непроверенный кандидат не предлагается.");
            if (candidate.EligibleForExecutionHandoff) return Deny("NAgent не инициирует execution handoff.");
            return Allow("Кандидат сохранён как предложение для человека; координаты не принимаются из текста.");
        }
        if (request.Action == "RequestReview") return Allow("Случай добавлен в очередь ручной проверки.");
        return Deny("Неразрешённое действие NAgent: " + request.Action);
    }

    private static AgentAuthorizationDecision Allow(string reason) => new AgentAuthorizationDecision { Allowed = true, RequiresHuman = true, Reason = reason };
    private static AgentAuthorizationDecision Deny(string reason) => new AgentAuthorizationDecision { Allowed = false, RequiresHuman = true, Reason = reason };
}
