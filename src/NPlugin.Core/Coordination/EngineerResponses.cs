using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace NPlugin.Core.Coordination;

public static class EngineerDecisionReason
{
    public const string WorkCompleted = "WorkCompleted";
    public const string FalsePositive = "FalsePositive";
    public const string AcceptedIntersection = "AcceptedIntersection";
    public const string NeedsClarification = "NeedsClarification";

    public static bool RequiresComment(string reason) => reason == FalsePositive || reason == AcceptedIntersection;
}

public sealed class EngineerResponse
{
    public int SchemaVersion { get; set; } = 1;
    public string ProjectId { get; set; } = "";
    public string RunId { get; set; } = "";
    public string TestId { get; set; } = "";
    public string ResultId { get; set; } = "";
    public string ResponseId { get; set; } = "";
    public string SourceRevision { get; set; } = "";
    public string OriginalStatus { get; set; } = "";
    public string ProposedStatus { get; set; } = "";
    public string Reason { get; set; } = "";
    public string Comment { get; set; } = "";
    public string Author { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public string Method { get; set; } = "manual";
    public ClashPointMeters Point { get; set; }
}

public sealed class EngineerResponsePackage
{
    public int SchemaVersion { get; set; } = 1;
    public string ProjectId { get; set; } = "";
    public string SourceRevision { get; set; } = "";
    public List<EngineerResponse> Responses { get; set; } = new List<EngineerResponse>();
}

public enum ResponseMatchState
{
    Accepted,
    Duplicate,
    Unmatched,
    Ambiguous,
    Stale,
    Conflicting,
    Invalid,
    Forbidden,
}

public sealed class ResponseMatch
{
    public EngineerResponse Response { get; set; }
    public ResponseMatchState State { get; set; }
    public ClashResultRecord Result { get; set; }
    public string Message { get; set; } = "";
}

public sealed class ResponseImportSummary
{
    public List<ResponseMatch> Matches { get; set; } = new List<ResponseMatch>();
    public int Accepted => Matches.Count(match => match.State == ResponseMatchState.Accepted);
    public int Repeated => Matches.Count(match => match.State == ResponseMatchState.Duplicate);
    public int Unmatched => Matches.Count(match => match.State == ResponseMatchState.Unmatched);
    public int Disputed => Matches.Count(match => match.State == ResponseMatchState.Ambiguous || match.State == ResponseMatchState.Conflicting || match.State == ResponseMatchState.Stale);
}

public sealed class CoordinationDecision
{
    public string DecisionId { get; set; } = Guid.NewGuid().ToString("N");
    public string ResponseId { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string RunId { get; set; } = "";
    public string TestId { get; set; } = "";
    public string ResultId { get; set; } = "";
    public string State { get; set; } = "Pending";
    public string TaskId { get; set; } = "";
    public string TargetRunId { get; set; } = "";
    public string SynchronizationState { get; set; } = "NotSynchronized";
    public string Reason { get; set; } = "";
    public string ProposedStatus { get; set; } = "";
    public string Comment { get; set; } = "";
    public string Author { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public string ReviewedBy { get; set; } = "";
    public DateTime? ReviewedAt { get; set; }
    public string ReviewComment { get; set; } = "";
    public List<string> History { get; set; } = new List<string>();
}

public static class EngineerResponseService
{
    public static void SavePackage(string path, EngineerResponsePackage package)
    {
        if (package == null) throw new ArgumentNullException(nameof(package));
        var errors = package.Responses.SelectMany(Validate).ToList();
        if (package.SchemaVersion != 1) errors.Add("Поддерживается только schemaVersion = 1.");
        if (string.IsNullOrWhiteSpace(package.ProjectId)) errors.Add("ProjectId пакета обязателен.");
        if (errors.Count > 0) throw new InvalidDataException(string.Join(Environment.NewLine, errors));
        var duplicate = package.Responses.GroupBy(response => response.ResponseId, StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1);
        if (duplicate != null) throw new InvalidDataException("responseId повторяется в пакете: " + duplicate.Key);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, Json.Serialize(package));
        if (File.Exists(path)) File.Delete(path);
        File.Move(temporary, path);
    }

    public static EngineerResponsePackage LoadPackage(string path)
    {
        var package = Json.Deserialize<EngineerResponsePackage>(File.ReadAllText(path));
        if (package == null || package.SchemaVersion != 1) throw new InvalidDataException("Неподдерживаемая версия пакета ответов.");
        return package;
    }

    public static ResponseImportSummary Import(EngineerResponsePackage package, IList<ClashResultRecord> currentResults,
        IEnumerable<string> previouslyImportedResponseIds = null, double pointToleranceMeters = 0.05,
        Func<string, bool> canImport = null, IList<ClashResultRecord> sourceManifest = null)
    {
        if (package == null) throw new ArgumentNullException(nameof(package));
        if (package.SchemaVersion != 1) throw new InvalidDataException("Неподдерживаемая версия пакета ответов.");
        var results = currentResults ?? new List<ClashResultRecord>();
        var imported = new HashSet<string>(previouslyImportedResponseIds ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
        var summary = new ResponseImportSummary();
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var response in package.Responses)
        {
            var validation = Validate(response).ToList();
            if (response.ProjectId != package.ProjectId) validation.Add("ProjectId записи не совпадает с пакетом.");
            if (validation.Count > 0)
            {
                summary.Matches.Add(new ResponseMatch { Response = response, State = ResponseMatchState.Invalid, Message = string.Join(" ", validation) });
                continue;
            }
            if (canImport != null && !canImport(response.Author))
            {
                summary.Matches.Add(new ResponseMatch { Response = response, State = ResponseMatchState.Forbidden, Message = "Автор не имеет права передавать ответы для проекта." });
                continue;
            }
            var fingerprint = Json.SerializeCompact(response);
            if (imported.Contains(response.ResponseId) || seen.ContainsKey(response.ResponseId))
            {
                var same = seen.TryGetValue(response.ResponseId, out var previous) && previous == fingerprint;
                summary.Matches.Add(new ResponseMatch
                {
                    Response = response,
                    State = same || !seen.ContainsKey(response.ResponseId) ? ResponseMatchState.Duplicate : ResponseMatchState.Conflicting,
                    Message = same ? "Ответ уже импортирован." : "responseId использован для другого содержимого.",
                });
                continue;
            }
            seen[response.ResponseId] = fingerprint;
            summary.Matches.Add(Match(response, results, pointToleranceMeters, sourceManifest));
        }

        var acceptedGroups = summary.Matches.Where(match => match.State == ResponseMatchState.Accepted && match.Result != null)
            .GroupBy(match => match.Result.ResultId, StringComparer.Ordinal);
        foreach (var group in acceptedGroups)
        {
            var decisions = group.Select(match => match.Response.ProposedStatus + "|" + match.Response.Reason + "|" + match.Response.Comment).Distinct(StringComparer.Ordinal).ToList();
            if (decisions.Count <= 1) continue;
            foreach (var match in group)
            {
                match.State = ResponseMatchState.Conflicting;
                match.Message = "Для одного результата получены противоположные решения; требуется координатор.";
            }
        }
        return summary;
    }

    public static CoordinationDecision CreateDecision(ResponseMatch match)
    {
        if (match?.Response == null) throw new ArgumentNullException(nameof(match));
        return new CoordinationDecision
        {
            ResponseId = match.Response.ResponseId,
            ProjectId = match.Response.ProjectId,
            RunId = match.Response.RunId,
            TestId = match.Response.TestId,
            ResultId = match.Result?.ResultId ?? match.Response.ResultId,
            Reason = match.Response.Reason,
            ProposedStatus = match.Response.ProposedStatus,
            Comment = match.Response.Comment,
            Author = match.Response.Author,
            CreatedAt = match.Response.CreatedAt,
            History = new List<string> { match.Response.CreatedAt.ToString("O") + " " + match.Response.Author + ": передан ответ инженера." },
        };
    }

    public static IEnumerable<string> Validate(EngineerResponse response)
    {
        if (response == null)
        {
            yield return "Запись ответа пуста.";
            yield break;
        }
        if (response.SchemaVersion != 1) yield return "schemaVersion записи должен быть равен 1.";
        foreach (var pair in new[]
        {
            new KeyValuePair<string, string>("projectId", response.ProjectId),
            new KeyValuePair<string, string>("runId", response.RunId),
            new KeyValuePair<string, string>("testId", response.TestId),
            new KeyValuePair<string, string>("resultId", response.ResultId),
            new KeyValuePair<string, string>("responseId", response.ResponseId),
            new KeyValuePair<string, string>("author", response.Author),
        })
            if (string.IsNullOrWhiteSpace(pair.Value)) yield return pair.Key + " обязателен.";
        if (response.CreatedAt == default) yield return "createdAt обязателен.";
        if (EngineerDecisionReason.RequiresComment(response.Reason) && string.IsNullOrWhiteSpace(response.Comment))
            yield return "Для допустимого или ложного пересечения комментарий обязателен.";
        string statusError = null;
        try
        {
            NativeClashStatusInfo.Parse(response.OriginalStatus);
            NativeClashStatusInfo.Parse(response.ProposedStatus);
        }
        catch (InvalidOperationException ex)
        {
            statusError = ex.Message;
        }
        if (statusError != null) yield return statusError;
    }

    private static ResponseMatch Match(EngineerResponse response, IList<ClashResultRecord> results, double pointToleranceMeters,
        IList<ClashResultRecord> sourceManifest)
    {
        var direct = results.Where(result => result.ResultId == response.ResultId).ToList();
        if (direct.Count > 1) return new ResponseMatch { Response = response, State = ResponseMatchState.Ambiguous, Message = "ResultId не уникален в манифесте." };
        if (direct.Count == 1) return CheckRevision(response, direct[0]);

        var sourceResult = (sourceManifest ?? new List<ClashResultRecord>()).FirstOrDefault(result => result.ResultId == response.ResultId);
        var pairKey = sourceResult?.NormalizedPairKey() ?? "";
        var pairCandidates = results.Where(result => result.TestId == response.TestId &&
            (pairKey.Length == 0 || result.NormalizedPairKey() == pairKey)).ToList();
        if (pairCandidates.Count == 0) return new ResponseMatch { Response = response, State = ResponseMatchState.Unmatched, Message = "Постоянный ResultId не найден." };
        if (pairCandidates.Count == 1) return CheckRevision(response, pairCandidates[0]);
        if (response.Point == null) return new ResponseMatch { Response = response, State = ResponseMatchState.Ambiguous, Message = "У пары несколько точек, а ответ не содержит координаты." };
        var nearest = pairCandidates.Select(result => new { Result = result, Distance = response.Point.DistanceTo(result.Point) })
            .OrderBy(item => item.Distance).ThenBy(item => item.Result.ResultId, StringComparer.Ordinal).ToList();
        if (nearest[0].Distance > pointToleranceMeters || nearest.Count > 1 && Math.Abs(nearest[0].Distance - nearest[1].Distance) < 1e-9)
            return new ResponseMatch { Response = response, State = ResponseMatchState.Ambiguous, Message = "Нет однозначного взаимного соответствия точки." };
        return CheckRevision(response, nearest[0].Result);
    }

    private static ResponseMatch CheckRevision(EngineerResponse response, ClashResultRecord result)
    {
        if (!string.IsNullOrWhiteSpace(response.SourceRevision) && !string.IsNullOrWhiteSpace(result.SourceRevision) &&
            !string.Equals(response.SourceRevision, result.SourceRevision, StringComparison.Ordinal))
            return new ResponseMatch { Response = response, Result = result, State = ResponseMatchState.Stale, Message = "Ответ относится к другой ревизии источника." };
        return new ResponseMatch { Response = response, Result = result, State = ResponseMatchState.Accepted };
    }
}
