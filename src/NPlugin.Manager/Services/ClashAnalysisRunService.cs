using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NPlugin.Core;
using NPlugin.Core.ClashAnalysis;
using NPlugin.Core.Coordination;
using NPlugin.ClashAnalysis.ML;
using NPlugin.ClashAnalysis.Reporting;

namespace NPlugin.Manager.Services;

public sealed class ClashAnalysisRunService
{
    private readonly CoordinationTaskStore _tasks;
    private readonly NavisworksDetector _detector;
    private readonly NavisworksProcessAdapter _adapter;
    private readonly IShadowClassifier _shadow;

    public ClashAnalysisRunService(CoordinationTaskStore tasks = null, NavisworksDetector detector = null, NavisworksProcessAdapter adapter = null,
        IShadowClassifier shadow = null)
    {
        _tasks = tasks ?? CoordinationTaskStore.Default;
        _detector = detector ?? new NavisworksDetector();
        _adapter = adapter ?? new NavisworksProcessAdapter();
        _shadow = shadow ?? new MlNetShadowClassifier(new LocalModelRegistry(LocalModelRegistry.DefaultRoot));
    }

    public List<ClashRunSnapshot> Sources(CoordinationTask task) => CoordinationStorage.ReadHistory(task)
        .Where(run => run.FinishedAtUtc.HasValue).OrderByDescending(run => run.StartedAtUtc).ToList();

    public async Task<ClashAnalysisSnapshot> RunAsync(CoordinationTask task, string sourceRunId, ClashAnalysisProfile profile,
        CancellationToken cancellationToken, RevitTopologySidecar topology = null, IProgress<ClashAnalysisRunManifest> progress = null)
    {
        if (task == null) throw new ArgumentNullException(nameof(task));
        var source = ResolveSource(task, sourceRunId);
        var root = ResolveStoreRoot(task, source.RunId);
        var directory = AnalysisInputValidator.FindSourceDirectory(root, task.ProjectId, source.RunId);
        var configurationPath = Path.Combine(directory, "configuration.json");
        var configuration = File.Exists(configurationPath) ? File.ReadAllText(configurationPath) : "";
        profile = profile ?? PriorityPolicyResolver.DefaultProfile();
        var store = new ClashAnalysisStore(root);
        var service = new ClashAnalysisService(store);
        var prepared = service.Begin(task, source, configuration, directory, profile, out var validation);
        try
        {
            using (var lease = await HeavyWorkGate.AcquireAsync(cancellationToken))
            {
                var geometry = RequiresGeometry(profile) && source.IsComplete
                    ? await LoadGeometry(task, source, root, directory, configuration, cancellationToken)
                    : null;
                return await Task.Run(() =>
                {
                    var snapshot = service.Complete(prepared, task, source, configuration, directory, profile, validation,
                        cancellationToken, geometry, topology, _shadow, manifest => progress?.Report(manifest));
                    WriteExtendedReports(root, snapshot);
                    return snapshot;
                }, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            ClashAnalysisRunFailure.Save(store, prepared, ClashAnalysisState.Cancelled, "Анализ отменён до завершения извлечения/вычислений.");
            throw;
        }
        catch (Exception ex)
        {
            ClashAnalysisRunFailure.Save(store, prepared, ClashAnalysisState.Failed, ex.Message);
            throw;
        }
    }

    public async Task<ClashAnalysisSnapshot> ResumeAsync(CoordinationTask task, string sourceRunId, CancellationToken cancellationToken,
        RevitTopologySidecar topology = null, IProgress<ClashAnalysisRunManifest> progress = null)
    {
        if (task == null) throw new ArgumentNullException(nameof(task));
        var source = ResolveSource(task, sourceRunId);
        var root = ResolveStoreRoot(task, source.RunId);
        var store = new ClashAnalysisStore(root);
        var manifest = store.List(task.ProjectId, source.RunId)
            .Where(item => item.State == ClashAnalysisState.Cancelled || item.State == ClashAnalysisState.Failed)
            .OrderByDescending(item => item.CreatedAtUtc).FirstOrDefault();
        if (manifest == null) throw new InvalidOperationException("Для исходного RunId нет Cancelled/Failed анализа для возобновления.");
        var profile = store.LoadProfile(task.ProjectId, source.RunId, manifest.AnalysisRunId);
        var directory = AnalysisInputValidator.FindSourceDirectory(root, task.ProjectId, source.RunId);
        var configurationPath = Path.Combine(directory, "configuration.json");
        var configuration = File.Exists(configurationPath) ? File.ReadAllText(configurationPath) : "";
        var prepared = store.Load(task.ProjectId, source.RunId, manifest.AnalysisRunId);
        try
        {
            using (var lease = await HeavyWorkGate.AcquireAsync(cancellationToken))
            {
                var geometry = !string.IsNullOrWhiteSpace(manifest.GeometrySnapshotId)
                    ? new GeometrySnapshotStore(root).Load(task.ProjectId, source.RunId, manifest.GeometrySnapshotId, manifest.SourceNwfSha256)
                    : RequiresGeometry(profile) && source.IsComplete
                        ? await LoadGeometry(task, source, root, directory, configuration, cancellationToken) : null;
                topology = topology ?? store.LoadTopology(task.ProjectId, source.RunId, manifest.AnalysisRunId);
                return await Task.Run(() =>
                {
                    var snapshot = new ClashAnalysisService(store).ResumeWithProgress(task, source, configuration, directory, manifest.AnalysisRunId,
                        profile, cancellationToken, geometry, topology, _shadow, manifest => progress?.Report(manifest));
                    WriteExtendedReports(root, snapshot);
                    return snapshot;
                }, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            ClashAnalysisRunFailure.Save(store, prepared, ClashAnalysisState.Cancelled, "Возобновление отменено до завершения извлечения/вычислений.");
            throw;
        }
        catch (Exception ex)
        {
            ClashAnalysisRunFailure.Save(store, prepared, ClashAnalysisState.Failed, ex.Message);
            throw;
        }
    }

    public ClashAnalysisSnapshot Load(CoordinationTask task, string sourceRunId, string analysisRunId, bool reconcile = true)
    {
        var root = ResolveStoreRoot(task, sourceRunId);
        var store = new ClashAnalysisStore(root);
        var snapshot = store.Load(task.ProjectId, sourceRunId, analysisRunId);
        if (!reconcile || snapshot.Manifest.State == ClashAnalysisState.Stale || snapshot.Manifest.State == ClashAnalysisState.Failed ||
            snapshot.Manifest.State == ClashAnalysisState.Cancelled) return snapshot;
        var source = ResolveSource(task, sourceRunId);
        var sourceDirectory = AnalysisInputValidator.FindSourceDirectory(root, task.ProjectId, sourceRunId);
        var sourceManifest = Path.Combine(sourceDirectory, "manifest.json");
        var latest = Sources(task).FirstOrDefault(run => run.IsComplete);
        var reason = "";
        if (!string.IsNullOrWhiteSpace(snapshot.Manifest.SourceSnapshotSha256) &&
            (!File.Exists(sourceManifest) || ClashAnalysisHash.File(sourceManifest) != snapshot.Manifest.SourceSnapshotSha256))
            reason = "Манифест исходного RunId отсутствует или изменился.";
        else if (latest != null && latest.RunId != sourceRunId && latest.StartedAtUtc > source.StartedAtUtc)
            reason = "Для задачи зафиксирован более новый успешный RunId: " + latest.RunId + ". Решения требуют перепроверки.";
        if (reason.Length > 0)
        {
            store.MarkStale(task.ProjectId, sourceRunId, analysisRunId, reason);
            snapshot = store.Load(task.ProjectId, sourceRunId, analysisRunId);
        }
        return snapshot;
    }

    public ClashAnalysisSnapshot Latest(CoordinationTask task, string sourceRunId)
    {
        var root = ResolveStoreRoot(task, sourceRunId);
        var manifests = new ClashAnalysisStore(root).List(task.ProjectId, sourceRunId);
        var manifest = manifests.Where(item => item.State != ClashAnalysisState.Failed && item.State != ClashAnalysisState.Cancelled)
            .OrderByDescending(item => item.CreatedAtUtc).FirstOrDefault() ?? manifests.OrderByDescending(item => item.CreatedAtUtc).FirstOrDefault();
        return manifest == null ? null : Load(task, sourceRunId, manifest.AnalysisRunId);
    }

    public string Export(CoordinationTask task, ClashAnalysisSnapshot snapshot)
    {
        if (snapshot.ContentMode == "JsonlReference" && snapshot.Results.Count == 0)
            snapshot = Load(task, snapshot.Manifest.SourceRunId, snapshot.Manifest.AnalysisRunId, reconcile: false);
        var root = ResolveStoreRoot(task, snapshot.Manifest.SourceRunId);
        var directory = Path.Combine(new ClashAnalysisStore(root).RunDirectory(snapshot.Manifest.ProjectId,
            snapshot.Manifest.SourceRunId, snapshot.Manifest.AnalysisRunId), "report");
        ClashAnalysisReportWriter.Write(snapshot, directory);
        ClashAnalysisWorkbookWriter.Write(snapshot, directory);
        ClashAnalysisBcfWriter.Write(snapshot, directory);
        return directory;
    }

    private static void WriteExtendedReports(string root, ClashAnalysisSnapshot snapshot)
    {
        var directory = Path.Combine(new ClashAnalysisStore(root).RunDirectory(snapshot.Manifest.ProjectId,
            snapshot.Manifest.SourceRunId, snapshot.Manifest.AnalysisRunId), "report");
        ClashAnalysisWorkbookWriter.Write(snapshot, directory);
        ClashAnalysisBcfWriter.Write(snapshot, directory);
    }

    public ClashAnalysisStore Store(CoordinationTask task, string sourceRunId) => new ClashAnalysisStore(ResolveStoreRoot(task, sourceRunId));

    public AnalysisGeometrySnapshot CachedGeometry(CoordinationTask task, ClashAnalysisSnapshot snapshot)
    {
        if (string.IsNullOrWhiteSpace(snapshot?.Manifest?.GeometrySnapshotId)) throw new InvalidDataException("AnalysisRunId не содержит снимок геометрии.");
        var root = ResolveStoreRoot(task, snapshot.Manifest.SourceRunId);
        return new GeometrySnapshotStore(root).Load(snapshot.Manifest.ProjectId, snapshot.Manifest.SourceRunId,
            snapshot.Manifest.GeometrySnapshotId, snapshot.Manifest.SourceNwfSha256);
    }

    public ClashRunSnapshot CurrentCompleteSource(CoordinationTask task, string sourceRunId)
    {
        var source = ResolveSource(task, sourceRunId);
        var latest = Sources(task).FirstOrDefault(run => run.IsComplete);
        if (!source.IsComplete || latest == null || latest.RunId != sourceRunId ||
            (!string.IsNullOrWhiteSpace(task.LastRunId) && task.LastRunId != sourceRunId))
            throw new InvalidDataException("Исходный RunId больше не является последним полным прогоном. Повторите поиск и анализ перед публикацией.");
        return source;
    }

    public string WorkingNwf(CoordinationTask task, ClashRunSnapshot source)
    {
        var path = source.Artifacts.FirstOrDefault(item => item.Kind == "WorkingNWF")?.Path ?? task.WorkingNwfPath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) throw new FileNotFoundException("Актуальный рабочий NWF не найден. Для старого пакета без WorkingNWF выполните новый поиск.", path);
        if (string.IsNullOrWhiteSpace(task.WorkingNwfPath) || !string.Equals(Path.GetFullPath(path), Path.GetFullPath(task.WorkingNwfPath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("WorkingNWF не совпадает с рабочим файлом задачи; архивный NWF не перезаписывается.");
        return path;
    }

    private static bool RequiresGeometry(ClashAnalysisProfile profile) => profile?.MoveSearch?.Enabled == true ||
        profile?.RerouteSearch?.Enabled == true || profile?.AStarSearch?.Enabled == true;

    private async Task<AnalysisGeometrySnapshot> LoadGeometry(CoordinationTask task, ClashRunSnapshot source, string root,
        string sourceDirectory, string configurationJson, CancellationToken cancellationToken)
    {
        var artifact = source.Artifacts.FirstOrDefault(item => item.Kind == "NWF" && File.Exists(item.Path));
        if (artifact == null) return null;
        var nwfHash = ClashAnalysisHash.File(artifact.Path);
        var store = new GeometrySnapshotStore(root);
        var defaults = new NavisworksAdapterRequest();
        var snapshotId = GeometrySnapshotStore.CreateSnapshotId(nwfHash, new AnalysisGeometrySnapshot().ExtractorVersion,
            defaults.GeometryTriangleLimitPerElement, defaults.GeometryTriangleLimitTotal);
        var cached = store.Load(task.ProjectId, source.RunId, snapshotId, nwfHash);
        if (cached != null) return cached;

        var configuration = Json.Deserialize<CoordinationTask>(configurationJson);
        var models = configuration?.Models?.Where(model => model.Selected).ToList() ?? new List<CoordinationModel>();
        var installation = _detector.DetectManage().FirstOrDefault(item => item.Version == task.NavisworksVersion);
        if (installation == null) throw new InvalidOperationException("Manage для извлечения геометрии недоступен: " + task.NavisworksVersion);
        var directory = Path.Combine(sourceDirectory, "Analysis", "geometry-extraction", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var request = new NavisworksAdapterRequest
        {
            RunId = "GEO-" + Guid.NewGuid().ToString("N").Substring(0, 12),
            ProjectId = task.ProjectId,
            Operation = "ExtractAnalysisGeometry",
            OutputDirectory = directory,
            WorkingNwfPath = artifact.Path,
            ExpectedNwfSha256 = nwfHash,
            AnalysisJsonPath = Path.Combine(directory, "geometry.json"),
            NwcFiles = models.Select(model => model.NwcPath).ToList(),
            ModelIds = models.Select(model => model.ModelId).ToList(),
            ModelRepresentationIds = models.Select(model => model.RepresentationId).ToList(),
            ModelSections = models.Select(model => model.SectionCode).ToList(),
        };
        var response = await _adapter.ExecuteAsync(request, installation, cancellationToken);
        var snapshot = Json.Deserialize<AnalysisGeometrySnapshot>(File.ReadAllText(response.AnalysisJsonPath));
        if (snapshot == null || snapshot.SourceNwfSha256 != nwfHash || snapshot.SnapshotId != snapshotId)
            throw new InvalidDataException("Ответ геометрии не соответствует исходному NWF или SnapshotId.");
        store.Save(snapshot, task.ProjectId, source.RunId);
        return snapshot;
    }

    private ClashRunSnapshot ResolveSource(CoordinationTask task, string sourceRunId)
    {
        var sources = Sources(task);
        var matches = string.IsNullOrWhiteSpace(sourceRunId) ? sources.Where(run => run.IsComplete).Take(2).ToList() : sources.Where(run => run.RunId == sourceRunId).ToList();
        if (matches.Count != 1) throw new InvalidDataException(string.IsNullOrWhiteSpace(sourceRunId)
            ? "Нет однозначного успешного RunId. Выполните этап «Поиск коллизий» или выберите прогон явно."
            : "Исходный RunId не найден или неоднозначен: " + sourceRunId);
        return matches[0];
    }

    private static string ResolveStoreRoot(CoordinationTask task, string sourceRunId)
    {
        var roots = new[] { CoordinationStorage.ServiceRoot(task), Path.GetFullPath(task.ReportsRoot) }.Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
            if (File.Exists(Path.Combine(root, "_History", task.ProjectId, sourceRunId, "manifest.json"))) return root;
        throw new FileNotFoundException("Манифест исходного RunId не найден в проверенных корнях истории.", sourceRunId);
    }
}
