using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NPlugin.Core.Coordination;

namespace NPlugin.Core.ClashAnalysis;

public sealed class ClashAnalysisService : IClashAnalysisService
{
    private readonly ClashAnalysisStore _store;
    private readonly IRuleEngine _rules;
    private readonly IGroupBuilder _groups;

    public ClashAnalysisService(ClashAnalysisStore store, IRuleEngine rules = null, IGroupBuilder groups = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _rules = rules ?? new ClashRuleEngine();
        _groups = groups ?? new AnalyticalGroupBuilder();
    }

    public ClashAnalysisSnapshot Analyze(CoordinationTask task, ClashRunSnapshot source, string configurationJson,
        string sourceDirectory, ClashAnalysisProfile profile, CancellationToken cancellationToken, AnalysisGeometrySnapshot geometry = null,
        RevitTopologySidecar topology = null, IShadowClassifier shadowClassifier = null)
    {
        profile = profile ?? PriorityPolicyResolver.DefaultProfile();
        var snapshot = Begin(task, source, configurationJson, sourceDirectory, profile, out var validation);
        return Complete(snapshot, task, source, configurationJson, sourceDirectory, profile, validation, cancellationToken, geometry, topology, shadowClassifier);
    }

    public ClashAnalysisSnapshot Begin(CoordinationTask task, ClashRunSnapshot source, string configurationJson,
        string sourceDirectory, ClashAnalysisProfile profile, out AnalysisInputValidation validation)
    {
        if (!ClashAnalysisFeature.IsEnabled) throw new InvalidOperationException("Модуль анализа отключён feature flag NPLUGIN_CLASH_ANALYSIS.");
        profile = profile ?? PriorityPolicyResolver.DefaultProfile();
        var analysisRunId = NewRunId();
        var manifest = new ClashAnalysisRunManifest
        {
            ProjectId = task?.ProjectId ?? source?.ProjectId ?? "",
            ClashTaskId = task?.TaskId ?? source?.TaskId ?? "",
            SourceRunId = source?.RunId ?? "",
            AnalysisRunId = analysisRunId,
            AnalysisProfileId = profile.ProfileId,
            AnalysisProfileVersion = profile.Version,
            PriorityPolicyId = profile.PriorityPolicy?.PolicyId ?? "",
            PriorityPolicyVersion = profile.PriorityPolicy?.Version ?? 0,
            FeatureSchemaVersion = profile.FeatureSchemaVersion,
            State = ClashAnalysisState.ValidatingInputs,
            CurrentStage = "Проверка исходного RunId",
            ProgressPercent = 2,
            IsIncomplete = source?.IsComplete != true,
        };
        var snapshot = new ClashAnalysisSnapshot { Manifest = manifest };
        validation = AnalysisInputValidator.Validate(task, source, configurationJson, sourceDirectory, profile);
        manifest.SourceSnapshotSha256 = validation.SourceSnapshotSha256;
        manifest.SourceConfigurationSha256 = validation.SourceConfigurationSha256;
        manifest.SourceNwfSha256 = validation.SourceNwfSha256;
        manifest.SourceModelSha256 = validation.ModelHashes;
        manifest.IsIncomplete = source?.IsComplete != true || validation.Warnings.Count > 0;
        snapshot.Warnings.AddRange(validation.Warnings);
        snapshot.Warnings.Add("Правила активны; production ML-модель не зарегистрирована. Проценты уверенности не вычисляются.");
        if (!validation.IsValid)
        {
            manifest.State = ClashAnalysisState.Failed;
            manifest.LastError = string.Join(Environment.NewLine, validation.Errors);
            manifest.UpdatedAtUtc = DateTime.UtcNow;
            if (!string.IsNullOrWhiteSpace(manifest.ProjectId) && !string.IsNullOrWhiteSpace(manifest.SourceRunId))
                _store.Create(snapshot, profile, configurationJson, sourceDirectory);
            throw new InvalidDataException(manifest.LastError + Environment.NewLine + "AnalysisRunId: " + analysisRunId);
        }
        _store.Create(snapshot, profile, configurationJson, sourceDirectory);
        return snapshot;
    }

    public ClashAnalysisSnapshot Complete(ClashAnalysisSnapshot snapshot, CoordinationTask task, ClashRunSnapshot source, string configurationJson,
        string sourceDirectory, ClashAnalysisProfile profile, AnalysisInputValidation validation, CancellationToken cancellationToken,
        AnalysisGeometrySnapshot geometry = null, RevitTopologySidecar topology = null, IShadowClassifier shadowClassifier = null,
        Action<ClashAnalysisRunManifest> progress = null)
    {
        if (snapshot?.Manifest == null) throw new ArgumentNullException(nameof(snapshot));
        profile = profile ?? PriorityPolicyResolver.DefaultProfile();
        snapshot.Warnings.Add(geometry == null
            ? "Геометрический снимок не передан; анализ работает в rule-only/diagnostic режиме без координат."
            : "Виртуальный Move использует снимок геометрии; исходные RVT/NWF/NWC не изменяются анализом.");
        if (topology != null && string.IsNullOrWhiteSpace(snapshot.Manifest.TopologySnapshotId))
        {
            snapshot.Manifest.TopologySnapshotId = _store.SaveTopology(topology, snapshot.Manifest.ProjectId, snapshot.Manifest.SourceRunId, snapshot.Manifest.AnalysisRunId);
            _store.Save(snapshot);
        }
        return Execute(snapshot, task, source, profile, validation, geometry, topology, shadowClassifier, cancellationToken, true, progress);
    }

    public ClashAnalysisSnapshot Resume(CoordinationTask task, ClashRunSnapshot source, string configurationJson,
        string sourceDirectory, string analysisRunId, ClashAnalysisProfile profile, CancellationToken cancellationToken,
        AnalysisGeometrySnapshot geometry = null, RevitTopologySidecar topology = null, IShadowClassifier shadowClassifier = null) =>
        ResumeWithProgress(task, source, configurationJson, sourceDirectory, analysisRunId, profile, cancellationToken, geometry, topology, shadowClassifier);

    public ClashAnalysisSnapshot ResumeWithProgress(CoordinationTask task, ClashRunSnapshot source, string configurationJson,
        string sourceDirectory, string analysisRunId, ClashAnalysisProfile profile, CancellationToken cancellationToken,
        AnalysisGeometrySnapshot geometry = null, RevitTopologySidecar topology = null, IShadowClassifier shadowClassifier = null,
        Action<ClashAnalysisRunManifest> progress = null)
    {
        if (!ClashAnalysisFeature.IsEnabled) throw new InvalidOperationException("Модуль анализа отключён feature flag NPLUGIN_CLASH_ANALYSIS.");
        var snapshot = _store.Load(task?.ProjectId ?? source?.ProjectId ?? "", source?.RunId ?? "", analysisRunId);
        var manifest = snapshot.Manifest;
        if (manifest.State != ClashAnalysisState.Cancelled && manifest.State != ClashAnalysisState.Failed)
            throw new InvalidOperationException("Возобновляются только Cancelled/Failed AnalysisRunId.");
        var storedProfile = _store.LoadProfile(manifest.ProjectId, manifest.SourceRunId, manifest.AnalysisRunId);
        profile = profile ?? storedProfile;
        if (!string.Equals(Json.SerializeCompact(profile), Json.SerializeCompact(storedProfile), StringComparison.Ordinal))
            throw new InvalidDataException("Профиль возобновления отличается от policy.snapshot.json. Создайте новый AnalysisRunId.");
        var validation = AnalysisInputValidator.Validate(task, source, configurationJson, sourceDirectory, storedProfile);
        if (!validation.IsValid) throw new InvalidDataException("Исходный пакет не прошёл повторную проверку: " + string.Join(" ", validation.Errors));
        if (manifest.SourceSnapshotSha256 != validation.SourceSnapshotSha256 || manifest.SourceConfigurationSha256 != validation.SourceConfigurationSha256 ||
            manifest.SourceNwfSha256 != validation.SourceNwfSha256 || !SameHashes(manifest.SourceModelSha256, validation.ModelHashes))
            throw new InvalidDataException("Исходные manifest/NWF/NWC изменились. Возобновление запрещено; создайте новый AnalysisRunId.");
        if (!string.IsNullOrWhiteSpace(manifest.TopologySnapshotId) && topology == null)
            throw new InvalidDataException("Для возобновления требуется исходный Revit sidecar.");
        if (!string.IsNullOrWhiteSpace(manifest.GeometrySnapshotId) && geometry == null)
            throw new InvalidDataException("Для возобновления требуется исходный геометрический снимок.");
        manifest.LastError = "";
        manifest.CompletedAtUtc = null;
        manifest.PublicationAllowed = false;
        manifest.IsIncomplete = manifest.IsIncomplete || source?.IsComplete != true || validation.Warnings.Count > 0;
        snapshot.Warnings.Add("Возобновление AnalysisRunId после повторной проверки исходных хешей и policy.snapshot.json.");
        _store.RecordResume(manifest, Environment.UserName);
        return Execute(snapshot, task, source, storedProfile, validation, geometry, topology, shadowClassifier, cancellationToken, false, progress);
    }

    private ClashAnalysisSnapshot Execute(ClashAnalysisSnapshot snapshot, CoordinationTask task, ClashRunSnapshot source,
        ClashAnalysisProfile profile, AnalysisInputValidation validation, AnalysisGeometrySnapshot geometry, RevitTopologySidecar topology,
        IShadowClassifier shadowClassifier, CancellationToken cancellationToken, bool reconcileHistory, Action<ClashAnalysisRunManifest> progress = null)
    {
        var manifest = snapshot.Manifest;
        try
        {
            Progress(snapshot, ClashAnalysisState.Extracting, "Нормализация результатов и идентичности", 15, progress);
            if (snapshot.Results.Count == 0)
            {
                snapshot.Results = ClashSnapshotNormalizer.Normalize(source, validation.Configuration, profile, cancellationToken);
                if (geometry != null)
                {
                    GeometrySnapshotMerger.Apply(snapshot, geometry);
                    if (topology != null) RevitTopologyMerger.Apply(snapshot, geometry, topology, validation.Configuration);
                    manifest.GeometryCachePath = _store.CacheGeometry(geometry, manifest.ProjectId, manifest.SourceRunId);
                }
                else if (topology != null) snapshot.Warnings.Add("Sidecar сохранён, но без mesh SnapshotId используется только как метаданные; Move не запускается.");
            }
            manifest.ResultCount = snapshot.Results.Count;
            manifest.PendingReviewCount = snapshot.Results.Count(item => item.Review.State == ReviewState.Pending || item.Review.State == ReviewState.Conflict);
            _store.Save(snapshot);

            if (snapshot.Groups.Count == 0 && snapshot.Results.Count > 0)
            {
                Progress(snapshot, ClashAnalysisState.Grouping, "Граф зависимостей и DBSCAN", 40, progress);
                snapshot.Groups = _groups.Build(snapshot.Results, profile.Grouping, cancellationToken);
                manifest.GroupCount = snapshot.Groups.Count;
            }

            Progress(snapshot, ClashAnalysisState.Classifying, "Правила, приоритеты и снимок признаков", 65, progress);
            for (var index = 0; index < snapshot.Results.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var result = snapshot.Results[index];
                result.Assessment = _rules.Classify(result.Record, profile);
                if (shadowClassifier != null) result.ShadowPrediction = shadowClassifier.Predict(manifest.ProjectId, result.Assessment.Features);
                if (index % 100 == 0)
                {
                    manifest.ProgressPercent = 65 + 25 * index / Math.Max(1, snapshot.Results.Count);
                    manifest.UpdatedAtUtc = DateTime.UtcNow;
                }
            }

            if (geometry != null && (profile.MoveSearch?.Enabled == true || profile.RerouteSearch?.Enabled == true || profile.AStarSearch?.Enabled == true))
            {
                Progress(snapshot, ClashAnalysisState.GeneratingCandidates, "Детерминированный Move и проверка всех соседей", 90, progress);
                var generator = new MoveCandidateGenerator();
                var reroutes = new LocalRerouteCandidateGenerator();
                foreach (var result in snapshot.Results)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var rerouteCandidates = profile.RerouteSearch?.Enabled == true
                        ? reroutes.Generate(result, geometry, profile, manifest.SourceSnapshotSha256, cancellationToken)
                        : new List<SolutionCandidate>();
                    var moveCandidates = profile.MoveSearch?.Enabled == true
                        ? generator.Generate(result, geometry, profile, manifest.SourceSnapshotSha256, cancellationToken)
                        : new List<SolutionCandidate>();
                    result.Candidates = rerouteCandidates.Concat(moveCandidates).ToList();
                    if (rerouteCandidates.Any(item => item.GeometryValidation == ProposalValidation.Approximate || item.GeometryValidation == ProposalValidation.VerifiedWithinSnapshot))
                        result.Assessment.Disposition = ClashDisposition.LocalReroute;
                    else if (moveCandidates.Any(item => item.GeometryValidation == ProposalValidation.Approximate || item.GeometryValidation == ProposalValidation.VerifiedWithinSnapshot))
                        result.Assessment.Disposition = ClashDisposition.Move;
                    if (profile.AStarSearch?.Enabled == true && !result.Candidates.Any(item => item.GeometryValidation == ProposalValidation.Approximate || item.GeometryValidation == ProposalValidation.VerifiedWithinSnapshot))
                    {
                        var gridCandidates = new GridRerouteCandidateGenerator().Generate(result, geometry, profile, manifest.SourceSnapshotSha256, cancellationToken);
                        result.Candidates.AddRange(gridCandidates);
                        if (gridCandidates.Any(item => item.GeometryValidation == ProposalValidation.Approximate))
                            result.Assessment.Disposition = ClashDisposition.LocalReroute;
                    }
                }
                manifest.State = ClashAnalysisState.ValidatingCandidates;
                manifest.CurrentStage = "Проверки геометрии, зазоров, соединений и ограничений завершены";
            }

            if (reconcileHistory) ReconcileHistory(snapshot);
            manifest.State = ClashAnalysisState.ReadyForReview;
            manifest.CurrentStage = "Готово к проверке координатором";
            manifest.ProgressPercent = 100;
            manifest.CompletedAtUtc = DateTime.UtcNow;
            manifest.UpdatedAtUtc = DateTime.UtcNow;
            manifest.PublicationAllowed = !manifest.IsIncomplete;
            _store.Save(snapshot);
            ClashAnalysisReportWriter.Write(snapshot, Path.Combine(_store.RunDirectory(manifest.ProjectId, manifest.SourceRunId, manifest.AnalysisRunId), "report"));
            return snapshot;
        }
        catch (OperationCanceledException)
        {
            manifest.State = ClashAnalysisState.Cancelled;
            manifest.CurrentStage = "Отменено на безопасной контрольной точке: " + manifest.CurrentStage;
            manifest.LastError = "Анализ отменён; частичные результаты помечены незавершёнными.";
            manifest.PublicationAllowed = false;
            _store.Save(snapshot);
            throw;
        }
        catch (Exception ex)
        {
            manifest.State = ClashAnalysisState.Failed;
            manifest.LastError = ex.Message;
            manifest.PublicationAllowed = false;
            manifest.UpdatedAtUtc = DateTime.UtcNow;
            _store.Save(snapshot);
            throw;
        }
    }

    private void ReconcileHistory(ClashAnalysisSnapshot snapshot)
    {
        var candidates = _store.ListAll(snapshot.Manifest.ProjectId)
            .Where(item => item.AnalysisRunId != snapshot.Manifest.AnalysisRunId && item.ClashTaskId == snapshot.Manifest.ClashTaskId &&
                item.CreatedAtUtc < snapshot.Manifest.CreatedAtUtc)
            .OrderByDescending(item => item.CreatedAtUtc).Take(10);
        foreach (var manifest in candidates)
        {
            var previous = _store.Load(manifest.ProjectId, manifest.SourceRunId, manifest.AnalysisRunId);
            var records = new ExceptionReconciliationService().Reconcile(snapshot, previous);
            var resolutions = new ResolutionReconciliationService().Reconcile(snapshot, previous);
            if (records.Count > 0) _store.SaveReconciliation(snapshot.Manifest, records);
            if (resolutions.Count > 0) _store.SaveResolutionReconciliation(snapshot.Manifest, resolutions);
            if (records.Count > 0 || resolutions.Count > 0) break;
        }
        snapshot.Manifest.PendingReviewCount = snapshot.Results.Count(item => item.Review.State == ReviewState.Pending || item.Review.State == ReviewState.Conflict);
    }

    private void Progress(ClashAnalysisSnapshot snapshot, ClashAnalysisState state, string stage, int percent,
        Action<ClashAnalysisRunManifest> progress)
    {
        snapshot.Manifest.State = state;
        snapshot.Manifest.CurrentStage = stage;
        snapshot.Manifest.ProgressPercent = percent;
        snapshot.Manifest.UpdatedAtUtc = DateTime.UtcNow;
        _store.SaveProgress(snapshot.Manifest);
        progress?.Invoke(snapshot.Manifest);
    }

    private static bool SameHashes(IDictionary<string, string> left, IDictionary<string, string> right) =>
        left.Count == right.Count && left.All(item => right.TryGetValue(item.Key, out var value) && item.Value == value);

    private static string NewRunId() => "A" + DateTime.UtcNow.ToString("yyyyMMddHHmmss") + Guid.NewGuid().ToString("N").Substring(0, 6);
}
