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
using NPlugin.Core.ClashAnalysis;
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
        task.LastPublishedReportDirectory = "";
        task.State = CoordinationTaskState.Running;
        task.StartedAtUtc = DateTime.UtcNow;
        task.FinishedAtUtc = null;
        task.LastError = "";
        task.ProgressPercent = 0;
        task.CurrentStage = "Ожидание свободного исполнителя";
        task.CurrentModelOrTest = "";
        _store.Save(task);
        try
        {
            using (var lease = await HeavyWorkGate.AcquireAsync(cancellationToken))
            {
                var installation = Installation(task.NavisworksVersion);
                if (string.IsNullOrWhiteSpace(task.WorkingNwfPath)) task.WorkingNwfPath = CoordinationStorage.DefaultWorkingNwf(task);
                var runDirectory = RunDirectory(task, runId);
                Directory.CreateDirectory(runDirectory);
                task.LastReportDirectory = runDirectory;
                File.WriteAllText(Path.Combine(runDirectory, "run.json"), Json.Serialize(new { task.TaskId, RunId = runId }));
                UpdateProgress(task, 5, "Валидация", "");
                var selectedModels = await PrepareNwcAsync(task, runId, lease.Token, cancellationToken);
                UpdateProgress(task, 35, "Сборка", selectedModels.Count + " NWC");
                var request = BuildRequest(task, selectedModels, runId, runDirectory, "RunPlan");
                request.ContinueExistingNwf = File.Exists(task.WorkingNwfPath);
                if (request.ContinueExistingNwf)
                    File.Copy(task.WorkingNwfPath, Path.Combine(runDirectory, "BeforeRun.nwf"), true);
                if (request.Tests.Count == 0) throw new InvalidDataException("После пропуска зависимых пар не осталось проверок.");
                UpdateProgress(task, 45, "Расчёт в Manage", $"Проверок в задании: {request.Tests.Count}; выполненные единицы будут зафиксированы после ответа адаптера.");
                var response = await _adapter.ExecuteAsync(request, installation, cancellationToken);
                UpdateProgress(task, 85, "Сохранение и отчёты", "");
                CoordinationReportWriter.CollectImages(request);
                var snapshot = CreateSnapshot(task, runId, response, request.Tests);
                snapshot.Artifacts.Add(new RunArtifact { Kind = "WorkingNWF", Path = response.WorkingNwfPath });
                var archivedNwf = Path.Combine(runDirectory, "Snapshot-" + runId + ".nwf");
                File.Copy(response.WorkingNwfPath, archivedNwf, true);
                var nwfArtifact = snapshot.Artifacts.FirstOrDefault(artifact => artifact.Kind == "NWF");
                if (nwfArtifact != null) nwfArtifact.Path = archivedNwf;
                snapshot.Artifacts.Add(new RunArtifact { Kind = "Сводка", Path = Path.Combine(runDirectory, "Summary.html") });
                var reportDirectory = PublishedReportDirectory(task, runId);
                var reports = CoordinationReportWriter.Write(task.Reports, response.ExchangeXmlPath, reportDirectory);
                if (reports.Count > 0) task.LastPublishedReportDirectory = reportDirectory;
                snapshot.Artifacts.AddRange(reports);
                WriteBusinessHtmlReport(task, snapshot, response, runDirectory, reports);
                var history = new RunHistoryStore(CoordinationStorage.ServiceRoot(task)).Write(snapshot, _store.CreateImmutableSnapshot(task),
                    new Dictionary<string, string>
                    {
                        ["adapter-response.json"] = File.ReadAllText(Path.Combine(runDirectory, "adapter-response.json")),
                        ["exchange.xml"] = File.ReadAllText(response.ExchangeXmlPath),
                    });
                if (!task.NwdPathIsCustom) task.NwdPath = response.PublishedNwdPath;
                task.WorkingNwfPath = response.WorkingNwfPath;
                task.State = snapshot.IsComplete ? CoordinationTaskState.Completed : CoordinationTaskState.PartiallyCompleted;
                task.ResultSummary = $"Результатов: {snapshot.Results.Count}; групп: {snapshot.GroupCount}; история: {(history.PendingSynchronization ? "ожидает синхронизации" : "записана")}";
                if (!string.Equals(request.PublishedNwdPath, response.PublishedNwdPath, StringComparison.OrdinalIgnoreCase))
                    task.ResultSummary += " · новый NWD в служебной папке";
                if (!string.Equals(request.WorkingNwfPath, response.WorkingNwfPath, StringComparison.OrdinalIgnoreCase))
                    task.ResultSummary += " · сохранён отдельный рабочий NWF";
                task.ProgressPercent = 100;
                task.CurrentStage = "Завершено";
                task.Schedule.LastRunAt = DateTime.UtcNow;
                return response;
            }
        }
        catch (OperationCanceledException)
        {
            task.State = CoordinationTaskState.Canceled;
            task.CurrentStage = "Остановлено";
            task.LastError = "Расчёт отменён. Новый отчёт не опубликован.";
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
        task.LastError = "";
        task.CurrentStage = "Подготовка анализа NWC";
        task.ProgressPercent = 0;
        task.CurrentModelOrTest = "Ожидание очереди фоновых операций";
        _store.Save(task);
        try
        {
            using (var lease = await HeavyWorkGate.AcquireAsync(cancellationToken))
            {
                var installation = Installation(task.NavisworksVersion);
                var runDirectory = RunDirectory(task, runId);
                Directory.CreateDirectory(runDirectory);
                File.WriteAllText(Path.Combine(runDirectory, "run.json"), Json.Serialize(new { task.TaskId, RunId = runId }));
                var models = await PrepareNwcAsync(task, runId, lease.Token, cancellationToken);
                UpdateProgress(task, 45, "Анализ NWC в Manage", models.Count + " NWC");
                var request = BuildRequest(task, models, runId, runDirectory, "AnalyzeNwc");
                request.AnalysisJsonPath = Path.Combine(runDirectory, "nwc-analysis.json");
                var response = await _adapter.ExecuteAsync(request, installation, cancellationToken,
                    (percent, message) => UpdateProgress(task, 45 + percent * 40 / 100, "Анализ NWC в Manage", message));
                UpdateProgress(task, 88, "Загрузка данных анализа", "Чтение свойств объектов");
                using var analysisStream = File.OpenRead(response.AnalysisJsonPath);
                var analyses = await System.Text.Json.JsonSerializer.DeserializeAsync<List<NwcModelAnalysis>>(analysisStream,
                    new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }, cancellationToken);
                foreach (var analysis in analyses)
                {
                    var model = task.Models.FirstOrDefault(item => item.Selected &&
                        (string.IsNullOrWhiteSpace(analysis.RepresentationId)
                            ? item.ModelId == analysis.ModelId
                            : (string.IsNullOrWhiteSpace(item.RepresentationId) ? item.ModelId : item.RepresentationId) == analysis.RepresentationId));
                    if (model != null) model.AnalyzedElementCount = analysis.Elements.Count;
                }
                task.State = CoordinationTaskState.RequiresDecision;
                UpdateProgress(task, 95, "Подготовка матрицы", "Обработка категорий и параметров");
                task.ResultSummary = "Анализ NWC готов. Утвердите категории и новые значения параметров.";
                return analyses;
            }
        }
        catch (OperationCanceledException)
        {
            task.State = CoordinationTaskState.Canceled;
            task.LastError = "Анализ остановлен пользователем.";
            throw;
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
        string ownerToken, CancellationToken cancellationToken)
    {
        var template = _templates.GetTemplates().FirstOrDefault(item => item.Id == task.ExportTemplateId && item.Version == task.ExportTemplateVersion);
        DesktopExportTemplateProvider.RefreshLocalModelNames(task, template);
        var selected = task.Models.Where(model => model.Selected).ToList();
        if (task.UseVerifiedNwcSet)
        {
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var model in selected)
            {
                if (!File.Exists(model.NwcPath)) throw new FileNotFoundException("Проверенный NWC недоступен: " + model.DisplayName, model.NwcPath);
                if (!paths.Add(Path.GetFullPath(model.NwcPath)))
                    throw new InvalidDataException("Один NWC выбран для нескольких моделей. Назначьте отдельный файл для каждой модели: " + model.DisplayName);
                if (string.IsNullOrWhiteSpace(model.NwcSha256)) throw new InvalidDataException("NWC не проверен: отсутствует SHA-256 для " + model.DisplayName);
                var actual = HashFile(model.NwcPath);
                if (!string.Equals(actual, model.NwcSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("NWC изменился после проверки и не будет использован: " + model.DisplayName);
            }
            return selected;
        }

        UpdateProgress(task, 10, "Экспорт NWC", "Проверка Revit");
        if (template == null) throw new InvalidDataException("Исходный шаблон экспорта не найден.");
        if (string.IsNullOrWhiteSpace(template.RevitVersion))
            throw new InvalidOperationException("Укажите версию Revit в настройках шаблона «" + template.Name + "».");
        var exportDirectory = Path.Combine(CoordinationStorage.ServiceRoot(task), "_Workspace", task.TaskId, "NWC", runId);
        Directory.CreateDirectory(exportDirectory);
        // Native Autodesk exporters may reject long paths and synced directories.
        var localExportDirectory = Path.Combine(Paths.BaseDir, "NWC-stage", runId);
        Directory.CreateDirectory(localExportDirectory);
        var request = _templates.BuildRequest(task, runId, localExportDirectory, ownerToken);
        var sources = request.Models.ToLookup(model => model.ModelId, StringComparer.OrdinalIgnoreCase);
        var representations = new Dictionary<string, (CoordinationModel Model, string OutputName)>(StringComparer.Ordinal);
        request.Models = selected.Select((model, index) =>
        {
            var source = sources[model.ModelId].FirstOrDefault()
                ?? throw new InvalidDataException("Модель отсутствует в исходном шаблоне экспорта: " + model.DisplayName);
            var templateModel = template.Models.FirstOrDefault(item => item.RepresentationId == model.RepresentationId);
            if (templateModel == null && (string.IsNullOrEmpty(model.RepresentationId) || model.RepresentationId == model.ModelId))
            {
                var options = template.Models.Where(item => item.ModelId == model.ModelId).Take(2).ToList();
                if (options.Count == 1) templateModel = options[0];
            }
            if (templateModel == null)
                throw new InvalidDataException("Представление отсутствует в исходном шаблоне экспорта: " + model.DisplayName);
            var exportId = (index + 1).ToString("D2", System.Globalization.CultureInfo.InvariantCulture);
            var sourceName = Path.GetFileNameWithoutExtension(source.Path);
            var outputName = FileNameTemplate.Sanitize(exportId + "_" + sourceName.Substring(0, Math.Min(64, sourceName.Length)));
            representations.Add(exportId, (model, outputName));
            return new ExportJobModel
            {
                ModelId = exportId,
                Path = source.Path,
                OutputName = outputName,
                Formats = source.Formats,
                Options = source.Options,
                Views = string.IsNullOrWhiteSpace(templateModel.ViewName) ? new List<ExportJobView>() :
                    new List<ExportJobView> { new ExportJobView { ViewName = templateModel.ViewName, OutputName = outputName } },
            };
        }).ToList();
        UpdateProgress(task, 10, "Ожидание готовности Revit " + template.RevitVersion, "Запуск Revit и моста N Plugin");
        var ready = await _bridge.EnsureRevitReadyAsync(template.RevitVersion, TimeSpan.FromMinutes(5), cancellationToken);
        if (ready.RevitVersion != template.RevitVersion)
            throw new InvalidOperationException("Мост отвечает из Revit " + ready.RevitVersion + ", а шаблон требует Revit " + template.RevitVersion + ".");
        if (ready.NwcExporterAvailable == false)
            throw new InvalidOperationException("Revit " + ready.RevitVersion + " не видит экспортёр NWC. Проверьте установку для этой версии и перезапустите Revit.");
        var completed = 0;
        UpdateProgress(task, 15, "Экспорт NWC", $"0 из {request.Models.Count} · {selected[0].DisplayName}");
        var result = await _bridge.ExecuteAsync(request, item =>
        {
            completed++;
            representations.TryGetValue(item.ModelId, out var representation);
            UpdateProgress(task, 15 + 19 * completed / Math.Max(1, request.Models.Count), "Экспорт NWC",
                $"{completed} из {request.Models.Count} · {representation.Model?.DisplayName}");
        }, cancellationToken, TimeSpan.FromMinutes(2));
        cancellationToken.ThrowIfCancellationRequested();
        var exported = new Dictionary<CoordinationModel, (string Path, string Hash)>();
        foreach (var item in result.Items.Where(item => item.Outcome == ExportItemOutcome.Succeeded && item.Format == ModelExportFormats.Nwc))
        {
            if (!representations.TryGetValue(item.ModelId, out var representation)) continue;
            var output = representation.OutputName + ".nwc";
            if (!item.OutputFiles.Any(file => string.Equals(Path.GetFileName(file), output, StringComparison.OrdinalIgnoreCase)))
                continue;
            var localPath = Path.Combine(localExportDirectory, output);
            if (!File.Exists(localPath)) throw new FileNotFoundException("Revit сообщил об успехе, но свежий NWC не найден.", localPath);
            var path = Path.Combine(exportDirectory, output);
            File.Copy(localPath, path, false);
            var hash = HashFile(localPath);
            if (!string.Equals(hash, HashFile(path), StringComparison.OrdinalIgnoreCase))
                throw new IOException("Контрольная сумма NWC после копирования не совпала: " + path);
            exported[representation.Model] = (path, hash);
        }
        var missing = selected.Where(model => !exported.ContainsKey(model)).ToList();
        if (missing.Count > 0 && !task.AllowPartialRun)
        {
            var errors = result.Items.Where(item => item.Outcome != ExportItemOutcome.Succeeded &&
                representations.TryGetValue(item.ModelId, out var representation) && missing.Contains(representation.Model))
                .Select(item => representations[item.ModelId].Model.DisplayName + " — " + item.ErrorMessage)
                .Distinct().ToList();
            throw new InvalidDataException(errors.Count > 0
                ? "Revit не выгрузил NWC." + Environment.NewLine + string.Join(Environment.NewLine, errors)
                : "В ответе Revit не найдены выходные NWC для: " + string.Join(", ", missing.Select(model => model.DisplayName)));
        }
        foreach (var pair in exported)
        {
            pair.Key.NwcPath = pair.Value.Path;
            pair.Key.NwcSha256 = pair.Value.Hash;
            pair.Key.ExportedAtUtc = DateTime.UtcNow;
            pair.Key.ExporterVersion = template.RevitVersion;
            pair.Key.FreshnessUnknown = true;
            if (File.Exists(pair.Key.RvtPath)) pair.Key.RvtSha256 = ClashAnalysisHash.File(pair.Key.RvtPath);
        }
        foreach (var file in Directory.GetFiles(localExportDirectory, "*.nwc"))
        {
            try { File.Delete(file); }
            catch (IOException ex) { Log.Warn("Не удалось удалить временный NWC: " + ex.Message); }
            catch (UnauthorizedAccessException ex) { Log.Warn("Не удалось удалить временный NWC: " + ex.Message); }
        }
        try { Directory.Delete(localExportDirectory, false); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return selected.Where(exported.ContainsKey).ToList();
    }

    private NavisworksAdapterRequest BuildRequest(CoordinationTask task, IList<CoordinationModel> models, string runId,
        string runDirectory, string operation)
    {
        var workspace = Path.Combine(CoordinationStorage.ServiceRoot(task), "_Workspace", task.TaskId);
        Directory.CreateDirectory(workspace);
        if (string.IsNullOrWhiteSpace(task.WorkingNwfPath)) task.WorkingNwfPath = CoordinationStorage.DefaultWorkingNwf(task);
        var nwdPath = task.PublishNwd && operation == "RunPlan"
            ? ResolveNwdPath(task, runId, runDirectory)
            : "";
        if (operation == "RunPlan")
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(task.WorkingNwfPath)));
        if (!string.IsNullOrEmpty(nwdPath))
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(nwdPath)));
        var request = new NavisworksAdapterRequest
        {
            RunId = runId,
            ProjectId = task.ProjectId,
            SourceRevision = models.Select(model => model.SourceRevision).FirstOrDefault(revision => !string.IsNullOrWhiteSpace(revision)) ?? "",
            Operation = operation,
            OutputDirectory = runDirectory,
            WorkingNwfPath = task.WorkingNwfPath,
            PublishedNwdPath = nwdPath,
            ExchangeXmlPath = Path.Combine(runDirectory, "Clashes.xml"),
            NwcFiles = models.Select(model => model.NwcPath).ToList(),
            ModelIds = models.Select(model => model.ModelId).ToList(),
            ModelRepresentationIds = models.Select(model => string.IsNullOrWhiteSpace(model.RepresentationId) ? model.ModelId : model.RepresentationId).ToList(),
            ModelSections = models.Select(model => model.SectionCode).ToList(),
            UpdatedModelIndex = -1,
        };
        request.ParameterPropertyMap = task.ParameterPropertyMap;
        request.SharedParameterNames = SharedParameterNames(task);
        if (operation != "RunPlan") return request;
        request.Grouping = task.GroupingEnabled ? task.Grouping : null;
        request.SaveReportViewpoints = task.Reports?.Viewpoints == true;
        request.SaveReportImages = task.Reports?.Images == true &&
            (task.Reports.Xml || task.Reports.Html || task.Reports.HtmlTable || task.Reports.Text);
        if (request.SaveReportImages)
            request.ReportImageDirectory = Path.Combine(Paths.BaseDir, "Image-stage", runId);
        var previousRuns = CoordinationStorage.ReadHistory(task);
        request.ExistingGroups = RunHistoryStore.RestoreGroupMetadata(previousRuns);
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
                MergeComposites = task.MergeClashComposites,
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
            var exact = Enumerable.Range(0, models.Count).Where(index => models[index].RepresentationId == identity).ToList();
            if (exact.Count == 0)
                exact = Enumerable.Range(0, models.Count).Where(index => models[index].ModelId == identity).ToList();
            if (exact.Count != 1) return new List<int>();
            if (!result.Contains(exact[0])) result.Add(exact[0]);
        }
        return result;
    }

    private static Dictionary<string, string> SharedParameterNames(CoordinationTask task)
    {
        var requested = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { task.MatrixParameterGuid ?? "" };
        void AddCondition(ExclusionNode node)
        {
            if (node?.Condition != null && Guid.TryParse(node.Condition.ParameterGuid, out var guid))
                requested.Add(guid.ToString("D"));
            foreach (var child in node?.Children ?? Enumerable.Empty<ExclusionNode>()) AddCondition(child);
        }

        foreach (var rule in task.ExclusionRules.Where(rule => rule.IsEnabled)) AddCondition(rule.Root);
        foreach (var criterion in task.Grouping.Criteria)
            if (NwcSharedParameterResolver.TryGroupingGuid(criterion.StablePropertyId, out var guid)) requested.Add(guid.ToString("D"));
        return task.SharedParameters.GroupBy(parameter => parameter.Name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1 && requested.Contains(group.First().Guid.ToString("D")))
            .Select(group => group.First()).ToDictionary(parameter => parameter.Guid.ToString("D"), parameter => parameter.Name,
                StringComparer.OrdinalIgnoreCase);
    }

    private static string PropertyMap(CoordinationTask task, string guid)
    {
        if (task.ParameterPropertyMap != null && task.ParameterPropertyMap.TryGetValue(guid, out var property) && !string.IsNullOrWhiteSpace(property)) return property;
        throw new InvalidDataException("Для GUID параметра нет подтверждённой карты свойства NWC: " + guid);
    }

    private static string ResolveNwdPath(CoordinationTask task, string runId, string runDirectory)
    {
        if (!task.NwdPathIsCustom || string.IsNullOrWhiteSpace(task.NwdPath)) return Path.Combine(runDirectory, "Published.nwd");
        var path = task.NwdPath.Replace("{RunId}", runId).Replace("{ProjectId}", task.ProjectId).Replace("{TaskId}", task.TaskId)
            .Replace("{Date}", DateTime.Now.ToString("yyyy-MM-dd")).Replace("{Time}", DateTime.Now.ToString("HH-mm"));
        if (!Path.IsPathRooted(path)) path = Path.Combine(runDirectory, path);
        if (!string.Equals(Path.GetExtension(path), ".nwd", StringComparison.OrdinalIgnoreCase)) path = Path.Combine(path, "Published.nwd");
        return path;
    }

    private ClashRunSnapshot CreateSnapshot(CoordinationTask task, string runId, NavisworksAdapterResponse response,
        IList<NavisworksAdapterTest> executedTests)
    {
        var report = NavisworksClashReportReader.Load(response.ExchangeXmlPath);
        var metadataPath = response.ExchangeXmlPath + ".nplugin.json";
        var metadata = File.Exists(metadataPath) ? Json.Deserialize<ClashExchangeMetadata>(File.ReadAllText(metadataPath)) : null;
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
            Groups = response.Groups ?? new List<ClashGroupRecord>(),
            GroupingCriteria = ((task.GroupingEnabled ? task.Grouping?.Criteria : null) ?? new List<GroupingCriterion>()).Select(criterion => new GroupingCriterion
            {
                CriterionId = criterion.CriterionId,
                Kind = criterion.Kind,
                StablePropertyId = criterion.StablePropertyId,
                LayerLevel = criterion.LayerLevel,
            }).ToList(),
            UniqueCheckedElements = response.Tests.SelectMany(test => test.CheckedElementKeys ?? new List<string>()).Distinct(StringComparer.Ordinal).Count(),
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
                var detailed = response.Results?.FirstOrDefault(item => item.NativeGuid == result.Guid && item.TestId == (planned?.TestId ?? test.Name));
                var metadataResult = metadata?.Tests.FirstOrDefault(item => item.TestId == (planned?.TestId ?? "") || item.Name == test.Name)
                    ?.Results.FirstOrDefault(item => item.NativeGuid == result.Guid || item.ResultId == result.Guid);
                var record = new ClashResultRecord
                {
                    ProjectId = task.ProjectId,
                    RunId = runId,
                    TestId = planned?.TestId ?? test.Name,
                    ResultId = string.IsNullOrWhiteSpace(result.Guid) ? test.Name + ":" + result.Name : result.Guid,
                    NativeGuid = result.Guid ?? "",
                    Status = NativeClashStatusInfo.Parse(string.IsNullOrWhiteSpace(result.Status) ? "New" : result.Status),
                    Kind = planned?.Kind ?? ClashKind.Hard,
                    ElementA = Identity(result.Objects.ElementAtOrDefault(0), metadataResult?.Objects.ElementAtOrDefault(0)),
                    ElementB = Identity(result.Objects.ElementAtOrDefault(1), metadataResult?.Objects.ElementAtOrDefault(1)),
                    GroupId = detailed?.GroupId ?? result.GroupName ?? "",
                    GroupingValuesA = detailed?.GroupingValuesA ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                    GroupingValuesB = detailed?.GroupingValuesB ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                    Point = result.PointXFeet.HasValue ? new ClashPointMeters
                    {
                        X = result.PointXFeet.Value * 0.3048,
                        Y = result.PointYFeet.Value * 0.3048,
                        Z = result.PointZFeet.Value * 0.3048,
                    } : null,
                    DistanceMeters = result.Distance,
                    Comments = result.Comments.Select(comment => new ClashResultComment
                    {
                        Author = comment.Author ?? "",
                        Text = comment.Body ?? "",
                        CreatedAtUtc = comment.CreatedAt?.ToUniversalTime() ?? DateTime.MinValue,
                    }).ToList(),
                };
                snapshot.Results.Add(record);
            }
        }
        if (snapshot.UniqueCheckedElements == 0)
            snapshot.UniqueCheckedElements = task.Models.Where(model => model.Selected).Sum(model => model.AnalyzedElementCount);
        snapshot.Artifacts.Add(new RunArtifact { Kind = "NWF", Path = response.WorkingNwfPath });
        snapshot.Artifacts.Add(new RunArtifact { Kind = "NWD", Path = response.PublishedNwdPath });
        snapshot.Artifacts.Add(new RunArtifact { Kind = "XML", Path = response.ExchangeXmlPath });
        return snapshot;
    }

    private static ClashElementIdentity Identity(NavisworksClashObject item, ClashExchangeObjectMetadata metadata)
    {
        if (item == null && metadata == null) return new ClashElementIdentity();
        return new ClashElementIdentity
        {
            ModelId = !string.IsNullOrWhiteSpace(metadata?.ModelId) ? metadata.ModelId : string.IsNullOrWhiteSpace(item?.ModelPath) ? "" : ModelIdentity.HashPath(item.ModelPath),
            ElementId = metadata?.ElementId ?? item?.ElementId,
            UniqueId = metadata?.UniqueId ?? "",
            LinkInstanceId = metadata?.LinkInstanceId ?? "",
            LinkInstancePath = metadata?.LinkInstancePath ?? new List<string>(),
            StableItemGuid = metadata?.StableItemGuid ?? "",
            InstancePath = metadata?.InstancePath ?? "",
            DisplayName = item?.ItemName ?? "",
        };
    }

    private static void WriteBusinessHtmlReport(CoordinationTask task, ClashRunSnapshot snapshot,
        NavisworksAdapterResponse response, string directory, IEnumerable<RunArtifact> reports)
    {
        var open = snapshot.Results.Count(result => NativeClashStatusInfo.IsOpen(result.Status));
        var openRate = snapshot.UniqueCheckedElements > 0
            ? (1000.0 * open / snapshot.UniqueCheckedElements).ToString("0.###")
            : "недоступно — состав проверенных сторон не определён";
        string Encode(string value) => System.Net.WebUtility.HtmlEncode(value ?? "");
        var html = "<!doctype html><html lang='ru'><meta charset='utf-8'><title>Сводка коллизий</title>" +
                   "<style>body{font-family:Segoe UI;margin:32px}table{border-collapse:collapse}td,th{border:1px solid #ccc;padding:6px}</style>" +
                   $"<h1>{Encode(task.Name)}</h1><p>RunId: {snapshot.RunId}</p><p>Запланировано: {snapshot.Tests.Count}; выполнено: {snapshot.Tests.Count(test => test.State == "Executed")}</p>" +
                   $"<p>Исходных результатов: {snapshot.Results.Count}; открыто: {open}; групп: {snapshot.GroupCount}</p>" +
                   $"<p>Проверенных элементов: {(snapshot.UniqueCheckedElements > 0 ? snapshot.UniqueCheckedElements.ToString() : "не определено")}; открытых на 1000: {openRate}</p>" +
                   (snapshot.IsComplete ? "" : "<strong>Проверка неполная</strong>");
        html += $"<p>Рабочий NWF · {Encode(response.WorkingNwfPath)}</p>" +
                $"<p>Группировка · {(task.GroupingEnabled ? "включена" : "выключена")}</p>";
        if (!string.IsNullOrWhiteSpace(response.PublishedNwdPath))
            html += $"<p>Опубликованный NWD · {Encode(response.PublishedNwdPath)}</p>";
        if (task.Reports?.Viewpoints == true)
            html += $"<p>Точки обзора в NWF · {response.SavedReportViewpointCount}</p>";
        html += "<h2>Файлы отчётов</h2><ul>" + string.Concat(reports.Select(artifact =>
            $"<li><a href=\"{Encode(new Uri(Path.GetFullPath(artifact.Path)).AbsoluteUri)}\">{Encode(artifact.Kind + " / " + Path.GetFileName(artifact.Path))}</a></li>")) + "</ul>";
        html += "<h2>Проверки после контрольного открытия NWF</h2><table><tr><th>Проверка</th><th>Тип</th><th>Допуск, м</th><th>Выборка A</th><th>Выборка B</th><th>Результатов</th><th>Групп</th></tr>" +
                string.Concat(response.Tests.Select(test => $"<tr><td>{Encode(test.DisplayName)}</td><td>{Encode(test.Type)}</td><td>{test.ToleranceMeters}</td>" +
                    $"<td>{test.SelectionCountA}</td><td>{test.SelectionCountB}</td><td>{test.ResultCount}</td><td>{test.GroupCount}</td></tr>")) + "</table>";
        if (response.Warnings.Count > 0)
            html += "<h2>Исключения и сообщения Manage</h2><ul>" +
                    string.Concat(response.Warnings.Select(warning => $"<li>{Encode(warning)}</li>")) + "</ul>";
        html += "</html>";
        File.WriteAllText(Path.Combine(directory, "Summary.html"), html, Encoding.UTF8);
    }

    private NavisworksInstallation Installation(string version)
    {
        var installation = _detector.DetectManage().FirstOrDefault(item => item.Version == version);
        if (installation == null) throw new InvalidOperationException("Выбранная версия Navisworks Manage недоступна: " + version + ". Версия автоматически не изменяется.");
        if (!installation.AdapterAvailable)
            throw new InvalidOperationException("Не найден адаптер N Plugin для Navisworks Manage " + version + ".");
        return installation;
    }

    private static string RunDirectory(CoordinationTask task, string runId) =>
        Path.Combine(CoordinationStorage.ServiceRoot(task), "Runs", task.TaskId, runId);

    private static string PublishedReportDirectory(CoordinationTask task, string runId)
    {
        var now = DateTime.Now;
        var basePath = task.ReportsRoot;
        if (string.IsNullOrWhiteSpace(task.ReportFolderPattern)) return Path.Combine(basePath, now.ToString("yyyy-MM-dd_HH-mm") + "_" + runId);
        var name = task.ReportFolderPattern.Replace("{Date}", now.ToString("yyyy-MM-dd")).Replace("{Time}", now.ToString("HH-mm"));
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name == "." || name == "..")
            throw new InvalidDataException("Недопустимое имя папки отчёта.");
        var folder = Path.Combine(basePath, name);
        return Directory.Exists(folder) ? Path.Combine(basePath, name + "_" + runId) : folder;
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
            if (task.GroupingEnabled && task.Grouping.Criteria.Any(criterion =>
                criterion.Kind == GroupingCriterionKind.Property && string.IsNullOrWhiteSpace(criterion.StablePropertyId)))
                errors.Add("Выберите свойство для критерия группировки «Свойство».");
            var smallPipes = task.ExclusionRules?.FirstOrDefault(rule => rule.RuleId == "small-pipes" && rule.IsEnabled);
            if (smallPipes != null && !Guid.TryParse(smallPipes.Root?.Condition?.ParameterGuid, out _))
                errors.Add("Для исключения мелких трубопроводов укажите GUID параметра DN.");
            if (errors.Count > 0) throw new InvalidDataException(string.Join(Environment.NewLine, errors));
            if (!task.Tests.Any(test => test.State == ClashPlanState.Active)) throw new InvalidDataException("Нет активных проверок.");
        }
    }
}
