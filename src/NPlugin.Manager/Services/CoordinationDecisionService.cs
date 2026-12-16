using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NPlugin.Core;
using NPlugin.Core.Coordination;

namespace NPlugin.Manager.Services;

public sealed class CoordinationDecisionService
{
    private readonly CoordinationDecisionStore _decisions;
    private readonly CoordinationTaskStore _tasks;
    private readonly NavisworksDetector _detector;
    private readonly NavisworksProcessAdapter _adapter;

    public CoordinationDecisionService(CoordinationDecisionStore decisions = null, CoordinationTaskStore tasks = null,
        NavisworksDetector detector = null, NavisworksProcessAdapter adapter = null)
    {
        _decisions = decisions ?? CoordinationDecisionStore.Default;
        _tasks = tasks ?? CoordinationTaskStore.Default;
        _detector = detector ?? new NavisworksDetector();
        _adapter = adapter ?? new NavisworksProcessAdapter();
    }

    public ResponseImportSummary Import(string path)
    {
        var package = EngineerResponseService.LoadPackage(path);
        var summary = new ResponseImportSummary();
        var decisions = new List<CoordinationDecision>();
        var seen = new HashSet<string>(_decisions.Load().Select(decision => decision.ResponseId), StringComparer.Ordinal);
        foreach (var responses in package.Responses.GroupBy(response => response.RunId))
        {
            var (task, source, current) = ResolveRun(package.ProjectId, responses.Key);
            var runPackage = new EngineerResponsePackage
            {
                SchemaVersion = package.SchemaVersion,
                ProjectId = package.ProjectId,
                SourceRevision = package.SourceRevision,
                Responses = responses.ToList(),
            };
            var matches = EngineerResponseService.Import(runPackage, current.Results, seen, sourceManifest: source.Results);
            summary.Matches.AddRange(matches.Matches);
            foreach (var match in matches.Matches.Where(match => match.State == ResponseMatchState.Accepted || match.State == ResponseMatchState.Conflicting))
            {
                var decision = EngineerResponseService.CreateDecision(match);
                decision.TaskId = task.TaskId;
                decision.TargetRunId = current.RunId;
                if (match.State == ResponseMatchState.Conflicting) decision.State = "Disputed";
                decisions.Add(decision);
                seen.Add(decision.ResponseId);
            }
        }
        _decisions.Add(decisions);
        return summary;
    }

    public async Task<CoordinationDecision> ConfirmAsync(string decisionId, string coordinator, CancellationToken cancellationToken)
    {
        var decision = _decisions.Load().FirstOrDefault(item => item.DecisionId == decisionId);
        if (decision == null) throw new FileNotFoundException("Решение не найдено.", decisionId);
        if (decision.Reason == EngineerDecisionReason.WorkCompleted)
            throw new InvalidOperationException("«Отработано» подтверждается повторным сопоставимым тестом Manage. Запустите проверку; при сохранении конфликта верните ответ на доработку.");
        using var work = await HeavyWorkGate.AcquireAsync(cancellationToken);
        var (task, source, current) = ResolveRun(decision.ProjectId, decision.RunId);
        var targetRunId = string.IsNullOrEmpty(decision.TargetRunId) ? source.RunId : decision.TargetRunId;
        if ((!string.IsNullOrEmpty(decision.TaskId) && decision.TaskId != task.TaskId) ||
            current.RunId != targetRunId ||
            current.Results.Count(result => result.TestId == decision.TestId && result.ResultId == decision.ResultId) != 1)
            throw new InvalidDataException("Целевой прогон изменился или результат неоднозначен. Требуется повторное сопоставление ответа.");
        var nwf = current.Artifacts.SingleOrDefault(artifact => artifact.Kind == "NWF")?.Path;
        if (string.IsNullOrWhiteSpace(nwf) || string.IsNullOrWhiteSpace(task.WorkingNwfPath) ||
            !string.Equals(Path.GetFullPath(nwf), Path.GetFullPath(task.WorkingNwfPath), StringComparison.OrdinalIgnoreCase) || !File.Exists(nwf))
            throw new FileNotFoundException("Рабочий NWF не соответствует манифесту целевого прогона.");
        if (_tasks.Load().Any(other => other.TaskId != task.TaskId && !string.IsNullOrWhiteSpace(other.WorkingNwfPath) &&
            string.Equals(Path.GetFullPath(other.WorkingNwfPath), Path.GetFullPath(nwf), StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Рабочий NWF назначен нескольким задачам. Укажите отдельный файл для каждой задачи.");
        var installation = _detector.DetectManage().FirstOrDefault(item => item.Version == task.NavisworksVersion);
        if (installation == null) throw new InvalidOperationException("Нужная версия Manage недоступна.");
        var runId = "RESP-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss");
        var directory = Path.Combine(task.ReportsRoot, task.ProjectId, runId);
        Directory.CreateDirectory(directory);
        var request = new NavisworksAdapterRequest
        {
            RunId = runId,
            ProjectId = task.ProjectId,
            Operation = "ApplyResponses",
            OutputDirectory = directory,
            WorkingNwfPath = nwf,
            PublishedNwdPath = Path.Combine(directory, "Approved.nwd"),
            ExchangeXmlPath = Path.Combine(directory, "Clashes.xml"),
            Responses = new List<NavisworksResponseUpdate>
            {
                new NavisworksResponseUpdate
                {
                    ResponseId = decision.ResponseId,
                    TestId = decision.TestId,
                    ResultGuid = decision.ResultId,
                    Status = decision.ProposedStatus,
                    Comment = decision.Comment + "\nПодтверждено координатором: " + coordinator,
                    Author = coordinator,
                },
            },
        };
        var response = await _adapter.ExecuteAsync(request, installation, cancellationToken);
        var update = response.ResponseUpdates.FirstOrDefault(item => item.ResponseId == decision.ResponseId);
        decision.State = update?.State == "Synchronized" ? "Confirmed" : "Pending";
        decision.SynchronizationState = update?.State ?? "NotSynchronized";
        decision.ReviewedBy = coordinator;
        decision.ReviewedAt = DateTime.UtcNow;
        decision.History.Add(DateTime.UtcNow.ToString("O") + " " + coordinator + ": " + decision.SynchronizationState);
        _decisions.Update(decision);
        return decision;
    }

    private (CoordinationTask Task, ClashRunSnapshot Source, ClashRunSnapshot Current) ResolveRun(string projectId, string runId)
    {
        var tasks = _tasks.Load().Where(task => task.ProjectId == projectId && !string.IsNullOrWhiteSpace(task.ReportsRoot)).ToList();
        var matches = tasks.GroupBy(task => Path.GetFullPath(task.ReportsRoot), StringComparer.OrdinalIgnoreCase)
            .SelectMany(group => new RunHistoryStore(group.Key).RebuildIndex(projectId)
                .Where(run => group.Any(task => task.TaskId == run.TaskId) && run.ProjectId == projectId)).ToList();
        var sources = matches.Where(run => run.RunId == runId).ToList();
        if (sources.Count != 1) throw new InvalidDataException("Исходный прогон ответа отсутствует или неоднозначен: " + runId);
        var source = sources[0];
        var task = tasks.Single(item => item.TaskId == source.TaskId);
        var current = matches.Where(run => run.TaskId == task.TaskId).OrderByDescending(run => run.StartedAtUtc).First();
        if (!current.IsComplete || (!string.IsNullOrWhiteSpace(task.LastRunId) && task.LastRunId != current.RunId))
            throw new InvalidDataException("Последний прогон задачи неполный или не зафиксирован. Повторите проверку перед согласованием ответа.");
        return (task, source, current);
    }

    public CoordinationDecision Reject(string decisionId, string coordinator, string comment)
    {
        return LocalDecision(decisionId, coordinator, comment, "Rejected");
    }

    public CoordinationDecision Clarify(string decisionId, string coordinator, string comment)
    {
        return LocalDecision(decisionId, coordinator, comment, "NeedsClarification");
    }

    private CoordinationDecision LocalDecision(string decisionId, string coordinator, string comment, string state)
    {
        var decision = _decisions.Load().FirstOrDefault(item => item.DecisionId == decisionId);
        if (decision == null) throw new FileNotFoundException("Решение не найдено.", decisionId);
        decision.State = state;
        decision.ReviewedBy = coordinator;
        decision.ReviewComment = comment ?? "";
        decision.ReviewedAt = DateTime.UtcNow;
        decision.History.Add(DateTime.UtcNow.ToString("O") + " " + coordinator + ": " + state + " " + comment);
        _decisions.Update(decision);
        return decision;
    }
}
