using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NPlugin.Core;
using NPlugin.Core.Clash;
using NPlugin.Core.Coordination;
using NPlugin.Core.Exporting;
using NPlugin.Core.Remote;
using NPlugin.UI.ViewModels;

namespace NPlugin.Manager.Services;

public sealed class CoordinationRunService
{
    private readonly CoordinationTaskStore _store;
    private readonly DesktopExportTemplateProvider _templates;
    private readonly NavisworksDetector _detector;
    private readonly NavisworksProcessAdapter _adapter;
    private readonly RevitBridgeClient _bridge;

    public CoordinationRunService(CoordinationTaskStore store = null, DesktopExportTemplateProvider templates = null,
        NavisworksDetector detector = null, NavisworksProcessAdapter adapter = null, RevitBridgeClient bridge = null)
    {
        _store = store ?? CoordinationTaskStore.Default;
        _templates = templates ?? new DesktopExportTemplateProvider();
        _detector = detector ?? new NavisworksDetector();
        _adapter = adapter ?? new NavisworksProcessAdapter();
        _bridge = bridge ?? new RevitBridgeClient();
    }

    public async Task<NavisworksAdapterResponse> RunAsync(CoordinationTask task, CancellationToken cancellationToken)
    {
        if (task == null) throw new ArgumentNullException(nameof(task));
        ValidateTask(task);
        var runId = NewRunId();
        task.LastRunId = runId;
        task.State = CoordinationTaskState.Running;
        task.StartedAtUtc = DateTime.UtcNow;
        task.FinishedAtUtc = null;
        task.LastError = "";
        _store.Save(task);
        try
        {
            using (var lease = await HeavyWorkGate.AcquireAsync(cancellationToken))
            {
                var installation = Installation(task.NavisworksVersion);
                var runDirectory = RunDirectory(task, runId);
                Directory.CreateDirectory(runDirectory);
                UpdateProgress(task, 5, "Валидация", "");
                var selectedModels = await PrepareNwcAsync(task, runId, installation, lease.Token, cancellationToken);
                UpdateProgress(task, 35, "Сборка", selectedModels.Count + " NWC");
                var request = BuildRequest(task, selectedModels, runId, runDirectory, "RunPlan");
                request.ContinueExistingNwf = File.Exists(task.WorkingNwfPath);
                if (request.ContinueExistingNwf)
                    File.Copy(task.WorkingNwfPath, task.WorkingNwfPath + ".before-" + runId + ".bak", true);
                if (request.Tests.Count == 0) throw new InvalidDataException("После пропуска зависимых пар не осталось проверок.");
                UpdateProgress(task, 45, "Расчёт в Manage", $"Проверок в задании: {request.Tests.Count}; выполненные единицы будут зафиксированы после ответа адаптера.");
                var response = await _adapter.ExecuteAsync(request, installation, cancellationToken);
                UpdateProgress(task, 85, "Сохранение и отчёты", "");
                var snapshot = CreateSnapshot(task, runId, response, request.Tests);
                var history = new RunHistoryStore(task.ReportsRoot).Write(snapshot, _store.CreateImmutableSnapshot(task),
                    new Dictionary<string, string>
                    {
                        ["adapter-response.json"] = File.ReadAllText(Path.Combine(runDirectory, "adapter-response.json")),
                        ["exchange.xml"] = File.ReadAllText(response.ExchangeXmlPath),
                    });
                WriteBusinessHtmlReport(task, snapshot, runDirectory);
                task.NwdPath = response.PublishedNwdPath;
                task.WorkingNwfPath = response.WorkingNwfPath;
                task.State = snapshot.IsComplete ? CoordinationTaskState.Completed : CoordinationTaskState.PartiallyCompleted;
                task.ResultSummary = $"Результатов: {snapshot.Results.Count}; групп: {snapshot.GroupCount}; история: {(history.PendingSynchronization ? "ожидает синхронизации" : "записана")}";
                task.ProgressPercent = 100;
                task.CurrentStage = "Завершено";
                task.Schedule.LastRunAt = DateTime.UtcNow;
                return response;
            }
        }
        catch (OperationCanceledException)
        {
            task.State = CoordinationTaskState.Canceled;
            task.LastError = "Отменено на безопасной границе операции.";
            throw;
        }
        catch (Exception ex)
        {
            task.State = CoordinationTaskState.Failed;
            task.LastError = ex.Message;
            Log.Error("Coordination run " + runId + ": " + ex);
            throw;
        }
        finally
        {
            task.FinishedAtUtc = DateTime.UtcNow;
            _store.Save(task);
        }
    }

    public async Task<List<NwcModelAnalysis>> AnalyzeAsync(CoordinationTask task, CancellationToken cancellationToken)
    {
        ValidateTask(task, analysisOnly: true);
        var runId = NewRunId() + "-analysis";
        task.State = CoordinationTaskState.Running;
        task.CurrentStage = "Анализ NWC";
        _store.Save(task);
        try
        {
            using (var lease = await HeavyWorkGate.AcquireAsync(cancellationToken))
            {
                var installation = Installation(task.NavisworksVersion);
                var runDirectory = RunDirectory(task, runId);
                Directory.CreateDirectory(runDirectory);
                var models = await PrepareNwcAsync(task, runId, installation, lease.Token, cancellationToken);
                var request = BuildRequest(task, models, runId, runDirectory, "AnalyzeNwc");
                request.AnalysisJsonPath = Path.Combine(runDirectory, "nwc-analysis.json");
                var response = await _adapter.ExecuteAsync(request, installation, cancellationToken);
                var analyses = Json.Deserialize<List<NwcModelAnalysis>>(File.ReadAllText(response.AnalysisJsonPath));
                foreach (var analysis in analyses)
                {
                    var model = task.Models.FirstOrDefault(item => item.Selected && item.ModelId == analysis.ModelId);
                    if (model != null) model.AnalyzedElementCount = analysis.Elements.Count;
                }
                task.State = CoordinationTaskState.RequiresDecision;
                task.ResultSummary = "Анализ NWC готов. Утвердите категории и новые значения параметров.";
                return analyses;
            }
        }
        catch (Exception ex)
        {
            task.State = CoordinationTaskState.Failed;
            task.LastError = ex.Message;
            throw;
        }
        finally
        {
            _store.Save(task);
        }
    }

    private async Task<List<CoordinationModel>> PrepareNwcAsync(CoordinationTask task, string runId,
        NavisworksInstallation installation, string ownerToken, CancellationToken cancellationToken)
    {
        var selected = task.Models.Where(model => model.Selected).ToList();
        if (task.UseVerifiedNwcSet)
        {
            foreach (var model in selected)
            {
                if (!File.Exists(model.NwcPath)) throw new FileNotFoundException("Проверенный NWC недоступен: " + model.DisplayName, model.NwcPath);
                if (string.IsNullOrWhiteSpace(model.NwcSha256)) throw new InvalidDataException("NWC не проверен: отсутствует SHA-256 для " + model.DisplayName);
                var actual = HashFile(model.NwcPath);
                if (!string.Equals(actual, model.NwcSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("NWC изменился после проверки и не будет использован: " + model.DisplayName);
            }
            return selected;
        }

        UpdateProgress(task, 10, "Экспорт NWC", "Проверка Revit");
        var template = _templates.GetTemplates().FirstOrDefault(item => item.Id == task.ExportTemplateId && item.Version == task.ExportTemplateVersion);
        if (template == null) throw new InvalidDataException("Исходный шаблон экспорта не найден.");
        if (!_detector.IsExporterAvailable(template.RevitVersion))
            throw new InvalidOperationException("Для Revit " + template.RevitVersion + " не найден Navisworks Exporters. Установите экспортёр или выберите проверенный NWC-комплект.");
        var exportDirectory = Path.Combine(task.ReportsRoot, "_Workspace", task.TaskId, "NWC");
        Directory.CreateDirectory(exportDirectory);
        var request = _templates.BuildRequest(task, runId, exportDirectory, ownerToken);
        await _bridge.EnsureRevitReadyAsync(template.RevitVersion, TimeSpan.FromSeconds(120), cancellationToken);
        var result = await _bridge.ExecuteAsync(request, item => UpdateProgress(task, 15, "Экспорт NWC", Path.GetFileName(item.ModelPath)), cancellationToken);
        foreach (var model in selected) model.NwcPath = "";
        foreach (var item in result.Items.Where(item => item.Outcome == ExportItemOutcome.Succeeded && item.Format == ModelExportFormats.Nwc))
        {
            foreach (var file in item.OutputFiles)
            {
                var path = Path.IsPathRooted(file) ? file : Path.Combine(exportDirectory, file);
                if (!File.Exists(path)) throw new FileNotFoundException("Revit сообщил об успехе, но свежий NWC не найден.", path);
                var candidates = selected.Where(model => model.ModelId == item.ModelId).ToList();
                var model = candidates.FirstOrDefault(itemModel => string.Equals(Path.GetFileNameWithoutExtension(path), itemModel.DisplayName, StringComparison.OrdinalIgnoreCase)) ?? candidates.FirstOrDefault();
                if (model == null) continue;
                model.NwcPath = path;
                model.NwcSha256 = HashFile(path);
                model.ExportedAtUtc = DateTime.UtcNow;
                model.ExporterVersion = template.RevitVersion;
                model.FreshnessUnknown = true;
            }
        }
        var missing = selected.Where(model => string.IsNullOrWhiteSpace(model.NwcPath)).ToList();
        if (missing.Count > 0 && !task.AllowPartialRun)
            throw new InvalidDataException("Не выгружены модели: " + string.Join(", ", missing.Select(model => model.DisplayName)));
        return selected.Where(model => !string.IsNullOrWhiteSpace(model.NwcPath)).ToList();
    }

    private NavisworksAdapterRequest BuildRequest(CoordinationTask task, IList<CoordinationModel> models, string runId,
        string runDirectory, string operation)
    {
        var workspace = Path.Combine(task.ReportsRoot, "_Workspace", task.TaskId);
        Directory.CreateDirectory(workspace);
        if (string.IsNullOrWhiteSpace(task.WorkingNwfPath)) task.WorkingNwfPath = Path.Combine(workspace, "Working.nwf");
        if (string.IsNullOrWhiteSpace(task.NwdPath)) task.NwdPath = Path.Combine(runDirectory, "Published.nwd");
        var request = new NavisworksAdapterRequest
        {
            RunId = runId,
            ProjectId = task.ProjectId,
            SourceRevision = models.Select(model => model.SourceRevision).FirstOrDefault(revision => !string.IsNullOrWhiteSpace(revision)) ?? "",
            Operation = operation,
            OutputDirectory = runDirectory,
            WorkingNwfPath = task.WorkingNwfPath,
            PublishedNwdPath = task.PublishNwd && operation == "RunPlan" ? Path.Combine(runDirectory, "Published.nwd") : "",
            ExchangeXmlPath = Path.Combine(runDirectory, "Clashes.xml"),
            NwcFiles = models.Select(model => model.NwcPath).ToList(),
            ModelIds = models.Select(model => model.ModelId).ToList(),
            ModelSections = models.Select(model => model.SectionCode).ToList(),
            UpdatedModelIndex = -1,
        };
        if (operation != "RunPlan") return request;
        request.Grouping = task.GroupingEnabled ? task.Grouping : null;
        request.ParameterPropertyMap = task.ParameterPropertyMap;
        foreach (var test in task.Tests.Where(test => test.State != ClashPlanState.Excluded))
        {
            var a = ModelIndices(test.SideA, models);
            var b = ModelIndices(test.SideB, models);
            if (a.Count == 0 || b.Count == 0)
            {
                if (task.AllowPartialRun) continue;
                throw new InvalidDataException("Модель стороны проверки отсутствует: " + test.DisplayName);
            }
            var mapped = new NavisworksAdapterTest
            {
                TestId = test.TestId,
                Exclusions = (task.ExclusionRules ?? new List<ExclusionRule>()).Where(rule => rule.IsEnabled &&
                    (string.IsNullOrWhiteSpace(rule.TestId) || rule.TestId == test.TestId) &&
                    (rule.IsCriticalPair || (rule.AppliesToKinds?.Contains(test.Kind) ?? false))).ToList(),
                DisplayName = test.DisplayName,
                Type = ClashKindInfo.ApiName(test.Kind),
                ToleranceMeters = test.Tolerance.ToMeters(),
                SelectionAModelIndices = a,
                SelectionBModelIndices = b,
                SelectionAModelIndex = a[0],
                SelectionBModelIndex = b[0],
                SelfIntersect = test.LeftRowId == test.RightRowId,
                Frozen = test.State == ClashPlanState.Frozen,
                SelectionAStableCategoryId = test.SideA.StableCategoryId ?? "",
                SelectionBStableCategoryId = test.SideB.StableCategoryId ?? "",
                SelectionAParameterValue = test.SideA.ParameterValue ?? "",
                SelectionBParameterValue = test.SideB.ParameterValue ?? "",
            };
            if (!string.IsNullOrWhiteSpace(test.SideA.ParameterGuid))
                mapped.SelectionAParameterPropertyId = PropertyMap(task, test.SideA.ParameterGuid);
            if (!string.IsNullOrWhiteSpace(test.SideB.ParameterGuid))
                mapped.SelectionBParameterPropertyId = PropertyMap(task, test.SideB.ParameterGuid);
            request.Tests.Add(mapped);
        }
        return request;
    }

    private static List<int> ModelIndices(ClashSide side, IList<CoordinationModel> models)
    {
        var identities = side.MergedModelIds != null && side.MergedModelIds.Count > 0
            ? side.MergedModelIds
            : new List<string> { !string.IsNullOrWhiteSpace(side.RepresentationId) ? side.RepresentationId : side.ModelId };
        var result = new List<int>();
        foreach (var identity in identities)
        {
            var index = models.ToList().FindIndex(model => model.RepresentationId == identity || model.ModelId == identity);
            if (index >= 0 && !result.Contains(index)) result.Add(index);
        }
        return result;
    }

    private static string PropertyMap(CoordinationTask task, string guid)
    {
        if (task.ParameterPropertyMap != null && task.ParameterPropertyMap.TryGetValue(guid, out var property) && !string.IsNullOrWhiteSpace(property)) return property;
        throw new InvalidDataException("Для GUID параметра нет подтверждённой карты свойства NWC: " + guid);
    }

    private ClashRunSnapshot CreateSnapshot(CoordinationTask task, string runId, NavisworksAdapterResponse response,
        IList<NavisworksAdapterTest> executedTests)
    {
        var report = NavisworksClashReportReader.Load(response.ExchangeXmlPath);
        var snapshot = new ClashRunSnapshot
        {
            ProjectId = task.ProjectId,
            TaskId = task.TaskId,
            RunId = runId,
            StartedAtUtc = task.StartedAtUtc ?? DateTime.UtcNow,
            FinishedAtUtc = DateTime.UtcNow,
            IsComplete = executedTests.Count(test => !test.Frozen) == task.Tests.Count(test => test.State == ClashPlanState.Active),
            ConfigurationFingerprint = HashText(Json.Serialize(executedTests)),
            GroupCount = response.Tests.Sum(test => test.GroupCount),
            UniqueCheckedElements = task.Models.Where(model => model.Selected).Sum(model => model.AnalyzedElementCount),
        };
        foreach (var test in task.Tests.Where(test => test.State != ClashPlanState.Excluded))
        {
            var executed = executedTests.Any(item => item.TestId == test.TestId && !item.Frozen);
            snapshot.Tests.Add(new ClashTestRunRecord
            {
                TestId = test.TestId,
                State = executed ? "Executed" : test.State == ClashPlanState.Frozen ? "Frozen" : "Skipped",
                CoverageConfirmed = executed,
                ConfigurationFingerprint = HashText(Json.Serialize(executedTests.FirstOrDefault(item => item.TestId == test.TestId))),
            });
        }
        foreach (var test in report.Tests)
        {
            var planned = task.Tests.FirstOrDefault(item => item.DisplayName == test.Name);
            foreach (var result in test.Results)
            {
                snapshot.Results.Add(new ClashResultRecord
                {
                    ProjectId = task.ProjectId,
                    RunId = runId,
                    TestId = planned?.TestId ?? test.Name,
                    ResultId = string.IsNullOrWhiteSpace(result.Guid) ? test.Name + ":" + result.Name : result.Guid,
                    NativeGuid = result.Guid ?? "",
                    Status = NativeClashStatusInfo.Parse(string.IsNullOrWhiteSpace(result.Status) ? "New" : result.Status),
                    Kind = planned?.Kind ?? ClashKind.Hard,
                    ElementA = Identity(result.Objects.ElementAtOrDefault(0)),
                    ElementB = Identity(result.Objects.ElementAtOrDefault(1)),
                    GroupId = result.GroupName ?? "",
                    Point = result.PointXFeet.HasValue ? new ClashPointMeters
                    {
                        X = result.PointXFeet.Value * 0.3048,
                        Y = result.PointYFeet.Value * 0.3048,
                        Z = result.PointZFeet.Value * 0.3048,
                    } : null,
                    DistanceMeters = result.Distance,
                });
            }
        }
        if (snapshot.UniqueCheckedElements == 0)
            snapshot.UniqueCheckedElements = snapshot.Results.SelectMany(result => new[] { result.ElementA.StableKey(), result.ElementB.StableKey() }).Distinct().Count();
        snapshot.Artifacts.Add(new RunArtifact { Kind = "NWF", Path = response.WorkingNwfPath });
        snapshot.Artifacts.Add(new RunArtifact { Kind = "NWD", Path = response.PublishedNwdPath });
        snapshot.Artifacts.Add(new RunArtifact { Kind = "XML", Path = response.ExchangeXmlPath });
        return snapshot;
    }

    private static ClashElementIdentity Identity(NavisworksClashObject item)
    {
        if (item == null) return new ClashElementIdentity();
        return new ClashElementIdentity
        {
            ModelId = ModelIdentity.HashPath(string.IsNullOrWhiteSpace(item.ModelPath) ? item.ModelName : item.ModelPath),
            ElementId = item.ElementId,
            DisplayName = item.ItemName ?? "",
        };
    }

    private static void WriteBusinessHtmlReport(CoordinationTask task, ClashRunSnapshot snapshot, string directory)
    {
        var open = snapshot.Results.Count(result => NativeClashStatusInfo.IsOpen(result.Status));
        var html = "<!doctype html><html lang='ru'><meta charset='utf-8'><title>Сводка коллизий</title>" +
                   "<style>body{font-family:Segoe UI;margin:32px}table{border-collapse:collapse}td,th{border:1px solid #ccc;padding:6px}</style>" +
                   $"<h1>{System.Net.WebUtility.HtmlEncode(task.Name)}</h1><p>RunId: {snapshot.RunId}</p><p>Запланировано: {snapshot.Tests.Count}; выполнено: {snapshot.Tests.Count(test => test.State == "Executed")}</p>" +
                   $"<p>Исходных результатов: {snapshot.Results.Count}; открыто: {open}; групп: {snapshot.GroupCount}</p>" +
                   (snapshot.IsComplete ? "" : "<strong>Проверка неполная</strong>") + "</html>";
        File.WriteAllText(Path.Combine(directory, "Summary.html"), html, Encoding.UTF8);
    }

    private NavisworksInstallation Installation(string version)
    {
        var installation = _detector.DetectManage().FirstOrDefault(item => item.Version == version);
        if (installation == null) throw new InvalidOperationException("Выбранная версия Navisworks Manage недоступна: " + version + ". Версия автоматически не изменяется.");
        return installation;
    }

    private static string RunDirectory(CoordinationTask task, string runId)
    {
        return Path.Combine(task.ReportsRoot, task.ProjectId, DateTime.Now.ToString("yyyy-MM-dd_HH-mm") + "_" + runId);
    }

    private static string NewRunId() => "R" + DateTime.UtcNow.ToString("yyyyMMddHHmmss") + Guid.NewGuid().ToString("N").Substring(0, 6);

    private static string HashFile(string path)
    {
        using (var sha = SHA256.Create())
        using (var stream = File.OpenRead(path)) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
    }

    private static string HashText(string text)
    {
        using (var sha = SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(text ?? "")));
    }

    private void UpdateProgress(CoordinationTask task, int percent, string stage, string current)
    {
        task.ProgressPercent = Math.Max(0, Math.Min(100, percent));
        task.CurrentStage = stage;
        task.CurrentModelOrTest = current ?? "";
        _store.Save(task);
    }

    private static void ValidateTask(CoordinationTask task, bool analysisOnly = false)
    {
        if (string.IsNullOrWhiteSpace(task.ProjectId)) throw new InvalidDataException("Укажите объект.");
        if (string.IsNullOrWhiteSpace(task.ReportsRoot)) throw new InvalidDataException("Укажите корень отчётов.");
        if (!task.Models.Any(model => model.Selected)) throw new InvalidDataException("Выберите хотя бы одну модель.");
        if (!analysisOnly)
        {
            var errors = ClashMatrixGenerator.ValidateBeforeRun(task);
            var smallPipes = task.ExclusionRules?.FirstOrDefault(rule => rule.RuleId == "small-pipes" && rule.IsEnabled);
            if (smallPipes != null && !Guid.TryParse(smallPipes.Root?.Condition?.ParameterGuid, out _))
                errors.Add("Для исключения мелких трубопроводов укажите GUID параметра DN.");
            if (errors.Count > 0) throw new InvalidDataException(string.Join(Environment.NewLine, errors));
            if (!task.Tests.Any(test => test.State == ClashPlanState.Active)) throw new InvalidDataException("Нет активных проверок.");
        }
    }
}
