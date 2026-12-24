using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace NPlugin.Core.ClashAnalysis;

public sealed class ClashAnalysisStore : IFeedbackRepository
{
    private readonly string _historyRoot;
    private readonly string _reportsRoot;

    public ClashAnalysisStore(string reportsRoot)
    {
        if (string.IsNullOrWhiteSpace(reportsRoot)) throw new ArgumentNullException(nameof(reportsRoot));
        _reportsRoot = reportsRoot;
        _historyRoot = Path.Combine(reportsRoot, "_History");
    }

    public string RunDirectory(string projectId, string sourceRunId, string analysisRunId) =>
        Path.Combine(_historyRoot, projectId, sourceRunId, "Analysis", analysisRunId);

    public string CacheGeometry(AnalysisGeometrySnapshot geometry, string projectId, string sourceRunId)
    {
        var store = new GeometrySnapshotStore(_reportsRoot);
        store.Save(geometry, projectId, sourceRunId);
        return store.RelativePath(projectId, sourceRunId, geometry.SnapshotId);
    }

    public ClashAnalysisProfile LoadProfile(string projectId, string sourceRunId, string analysisRunId)
    {
        var path = Path.Combine(RunDirectory(projectId, sourceRunId, analysisRunId), "policy.snapshot.json");
        return Json.Deserialize<ClashAnalysisProfile>(File.ReadAllText(path)) ?? PriorityPolicyResolver.DefaultProfile();
    }

    public RevitTopologySidecar LoadTopology(string projectId, string sourceRunId, string analysisRunId)
    {
        var path = Path.Combine(RunDirectory(projectId, sourceRunId, analysisRunId), "topology-sidecar.json");
        return File.Exists(path) ? Json.Deserialize<RevitTopologySidecar>(File.ReadAllText(path)) : null;
    }

    public string SaveTopology(RevitTopologySidecar sidecar, string projectId, string sourceRunId, string analysisRunId)
    {
        if (sidecar == null) throw new ArgumentNullException(nameof(sidecar));
        var bytes = Convert.FromBase64String(ClashAnalysisHash.Text(Json.SerializeCompact(sidecar)));
        var id = "TOP-" + BitConverter.ToString(bytes, 0, 12).Replace("-", "").ToLowerInvariant();
        AtomicWrite(Path.Combine(RunDirectory(projectId, sourceRunId, analysisRunId), "topology-sidecar.json"), Json.Serialize(sidecar));
        return id;
    }

    public void SaveProgress(ClashAnalysisRunManifest manifest)
    {
        ValidateIdentity(manifest);
        AtomicWrite(Path.Combine(RunDirectory(manifest.ProjectId, manifest.SourceRunId, manifest.AnalysisRunId), "manifest.json"), Json.Serialize(manifest));
    }

    public void Create(ClashAnalysisSnapshot snapshot, ClashAnalysisProfile profile, string sourceConfigurationJson, string sourceDirectory)
    {
        ValidateIdentity(snapshot?.Manifest);
        var directory = RunDirectory(snapshot.Manifest.ProjectId, snapshot.Manifest.SourceRunId, snapshot.Manifest.AnalysisRunId);
        if (Directory.Exists(directory)) throw new IOException("AnalysisRunId уже зафиксирован: " + snapshot.Manifest.AnalysisRunId);
        Directory.CreateDirectory(directory);
        var sourceMap = new
        {
            snapshot.Manifest.ProjectId,
            snapshot.Manifest.SourceRunId,
            snapshot.Manifest.AnalysisRunId,
            SourceDirectory = sourceDirectory ?? "",
            SourceManifestSha256 = snapshot.Manifest.SourceSnapshotSha256,
            SourceConfigurationSha256 = snapshot.Manifest.SourceConfigurationSha256,
            snapshot.Manifest.SourceNwfSha256,
            Models = snapshot.Manifest.SourceModelSha256,
        };
        AtomicWrite(Path.Combine(directory, "source-map.json"), Json.Serialize(sourceMap));
        AtomicWrite(Path.Combine(directory, "policy.snapshot.json"), Json.Serialize(profile ?? PriorityPolicyResolver.DefaultProfile()));
        AtomicWrite(Path.Combine(directory, "source-configuration.json"), sourceConfigurationJson ?? "{}");
        Save(snapshot);
    }

    public void Save(ClashAnalysisSnapshot snapshot)
    {
        ValidateIdentity(snapshot?.Manifest);
        var directory = RunDirectory(snapshot.Manifest.ProjectId, snapshot.Manifest.SourceRunId, snapshot.Manifest.AnalysisRunId);
        var lockPath = Path.Combine(Directory.GetParent(directory).FullName, ".write-lock");
        Directory.CreateDirectory(Directory.GetParent(directory).FullName);
        using (AcquireLock(lockPath)) SaveUnlocked(snapshot, directory);
    }

    public ClashAnalysisSnapshot Load(string projectId, string sourceRunId, string analysisRunId)
    {
        var snapshot = ReadSnapshot(projectId, sourceRunId, analysisRunId, false);
        if (snapshot.ContentMode == "JsonlReference")
        {
            if (snapshot.Results.Count != 0) throw new InvalidDataException("Linked snapshot должен содержать пустой Results.");
            var directory = RunDirectory(projectId, sourceRunId, analysisRunId);
            snapshot.Results = ReadResultLines(ResolveLinkedFile(directory, snapshot.ResultsPath)).ToList();
            if (snapshot.Manifest.ResultCount != snapshot.Results.Count)
                throw new InvalidDataException("Число records.jsonl не совпадает с manifest.ResultCount.");
        }
        else if (!string.IsNullOrEmpty(snapshot.ContentMode)) throw new InvalidDataException("Неподдерживаемый snapshot ContentMode: " + snapshot.ContentMode);
        if (snapshot.Results.Any(item => item.Record == null)) throw new InvalidDataException("Для восстановления результатов требуются полные записи snapshot.json/records.jsonl.");
        if (snapshot.Results.Select(item => item.ResultId).Distinct(StringComparer.Ordinal).Count() != snapshot.Results.Count)
            throw new InvalidDataException("ResultId повторяется в snapshot/records.jsonl.");
        return snapshot;
    }

    public ClashAnalysisSnapshot LoadIndex(string projectId, string sourceRunId, string analysisRunId) => ReadSnapshot(projectId, sourceRunId, analysisRunId, true);

    private ClashAnalysisSnapshot ReadSnapshot(string projectId, string sourceRunId, string analysisRunId, bool indexOnly)
    {
        var directory = RunDirectory(projectId, sourceRunId, analysisRunId);
        var snapshotPath = Path.Combine(directory, "snapshot.json");
        ClashAnalysisSnapshot snapshot;
        if (File.Exists(snapshotPath)) snapshot = Json.Deserialize<ClashAnalysisSnapshot>(File.ReadAllText(snapshotPath));
        else
        {
            var manifestPath = Path.Combine(directory, "manifest.json");
            if (!File.Exists(manifestPath)) throw new FileNotFoundException("Анализ не найден.", manifestPath);
            snapshot = new ClashAnalysisSnapshot
            {
                Manifest = Json.Deserialize<ClashAnalysisRunManifest>(File.ReadAllText(manifestPath)),
                Results = indexOnly ? new List<AnalyticalResult>() : File.Exists(Path.Combine(directory, "records.jsonl"))
                    ? ReadResultLines(Path.Combine(directory, "records.jsonl")).ToList()
                    : Read<List<AnalyticalResult>>(Path.Combine(directory, "classifications.json")),
                Groups = Read<List<AnalyticalGroup>>(Path.Combine(directory, "analytical-groups.json")),
                GroupPlans = Read<List<GroupCompatibilityPlan>>(Path.Combine(directory, "group-plans.json")),
                Warnings = Read<List<string>>(Path.Combine(directory, "warnings.json")),
            };
        }
        if (snapshot?.Manifest == null) throw new InvalidDataException("Повреждён снимок анализа: " + directory);
        ValidateIdentity(snapshot.Manifest);
        if (snapshot.Manifest.ProjectId != projectId || snapshot.Manifest.SourceRunId != sourceRunId || snapshot.Manifest.AnalysisRunId != analysisRunId)
            throw new InvalidDataException("Идентификаторы снимка анализа не совпадают с путём.");
        if (indexOnly) snapshot.Results = new List<AnalyticalResult>();
        snapshot.Groups = snapshot.Groups ?? new List<AnalyticalGroup>();
        snapshot.GroupPlans = snapshot.GroupPlans ?? new List<GroupCompatibilityPlan>();
        snapshot.Warnings = snapshot.Warnings ?? new List<string>();
        return snapshot;
    }

    public ClashAnalysisResultPage ReadResultPage(string projectId, string sourceRunId, string analysisRunId, int offset, int pageSize)
    {
        if (offset < 0 || pageSize < 1 || pageSize > 1000) throw new ArgumentOutOfRangeException(nameof(pageSize), "Offset ≥ 0; размер страницы 1–1000.");
        var index = LoadIndex(projectId, sourceRunId, analysisRunId);
        List<AnalyticalResult> results;
        if (index.ContentMode == "JsonlReference")
            results = ReadResultLines(ResolveLinkedFile(RunDirectory(projectId, sourceRunId, analysisRunId), index.ResultsPath)).Skip(offset).Take(pageSize).ToList();
        else results = Load(projectId, sourceRunId, analysisRunId).Results.Skip(offset).Take(pageSize).ToList();
        return new ClashAnalysisResultPage { Offset = offset, PageSize = pageSize, Total = index.Manifest.ResultCount, Results = results };
    }

    public List<ClashAnalysisIndexRecord> ReadResultIndex(string projectId, string sourceRunId, string analysisRunId)
    {
        var snapshot = LoadIndex(projectId, sourceRunId, analysisRunId);
        var path = Path.Combine(RunDirectory(projectId, sourceRunId, analysisRunId), "result-index.jsonl");
        if (!File.Exists(path)) return Load(projectId, sourceRunId, analysisRunId).Results.Select(ClashAnalysisIndexRecord.From).ToList();
        var result = new List<ClashAnalysisIndexRecord>();
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var item = Json.Deserialize<ClashAnalysisIndexRecord>(line);
            if (item == null || string.IsNullOrWhiteSpace(item.ResultId)) throw new InvalidDataException("Повреждён result-index.jsonl.");
            result.Add(item);
        }
        if (result.Count != snapshot.Manifest.ResultCount || result.Select(item => item.ResultId).Distinct(StringComparer.Ordinal).Count() != result.Count)
            throw new InvalidDataException("result-index.jsonl не совпадает с ResultCount или содержит повторы.");
        return result;
    }

    public List<AnalyticalResult> ReadResults(string projectId, string sourceRunId, string analysisRunId, IList<string> resultIds)
    {
        if (resultIds == null) throw new ArgumentNullException(nameof(resultIds));
        if (resultIds.Any(string.IsNullOrWhiteSpace) || resultIds.Distinct(StringComparer.Ordinal).Count() != resultIds.Count)
            throw new InvalidDataException("Запрос записей содержит пустые или повторяющиеся ResultId.");
        if (resultIds.Count == 0) return new List<AnalyticalResult>();
        var index = LoadIndex(projectId, sourceRunId, analysisRunId);
        IEnumerable<AnalyticalResult> source = index.ContentMode == "JsonlReference"
            ? ReadResultLines(ResolveLinkedFile(RunDirectory(projectId, sourceRunId, analysisRunId), index.ResultsPath))
            : Load(projectId, sourceRunId, analysisRunId).Results;
        var required = new HashSet<string>(resultIds, StringComparer.Ordinal);
        var found = new Dictionary<string, AnalyticalResult>(StringComparer.Ordinal);
        foreach (var result in source)
        {
            if (!required.Contains(result.ResultId)) continue;
            if (found.ContainsKey(result.ResultId)) throw new InvalidDataException("ResultId повторяется в records.jsonl: " + result.ResultId);
            found.Add(result.ResultId, result);
            if (found.Count == required.Count) break;
        }
        var missing = resultIds.Where(id => !found.ContainsKey(id)).ToList();
        if (missing.Count > 0) throw new InvalidDataException("ResultId отсутствует в истории: " + string.Join(", ", missing));
        return resultIds.Select(id => found[id]).ToList();
    }

    private static IEnumerable<AnalyticalResult> ReadResultLines(string path)
    {
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var result = Json.Deserialize<AnalyticalResult>(line);
            if (result == null || string.IsNullOrWhiteSpace(result.ResultId)) throw new InvalidDataException("Повреждена запись records.jsonl: " + path);
            yield return result;
        }
    }

    private static string ResolveLinkedFile(string directory, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath) || Path.GetFileName(relativePath) != relativePath)
            throw new InvalidDataException("Ссылка snapshot должна указывать на файл внутри AnalysisRunId.");
        return Path.Combine(directory, relativePath);
    }

    public List<ClashAnalysisRunManifest> ListAll(string projectId)
    {
        var root = Path.Combine(_historyRoot, projectId);
        if (!Directory.Exists(root)) return new List<ClashAnalysisRunManifest>();
        var result = new List<ClashAnalysisRunManifest>();
        foreach (var manifest in Directory.GetFiles(root, "manifest.json", SearchOption.AllDirectories))
        {
            var directory = Path.GetDirectoryName(manifest);
            if (Path.GetFileName(directory) != "Analysis" && Path.GetFileName(Path.GetDirectoryName(directory)) != "Analysis") continue;
            if (Path.GetFileName(directory) == "Analysis") continue;
            var item = Json.Deserialize<ClashAnalysisRunManifest>(File.ReadAllText(manifest));
            if (item != null && item.ProjectId == projectId) result.Add(item);
        }
        return result.OrderBy(item => item.CreatedAtUtc).ToList();
    }

    public List<ClashAnalysisRunManifest> List(string projectId, string sourceRunId)
    {
        var root = Path.Combine(_historyRoot, projectId, sourceRunId, "Analysis");
        if (!Directory.Exists(root)) return new List<ClashAnalysisRunManifest>();
        var result = new List<ClashAnalysisRunManifest>();
        foreach (var directory in Directory.GetDirectories(root))
        {
            var path = Path.Combine(directory, "manifest.json");
            if (!File.Exists(path)) continue;
            var manifest = Json.Deserialize<ClashAnalysisRunManifest>(File.ReadAllText(path));
            if (manifest != null) result.Add(manifest);
        }
        return result.OrderByDescending(item => item.CreatedAtUtc).ToList();
    }

    public ClashAnalysisSnapshot Apply(ReviewAction action, Action<ClashAnalysisSnapshot> mutation)
    {
        if (action == null) throw new ArgumentNullException(nameof(action));
        if (mutation == null) throw new ArgumentNullException(nameof(mutation));
        ValidateAction(action);
        var parts = ParseActionScope(action);
        var directory = RunDirectory(parts[0], parts[1], parts[2]);
        var lockPath = Path.Combine(Directory.GetParent(directory).FullName, ".write-lock");
        using (AcquireLock(lockPath))
        {
            var snapshot = Load(parts[0], parts[1], parts[2]);
            var previousEvent = Events(parts[0], parts[1], parts[2]).FirstOrDefault(item => item.ActionId == action.ActionId && item.Kind == action.Kind);
            if (previousEvent != null)
            {
                if (previousEvent.PayloadJson != Json.SerializeCompact(action))
                    throw new InvalidDataException("ActionId уже использован для другого действия: " + action.ActionId);
                var applied = snapshot.Results.Where(item => action.ResultIds.Contains(item.ResultId))
                    .All(item => previousEvent.ResultRevisions.TryGetValue(item.ResultId, out var revision) && item.Revision >= revision);
                if (applied) return snapshot;
            }
            foreach (var id in action.ResultIds)
            {
                var result = snapshot.Results.Single(item => item.ResultId == id);
                if (!action.ExpectedRevisions.TryGetValue(id, out var expected) || result.Revision != expected)
                    throw new InvalidDataException("Конфликт редактирования " + id + ": ожидалась ревизия " +
                        (action.ExpectedRevisions.TryGetValue(id, out expected) ? expected.ToString() : "не указана") +
                        ", актуальная " + result.Revision + ". Обновите снимок.");
            }
            var before = action.ResultIds.Select(id => ClashAnalysisResultCheckpoint.From(snapshot.Results.Single(result => result.ResultId == id))).ToList();
            mutation(snapshot);
            var revisions = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var result in snapshot.Results.Where(item => action.ResultIds.Contains(item.ResultId)))
            {
                result.Revision++;
                result.Review.LastActionId = action.ActionId;
                revisions[result.ResultId] = result.Revision;
            }
            snapshot.Manifest.State = ClashAnalysisState.Reviewing;
            snapshot.Manifest.UpdatedAtUtc = DateTime.UtcNow;
            snapshot.Manifest.PendingReviewCount = snapshot.Results.Count(item => item.Review.State == ReviewState.Pending || item.Review.State == ReviewState.Conflict);
            var reviewEvent = new ClashAnalysisEvent
            {
                ActionId = action.ActionId,
                Kind = action.Kind,
                Author = action.Author,
                ResultIds = action.ResultIds.ToList(),
                ResultRevisions = revisions,
                PayloadJson = Json.SerializeCompact(action),
                Before = before,
            };
            AppendEvent(directory, reviewEvent);
            SaveUnlocked(snapshot, directory);
            return snapshot;
        }
    }

    public ClashAnalysisSnapshot Undo(string projectId, string sourceRunId, string analysisRunId,
        IDictionary<string, int> expectedRevisions, string author)
    {
        var directory = RunDirectory(projectId, sourceRunId, analysisRunId);
        var lockPath = Path.Combine(Directory.GetParent(directory).FullName, ".write-lock");
        using (AcquireLock(lockPath))
        {
            var snapshot = Load(projectId, sourceRunId, analysisRunId);
            var events = Events(projectId, sourceRunId, analysisRunId);
            var target = events.LastOrDefault();
            if (target == null || !Undoable(target.Kind) || target.Before == null || target.Before.Count != target.ResultIds.Count)
                throw new InvalidOperationException("Последнее действие не поддерживает Undo или не содержит checkpoint.");
            if (snapshot.Manifest.State == ClashAnalysisState.Stale) throw new InvalidOperationException("Stale snapshot не редактируется через Undo.");
            foreach (var id in target.ResultIds) RequireRevision(snapshot, id, expectedRevisions);
            var undoActionId = Guid.NewGuid().ToString("N");
            var beforeUndo = target.ResultIds.Select(id => ClashAnalysisResultCheckpoint.From(snapshot.Results.Single(result => result.ResultId == id))).ToList();
            foreach (var checkpoint in target.Before)
            {
                var result = snapshot.Results.Single(item => item.ResultId == checkpoint.ResultId);
                result.Review = Json.Deserialize<CoordinatorReview>(Json.Serialize(checkpoint.Review));
                result.Candidates = Json.Deserialize<List<SolutionCandidate>>(Json.Serialize(checkpoint.Candidates));
                result.AnalyticalGroupId = checkpoint.AnalyticalGroupId;
                result.IsStale = checkpoint.IsStale;
                if (result.NativeStatusAfter != checkpoint.NativeStatusAfter)
                {
                    result.Review.State = ReviewState.Pending;
                    result.Review.Resolution = ResolutionState.RecheckRequired;
                    result.Review.SynchronizationState = "PendingSync";
                    result.Review.Comment += "\nNativeStatus изменился после исходного действия; Undo требует повторной проверки, физический статус не откачен.";
                }
                result.Revision++;
                result.Review.LastActionId = undoActionId;
            }
            snapshot.Manifest.State = ClashAnalysisState.Reviewing;
            snapshot.Manifest.UpdatedAtUtc = DateTime.UtcNow;
            snapshot.Manifest.PendingReviewCount = snapshot.Results.Count(item => item.Review.State == ReviewState.Pending || item.Review.State == ReviewState.Conflict);
            AppendEvent(directory, new ClashAnalysisEvent
            {
                ActionId = undoActionId,
                Kind = "Undo",
                Author = author,
                ResultIds = target.ResultIds.ToList(),
                ResultRevisions = target.ResultIds.ToDictionary(id => id, id => snapshot.Results.Single(result => result.ResultId == id).Revision, StringComparer.Ordinal),
                PayloadJson = Json.SerializeCompact(new UndoActionPayload { TargetActionId = target.ActionId }),
                Before = beforeUndo,
            });
            SaveUnlocked(snapshot, directory);
            return snapshot;
        }
    }

    public ClashAnalysisSnapshot Redo(string projectId, string sourceRunId, string analysisRunId,
        IDictionary<string, int> expectedRevisions, string author)
    {
        ReviewAction redo;
        var directory = RunDirectory(projectId, sourceRunId, analysisRunId);
        var lockPath = Path.Combine(Directory.GetParent(directory).FullName, ".write-lock");
        using (AcquireLock(lockPath))
        {
            var snapshot = Load(projectId, sourceRunId, analysisRunId);
            var events = Events(projectId, sourceRunId, analysisRunId);
            var latest = events.LastOrDefault();
            if (latest?.Kind != "Undo") throw new InvalidOperationException("Redo доступно только сразу после Undo.");
            var targetId = Json.Deserialize<UndoActionPayload>(latest.PayloadJson)?.TargetActionId;
            var original = events.LastOrDefault(item => item.ActionId == targetId);
            if (original == null) throw new InvalidDataException("Исходное действие для Redo не найдено.");
            redo = Json.Deserialize<ReviewAction>(original.PayloadJson);
            if (redo == null || redo.ResultIds.Count == 0) throw new InvalidDataException("Повреждён ReviewAction для Redo.");
            foreach (var id in redo.ResultIds) RequireRevision(snapshot, id, expectedRevisions);
            redo.ExpectedRevisions = redo.ResultIds.ToDictionary(id => id, id => expectedRevisions[id], StringComparer.Ordinal);
            redo.RedoOfActionId = redo.ActionId;
            redo.ActionId = Guid.NewGuid().ToString("N");
            redo.Author = author;
        }
        return Apply(redo, snapshot => ClashReviewService.Apply(snapshot, redo));
    }

    private static bool Undoable(string kind) => kind == "ConfirmClassification" || kind == "ConfirmReal" || kind == "AuthorizeException" ||
        kind == "Defer" || kind == "RejectCandidate" || kind == "ApproveCandidate" || kind == "RequestOpening" || kind == "Reset" || kind == "ApproveGroup";

    private static void RequireRevision(ClashAnalysisSnapshot snapshot, string id, IDictionary<string, int> expected)
    {
        if (expected == null || !expected.TryGetValue(id, out var revision)) throw new InvalidDataException("ExpectedRevision не указана для " + id);
        var current = snapshot.Results.Single(item => item.ResultId == id).Revision;
        if (current != revision) throw new InvalidDataException("Конфликт ревизии " + id + ": ожидалась " + revision + ", актуальная " + current + ".");
    }

    public ClashAnalysisSnapshot RecordSynchronization(string projectId, string sourceRunId, string analysisRunId,
        IList<StatusSynchronizationRecord> updates, IDictionary<string, int> expectedRevisions, string actionId, string author)
    {
        if (updates == null) throw new ArgumentNullException(nameof(updates));
        var directory = RunDirectory(projectId, sourceRunId, analysisRunId);
        var lockPath = Path.Combine(Directory.GetParent(directory).FullName, ".write-lock");
        using (AcquireLock(lockPath))
        {
            var snapshot = Load(projectId, sourceRunId, analysisRunId);
            foreach (var update in updates)
            {
                var result = snapshot.Results.SingleOrDefault(item => item.ResultId == update.ResultId);
                if (result == null) continue;
                if (expectedRevisions == null || !expectedRevisions.TryGetValue(update.ResultId, out var expected) || result.Revision != expected)
                {
                    result.Review.State = ReviewState.Conflict;
                    result.Review.SynchronizationState = "Conflict";
                    result.IsStale = true;
                }
                else
                {
                    result.Review.SynchronizationState = update.State;
                    result.NativeStatusAfter = update.State == "Synchronized" ? update.StatusAfter : result.NativeStatusBefore;
                    if (update.State != "Synchronized") result.Review.SynchronizationState = string.IsNullOrWhiteSpace(update.State) ? "PendingSync" : update.State;
                }
                result.Revision++;
            }
            snapshot.Manifest.State = updates.All(item => item.State == "Synchronized") ? ClashAnalysisState.Published : ClashAnalysisState.Reviewing;
            snapshot.Manifest.UpdatedAtUtc = DateTime.UtcNow;
            snapshot.Manifest.PendingReviewCount = snapshot.Results.Count(item => item.Review.State == ReviewState.Pending || item.Review.State == ReviewState.Conflict);
            var reviewEvent = new ClashAnalysisEvent
            {
                ActionId = actionId,
                Kind = "StatusSynchronization",
                Author = author,
                ResultIds = updates.Select(item => item.ResultId).ToList(),
                ResultRevisions = snapshot.Results.Where(item => updates.Select(update => update.ResultId).Contains(item.ResultId))
                    .ToDictionary(item => item.ResultId, item => item.Revision, StringComparer.Ordinal),
                PayloadJson = Json.SerializeCompact(updates),
            };
            AppendEvent(directory, reviewEvent);
            SaveUnlocked(snapshot, directory);
            return snapshot;
        }
    }

    public void MarkStale(string projectId, string sourceRunId, string analysisRunId, string reason)
    {
        var directory = RunDirectory(projectId, sourceRunId, analysisRunId);
        var lockPath = Path.Combine(Directory.GetParent(directory).FullName, ".write-lock");
        using (AcquireLock(lockPath))
        {
            var snapshot = Load(projectId, sourceRunId, analysisRunId);
            snapshot.Manifest.State = ClashAnalysisState.Stale;
            snapshot.Manifest.PublicationAllowed = false;
            snapshot.Manifest.LastError = reason;
            snapshot.Manifest.UpdatedAtUtc = DateTime.UtcNow;
            foreach (var result in snapshot.Results)
            {
                if (result.IsStale) continue;
                result.IsStale = true;
                result.Review.State = ReviewState.Stale;
                result.Review.Resolution = ResolutionState.RecheckRequired;
                result.Revision++;
            }
            AppendEvent(directory, new ClashAnalysisEvent { Kind = "Stale", PayloadJson = reason ?? "", Author = "N Plugin" });
            SaveUnlocked(snapshot, directory);
        }
    }

    public void AppendAgentSuggestion(ClashAnalysisSnapshot snapshot, AgentActionRequest request)
    {
        var decision = new NAgentActionAuthorizer().Authorize(snapshot, request);
        if (!decision.Allowed) throw new InvalidOperationException(decision.Reason);
        var directory = RunDirectory(snapshot.Manifest.ProjectId, snapshot.Manifest.SourceRunId, snapshot.Manifest.AnalysisRunId);
        var lockPath = Path.Combine(Directory.GetParent(directory).FullName, ".write-lock");
        using (AcquireLock(lockPath))
        {
            var existing = Events(snapshot.Manifest.ProjectId, snapshot.Manifest.SourceRunId, snapshot.Manifest.AnalysisRunId)
                .FirstOrDefault(item => item.ActionId == request.ActionId);
            if (existing != null)
            {
                if (existing.PayloadJson != Json.SerializeCompact(request)) throw new InvalidDataException("ActionId NAgent уже использован для другого содержимого.");
                return;
            }
            AppendEvent(directory, new ClashAnalysisEvent
            {
                ActionId = request.ActionId,
                Kind = "NAgent:" + request.Action,
                Author = request.AgentId,
                ResultIds = request.ResultIds.ToList(),
                PayloadJson = Json.SerializeCompact(request),
            });
        }
    }

    public void SaveResolutionReconciliation(ClashAnalysisRunManifest manifest, IList<ResolutionReconciliationRecord> records)
    {
        ValidateIdentity(manifest);
        var directory = RunDirectory(manifest.ProjectId, manifest.SourceRunId, manifest.AnalysisRunId);
        var lockPath = Path.Combine(Directory.GetParent(directory).FullName, ".write-lock");
        using (AcquireLock(lockPath))
        {
            AtomicWriteJson(Path.Combine(directory, "resolution-reconciliation.json"), records);
            AppendEvent(directory, new ClashAnalysisEvent
            {
                Kind = "ResolutionReconciliation",
                Author = "N Plugin",
                ResultIds = records.Where(item => !string.IsNullOrWhiteSpace(item.CurrentResultId)).Select(item => item.CurrentResultId).ToList(),
                PayloadJson = Json.SerializeCompact(new
                {
                    Count = records.Count,
                    VerifiedResolved = records.Count(item => item.State == "VerifiedResolved"),
                    NativeResolvedRequired = true,
                }),
            });
        }
    }

    public void SaveReconciliation(ClashAnalysisRunManifest manifest, IList<ExceptionReconciliationRecord> records)
    {
        ValidateIdentity(manifest);
        var directory = RunDirectory(manifest.ProjectId, manifest.SourceRunId, manifest.AnalysisRunId);
        var lockPath = Path.Combine(Directory.GetParent(directory).FullName, ".write-lock");
        using (AcquireLock(lockPath))
        {
            AtomicWriteJson(Path.Combine(directory, "reconciliation.json"), records);
            AppendEvent(directory, new ClashAnalysisEvent
            {
                Kind = "Reconciliation",
                Author = "N Plugin",
                ResultIds = records.Where(item => !string.IsNullOrWhiteSpace(item.CurrentResultId)).Select(item => item.CurrentResultId).ToList(),
                PayloadJson = Json.SerializeCompact(new
                {
                    Count = records.Count,
                    Matched = records.Count(item => item.CurrentResultId != ""),
                    AutomaticApprovalInherited = false,
                }),
            });
        }
    }

    public void RecordResume(ClashAnalysisRunManifest manifest, string author)
    {
        ValidateIdentity(manifest);
        var directory = RunDirectory(manifest.ProjectId, manifest.SourceRunId, manifest.AnalysisRunId);
        var lockPath = Path.Combine(Directory.GetParent(directory).FullName, ".write-lock");
        using (AcquireLock(lockPath))
            AppendEvent(directory, new ClashAnalysisEvent
            {
                Kind = "Resume",
                Author = string.IsNullOrWhiteSpace(author) ? "N Plugin" : author,
                PayloadJson = Json.SerializeCompact(new
                {
                    manifest.AnalysisRunId,
                    manifest.SourceSnapshotSha256,
                    manifest.SourceConfigurationSha256,
                    manifest.SourceNwfSha256,
                    manifest.AnalysisProfileId,
                    manifest.AnalysisProfileVersion,
                }),
            });
    }

    public IReadOnlyList<ClashAnalysisEvent> Events(string projectId, string sourceRunId, string analysisRunId)
    {
        var path = Path.Combine(RunDirectory(projectId, sourceRunId, analysisRunId), "events.jsonl");
        if (!File.Exists(path)) return new List<ClashAnalysisEvent>();
        var result = new List<ClashAnalysisEvent>();
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var item = Json.Deserialize<ClashAnalysisEvent>(line);
            if (item != null) result.Add(item);
        }
        return result;
    }

    private static void SaveUnlocked(ClashAnalysisSnapshot snapshot, string directory)
    {
        Directory.CreateDirectory(directory);
        AtomicWriteJsonLines(Path.Combine(directory, "records.jsonl"), snapshot.Results);
        AtomicWriteJsonLines(Path.Combine(directory, "result-index.jsonl"), snapshot.Results.Select(ClashAnalysisIndexRecord.From));
        AtomicWriteJson(Path.Combine(directory, "snapshot.json"), new ClashAnalysisSnapshot
        {
            Manifest = snapshot.Manifest,
            ContentMode = "JsonlReference",
            ResultsPath = "records.jsonl",
            Results = new List<AnalyticalResult>(),
            Groups = snapshot.Groups,
            GroupPlans = snapshot.GroupPlans,
            Warnings = snapshot.Warnings,
        });
        AtomicWriteJson(Path.Combine(directory, "records.json"), new
        {
            schemaVersion = "1.2",
            contentMode = "JsonlReference",
            resultsPath = "records.jsonl",
            resultCount = snapshot.Results.Count,
        });
        AtomicWriteJson(Path.Combine(directory, "features.json"), snapshot.Results.Select(item => new { item.ResultId, Features = item.Assessment.Features }).ToList());
        AtomicWriteJson(Path.Combine(directory, "classifications.json"), new
        {
            schemaVersion = "1.2",
            contentMode = "JsonlReference",
            resultsPath = "records.jsonl",
            resultCount = snapshot.Results.Count,
        });
        AtomicWriteJson(Path.Combine(directory, "shadow-predictions.json"), snapshot.Results.Select(item => new { item.ResultId, item.ShadowPrediction }).ToList());
        AtomicWriteJson(Path.Combine(directory, "analytical-groups.json"), snapshot.Groups);
        AtomicWriteJson(Path.Combine(directory, "group-plans.json"), snapshot.GroupPlans);
        AtomicWriteJson(Path.Combine(directory, "candidates.json"), snapshot.Results.SelectMany(item => item.Candidates).ToList());
        AtomicWriteJson(Path.Combine(directory, "decisions.json"), snapshot.Results.Select(item => new
        {
            item.ResultId,
            item.Revision,
            item.Review,
            item.NativeStatusBefore,
            item.NativeStatusAfter,
        }).ToList());
        AtomicWriteJson(Path.Combine(directory, "status-sync.json"), snapshot.Results.Select(item => new
        {
            item.ResultId,
            item.Review.SynchronizationState,
            item.NativeStatusBefore,
            item.NativeStatusAfter,
        }).ToList());
        AtomicWriteJson(Path.Combine(directory, "warnings.json"), snapshot.Warnings);
        AtomicWrite(Path.Combine(directory, "learning-data-index.json"), Json.Serialize(new
        {
            schemaVersion = "1.0",
            featureSchemaVersion = snapshot.Manifest.FeatureSchemaVersion,
            features = "features.json",
            labels = "decisions.json",
            policy = "policy.snapshot.json",
            events = "events.jsonl",
            usage = "Only explicit coordinator decisions are labels; candidate rejection is not a false-clash label.",
        }));
        AtomicWrite(Path.Combine(directory, "manifest.json"), Json.Serialize(snapshot.Manifest));
        var indexPath = Path.Combine(Directory.GetParent(directory).FullName, "index.json");
        var manifests = Directory.GetDirectories(Directory.GetParent(directory).FullName)
            .Select(path => Path.Combine(path, "manifest.json")).Where(File.Exists)
            .Select(path => Json.Deserialize<ClashAnalysisRunManifest>(File.ReadAllText(path))).Where(item => item != null)
            .OrderByDescending(item => item.CreatedAtUtc).ToList();
        AtomicWrite(indexPath, Json.Serialize(manifests));
    }

    private static void AtomicWriteJson<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                System.Text.Json.JsonSerializer.Serialize(stream, value, new System.Text.Json.JsonSerializerOptions
                {
                    WriteIndented = false,
                    PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
                    DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
                });
                stream.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static void AtomicWriteJsonLines<T>(string path, IEnumerable<T> results)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                foreach (var result in results) writer.WriteLine(Json.SerializeCompact(result));
                writer.Flush();
                stream.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static void AtomicWrite(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var bytes = new UTF8Encoding(false).GetBytes(content ?? "");
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static T Read<T>(string path) where T : new() => File.Exists(path) ? Json.Deserialize<T>(File.ReadAllText(path)) : new T();

    private static void AppendEvent(string directory, ClashAnalysisEvent item)
    {
        Directory.CreateDirectory(directory);
        using (var stream = new FileStream(Path.Combine(directory, "events.jsonl"), FileMode.Append, FileAccess.Write, FileShare.Read))
        using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
        {
            writer.WriteLine(Json.SerializeCompact(item));
            writer.Flush();
            stream.Flush(true);
        }
    }

    private static void ValidateAction(ReviewAction action)
    {
        if (action.ResultIds == null || action.ResultIds.Count == 0 || action.ResultIds.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException("Действие должно содержать фиксированный непустой список ResultId.");
        if (action.ResultIds.Distinct(StringComparer.Ordinal).Count() != action.ResultIds.Count)
            throw new InvalidDataException("ResultId действия повторяются.");
        if (string.IsNullOrWhiteSpace(action.ActionId) || string.IsNullOrWhiteSpace(action.Kind) || string.IsNullOrWhiteSpace(action.Author))
            throw new InvalidDataException("ActionId, Kind и Author обязательны.");
        ParseActionScope(action);
    }

    private static string[] ParseActionScope(ReviewAction action)
    {
        if (action.ExpectedRevisions == null) throw new InvalidDataException("ExpectedRevisions обязательны.");
        if (string.IsNullOrWhiteSpace(action.ProjectId) || string.IsNullOrWhiteSpace(action.SourceRunId) || string.IsNullOrWhiteSpace(action.AnalysisRunId))
            throw new InvalidDataException("ProjectId, SourceRunId и AnalysisRunId действия обязательны.");
        if (action.ExpectedRevisions.Count != action.ResultIds.Count || action.ResultIds.Any(id => !action.ExpectedRevisions.ContainsKey(id)))
            throw new InvalidDataException("ExpectedRevisions должен точно соответствовать фиксированному списку ResultId.");
        return new[] { action.ProjectId, action.SourceRunId, action.AnalysisRunId };
    }

    private static void ValidateIdentity(ClashAnalysisRunManifest manifest)
    {
        if (manifest == null || string.IsNullOrWhiteSpace(manifest.ProjectId) || string.IsNullOrWhiteSpace(manifest.SourceRunId) || string.IsNullOrWhiteSpace(manifest.AnalysisRunId))
            throw new InvalidDataException("ProjectId, SourceRunId и AnalysisRunId обязательны.");
        if (manifest.SchemaVersion != "1.0") throw new InvalidDataException("Поддерживается clash analysis schemaVersion 1.0.");
    }

    private static IDisposable AcquireLock(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        for (var attempt = 0; attempt < 120; attempt++)
        {
            try
            {
                var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, true))
                {
                    writer.Write(Environment.MachineName + ":" + System.Diagnostics.Process.GetCurrentProcess().Id + ":" + DateTime.UtcNow.ToString("O"));
                    writer.Flush();
                }
                return new LockFile(stream, path);
            }
            catch (IOException)
            {
                if (File.Exists(path) && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > TimeSpan.FromHours(1))
                {
                    File.Move(path, path + ".stale." + Guid.NewGuid().ToString("N"));
                    continue;
                }
                System.Threading.Thread.Sleep(500);
            }
        }
        throw new IOException("Анализ занят записью другого координатора или процесса.");
    }

    private sealed class LockFile : IDisposable
    {
        private FileStream _stream;
        private readonly string _path;
        public LockFile(FileStream stream, string path) { _stream = stream; _path = path; }
        public void Dispose()
        {
            if (_stream == null) return;
            _stream.Dispose();
            _stream = null;
            if (File.Exists(_path)) File.Delete(_path);
        }
    }
}
