using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using NPlugin.Core;
using NPlugin.Core.Analytics;
using NPlugin.Core.Coordination;
using NPlugin.Core.Exporting;
using NPlugin.Infrastructure;
using NPlugin.UI.ViewModels;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Services;

public class ModelExportService
{
    private const string AnalyticsCommand = "ModelExport";
    private readonly RevitActionRunner _runner;
    private CancellationTokenSource _activeCancellation;

    public ModelExportService(RevitActionRunner runner)
    {
        _runner = runner;
    }

    public void Attach(ModelExportViewModel vm)
    {
        vm.ExportRequested += settings =>
        {
            _activeCancellation = new CancellationTokenSource();
            _ = ExportWithGateAsync(settings, vm, _activeCancellation.Token);
        };
        vm.CancelRequested += () =>
        {
            vm.Status = "Остановка запрошена. Выгрузка прекратится после текущего вызова Revit.";
            _activeCancellation?.Cancel();
        };
        vm.LoadViewsRequested += model => _runner.Run(ui => LoadViews(ui, model, vm));
    }

    private async System.Threading.Tasks.Task ExportWithGateAsync(ModelExportSettings settings, ModelExportViewModel vm,
        CancellationToken cancellationToken)
    {
        try
        {
            vm.Busy = true;
            vm.Status = Loc.Get("Status_InQueue");
            using (var lease = await HeavyWorkGate.AcquireAsync(cancellationToken))
                _runner.Run(ui => ExportAll(ui, settings, vm, cancellationToken, lease.Token));
        }
        catch (OperationCanceledException)
        {
            vm.Busy = false;
            vm.Status = Loc.Get("Common_Cancel");
        }
        catch (Exception ex)
        {
            vm.Busy = false;
            vm.Status = Loc.Get("Common_ErrorPrefix") + ex.Message;
        }
    }

    private void ExportAll(UIApplication ui, ModelExportSettings settings, ModelExportViewModel vm, CancellationToken cancellationToken,
        string heavyWorkOwnerToken = "")
    {
        vm.Busy = true;
        var summaryRows = new List<ExportSummaryRow>();
        var scheduled = 0;
        var scheduleFailed = 0;
        try
        {
            foreach (var project in settings.Projects.Where(p => p.Models.Any(model => model.IsExport)))
            {
                var projectVm = vm.Projects.FirstOrDefault(p => p.Id == project.Id);
                if (project.IsScheduled)
                {
                    try
                    {
                        ModelExportScheduler.Schedule(ui, project);
                        if (projectVm != null)
                            projectVm.Status = Loc.Get("Export_ScheduledPrefix2") + project.ScheduledAt.ToString("dd.MM.yyyy HH:mm");
                        scheduled++;
                    }
                    catch (Exception ex)
                    {
                        scheduleFailed++;
                        if (projectVm != null)
                            projectVm.Status = Loc.Get("Common_ErrorPrefix") + ex.Message;
                    }
                    continue;
                }

                var request = ModelExportJobAdapter.FromProject(project, ExportJobSource.Manual);
                request.HeavyWorkOwnerToken = heavyWorkOwnerToken ?? "";
                var result = ExecuteJob(ui, request, item =>
                {
                    vm.UpdateModelStatus(project.Id, item.ModelPath, FormatItemStatus(item));
                    summaryRows.Add(new ExportSummaryRow
                    {
                        Model = Path.GetFileName(item.ModelPath),
                        Format = item.Format,
                        Outcome = item.Outcome.ToString(),
                        Reason = item.Outcome == ExportItemOutcome.Succeeded ? item.ErrorMessage : $"[{item.ErrorCode}] {item.ErrorMessage}",
                    });
                }, cancellationToken);

                if (projectVm != null)
                {
                    projectVm.Status = Loc.Format("Export_RunSummary",
                        result.SucceededCount, result.FailedCount, result.SkippedCount, result.CanceledCount);
                }
            }

            vm.SetSummary(summaryRows);
            vm.Status = summaryRows.Count == 0
                ? Loc.Format("Export_ScheduledDone", scheduled, scheduleFailed)
                : Loc.Format("Export_RunSummary",
                    summaryRows.Count(r => r.Outcome == "Succeeded"),
                    summaryRows.Count(r => r.Outcome == "Failed"),
                    summaryRows.Count(r => r.Outcome == "Skipped"),
                    summaryRows.Count(r => r.Outcome == "Canceled"));
        }
        finally
        {
            vm.Busy = false;
        }
    }

    public static int ExportProject(UIApplication ui, ModelExportProjectSettings project,
        Action<string, string, string> statusChanged = null, string heavyWorkOwnerToken = "")
    {
        var request = ModelExportJobAdapter.FromProject(project, ExportJobSource.Scheduled);
        request.HeavyWorkOwnerToken = heavyWorkOwnerToken ?? "";
        var result = ExecuteJob(ui, request, item => statusChanged?.Invoke(project.Id, item.ModelPath, FormatItemStatus(item)));
        return result.FailedCount + result.CanceledCount;
    }

    /// <summary>
    /// Выполняет явное задание экспорта в контексте Revit (UI-поток / ExternalEvent).
    /// Возвращает исход по каждой модели и формату и пишет события в локальную аналитику.
    /// </summary>
    public static ExportRunResult ExecuteJob(
        UIApplication ui,
        ExportJobRequest request,
        Action<ExportItemResult> itemCompleted = null,
        CancellationToken cancellationToken = default)
    {
        if (request == null)
            throw new ArgumentNullException(nameof(request));

        var analytics = AnalyticsStore.Default;
        var watch = Stopwatch.StartNew();
        var result = new ExportRunResult
        {
            JobId = request.JobId,
            TemplateId = request.TemplateId,
            TemplateVersion = request.TemplateVersion,
            Source = request.Source,
            StartedAtUtc = DateTime.UtcNow,
        };

        analytics.CommandStarted(AnalyticsCommand, request.JobId);
        try
        {
            PrepareOutputDirectory(request.OutputDir);
            foreach (var model in request.Models ?? new List<ExportJobModel>())
            {
                var formats = model.Formats != null && model.Formats.Count > 0
                    ? model.Formats
                    : new List<string> { ModelExportFormats.RvtDetached };

                foreach (var format in formats)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        var skipped = new ExportItemResult
                        {
                            ModelId = string.IsNullOrEmpty(model.ModelId) ? ModelIdentity.HashPath(model.Path) : model.ModelId,
                            ModelPath = model.Path,
                            Format = format,
                            Outcome = ExportItemOutcome.Skipped,
                            ErrorCode = ExportErrorCode.Canceled,
                            ErrorMessage = Loc.Get("Export_SkippedCanceled"),
                        };
                        result.Items.Add(skipped);
                        itemCompleted?.Invoke(skipped);
                        continue;
                    }

                    var item = ExecuteSingle(ui, model, format, request.OutputDir, cancellationToken, request.Preset,
                        request.Source != ExportJobSource.Manual);
                    result.Items.Add(item);
                    analytics.ModelProcessed(AnalyticsCommand, request.JobId, item.ModelId, format,
                        item.Outcome.ToString(), item.ErrorCode.ToString(), item.DurationMs);
                    itemCompleted?.Invoke(item);
                }
            }
        }
        catch (Exception ex)
        {
            var code = ExportErrorClassifier.Classify(ex);
            Log.Error($"Export job {request.JobId} failed: {ex}");
            foreach (var model in request.Models ?? new List<ExportJobModel>())
            {
                var formats = model.Formats != null && model.Formats.Count > 0
                    ? model.Formats
                    : new List<string> { ModelExportFormats.RvtDetached };
                foreach (var format in formats)
                {
                    if (result.Items.Any(i => i.ModelPath == model.Path && i.Format == format))
                        continue;
                    var failedItem = new ExportItemResult
                    {
                        ModelId = string.IsNullOrEmpty(model.ModelId) ? ModelIdentity.HashPath(model.Path) : model.ModelId,
                        ModelPath = model.Path,
                        Format = format,
                        Outcome = ExportItemOutcome.Failed,
                        ErrorCode = code,
                        ErrorMessage = ex.Message,
                    };
                    result.Items.Add(failedItem);
                    analytics.ModelProcessed(AnalyticsCommand, request.JobId, failedItem.ModelId, format,
                        failedItem.Outcome.ToString(), code.ToString(), 0);
                    itemCompleted?.Invoke(failedItem);
                }
            }
        }

        result.FinishedAtUtc = DateTime.UtcNow;
        result.Status = result.ComputeStatus();
        if (result.Status == ExportRunStatus.Canceled)
            analytics.Canceled(AnalyticsCommand, request.JobId);
        analytics.CommandFinished(AnalyticsCommand, request.JobId, result.Status.ToString(),
            result.Status == ExportRunStatus.Succeeded ? "None" : result.Items.FirstOrDefault(i => i.ErrorCode != ExportErrorCode.None)?.ErrorCode.ToString() ?? "None",
            watch.ElapsedMilliseconds);
        return result;
    }

    private static ExportItemResult ExecuteSingle(UIApplication ui, ExportJobModel model, string format, string outputDir,
        CancellationToken cancellationToken, NPlugin.Core.Catalog.ExportPreset preset, bool background)
    {
        var watch = Stopwatch.StartNew();
        var item = new ExportItemResult
        {
            ModelId = string.IsNullOrEmpty(model.ModelId) ? ModelIdentity.HashPath(model.Path) : model.ModelId,
            ModelPath = model.Path,
            Format = format,
        };

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (message, files) = ExportModel(ui, model, format, outputDir, item.ModelId, preset, cancellationToken, background);
            item.Outcome = ExportItemOutcome.Succeeded;
            item.ErrorCode = ExportErrorCode.None;
            item.ErrorMessage = message;
            item.OutputFiles = files;
        }
        catch (OperationCanceledException)
        {
            item.Outcome = ExportItemOutcome.Canceled;
            item.ErrorCode = ExportErrorCode.Canceled;
            item.ErrorMessage = Loc.Get("Common_Canceled");
        }
        catch (Exception ex)
        {
            item.Outcome = ExportItemOutcome.Failed;
            item.ErrorCode = ExportErrorClassifier.Classify(ex);
            item.ErrorMessage = ex.Message;
            Log.Error(Loc.Get("Export_ModelPrefix") + model.Path + " [" + format + "]: " + ex);
        }

        item.DurationMs = watch.ElapsedMilliseconds;
        return item;
    }

    private static void PrepareOutputDirectory(string outputDir)
    {
        if (string.IsNullOrWhiteSpace(outputDir))
            throw new InvalidOperationException(Loc.Get("Export_OutputDirMissing"));
        if (!IsServerPath(outputDir))
            Directory.CreateDirectory(outputDir);
    }

    private static string FormatItemStatus(ExportItemResult item)
    {
        switch (item.Outcome)
        {
            case ExportItemOutcome.Succeeded:
                return item.ErrorMessage;
            case ExportItemOutcome.Skipped:
                return Loc.Get("Export_SkippedPrefix") + item.ErrorMessage;
            case ExportItemOutcome.Canceled:
                return Loc.Get("Common_Canceled");
            default:
                return $"[{item.ErrorCode}] {item.ErrorMessage}";
        }
    }

    private static (string message, List<string> files) ExportModel(UIApplication ui, ExportJobModel model, string format,
        string outputDir, string runId, NPlugin.Core.Catalog.ExportPreset preset, CancellationToken cancellationToken, bool background)
    {
        if (string.IsNullOrWhiteSpace(model.Path))
            throw new InvalidOperationException(Loc.Get("Export_ModelPathMissing"));
        if (model.Path.IndexOf("://", StringComparison.Ordinal) < 0 && !File.Exists(model.Path))
            throw new FileNotFoundException(Loc.Get("Error_FileNotFound"), model.Path);

        format = string.IsNullOrWhiteSpace(format) ? ModelExportFormats.RvtDetached : format;
        var outputName = FileNameTemplate.Sanitize(string.IsNullOrWhiteSpace(model.OutputName)
            ? Path.GetFileNameWithoutExtension(model.Path)
            : model.OutputName);
        var formatOutputDir = format == ModelExportFormats.Nwc && !string.IsNullOrWhiteSpace(model.NwcOutputDir)
            ? model.NwcOutputDir
            : format == ModelExportFormats.Ifc && !string.IsNullOrWhiteSpace(model.IfcOutputDir)
                ? model.IfcOutputDir
                : outputDir;
        if (IsServerPath(formatOutputDir) && format != ModelExportFormats.RvtCentral)
            throw new InvalidOperationException(Loc.Get("Export_RevitServerHint"));
        if (format == ModelExportFormats.RvtPackage)
        {
            var summary = ModelExportPackage.Export(model.Path, outputDir, outputName);
            return (Loc.Format("Export_DoneRvtPackage", summary.Links, summary.Missing), summary.Files);
        }

        if (IsRvt(format) && FindOpenDocument(ui, model.Path) != null)
            throw new InvalidOperationException(Loc.Get("Export_CloseSourceBeforeRvt"));

        var logOpenWarnings = background && (format == ModelExportFormats.Nwc || format == ModelExportFormats.Ifc);
        using (var opened = OpenDocument(ui, model.Path, format == ModelExportFormats.RvtAudit, logOpenWarnings))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var doc = opened.Document;
            if (preset != null && !string.IsNullOrWhiteSpace(preset.NameTemplate) && string.IsNullOrWhiteSpace(model.OutputName))
            {
                var snapshot = ReadModelSnapshot(doc, model.Path, ui.Application.VersionNumber);
                outputName = NPlugin.Core.Catalog.ProjectDisplayNameService.Resolve(preset, snapshot);
            }

            switch (format)
            {
                case ModelExportFormats.RvtDetached:
                case ModelExportFormats.RvtCentral:
                case ModelExportFormats.RvtAudit:
                case ModelExportFormats.RvtCleanup:
                    if (format == ModelExportFormats.RvtCleanup)
                        Cleanup(doc, runId);
                    var target = !string.IsNullOrWhiteSpace(model.RvtOutputFile)
                        ? model.RvtOutputFile
                        : CombineOutputPath(formatOutputDir, outputName + ".rvt");
                    SaveRvt(doc, target, model.Options);
                    var files = new List<string> { target };
                    if (format == ModelExportFormats.RvtAudit)
                    {
                        var report = Path.Combine(outputDir, outputName + "_проверка.xlsx");
                        ModelExportReport.Write(doc, model.Path, report);
                        files.Add(report);
                        return (Loc.Get("Export_DoneRvtAudit"), files);
                    }
                    return (format == ModelExportFormats.RvtCleanup ? Loc.Get("Export_DoneRvtCleanup") : Loc.Get("Export_DoneRvt"), files);
                case ModelExportFormats.Nwc:
                    var nwc = ExportNwc(doc, model, formatOutputDir, outputName, cancellationToken);
                    return (Loc.Format("Export_DoneNwc", nwc.count), nwc.files);
                case ModelExportFormats.Ifc:
                    var ifc = ExportIfc(doc, model, formatOutputDir, outputName, cancellationToken);
                    return (Loc.Format("Export_DoneIfc", ifc.count), ifc.files);
                default:
                    throw new InvalidDataException(Loc.Get("Export_UnknownFormat") + format);
            }
        }
    }

    private static bool IsRvt(string format)
    {
        return format == ModelExportFormats.RvtDetached || format == ModelExportFormats.RvtCentral
               || format == ModelExportFormats.RvtAudit || format == ModelExportFormats.RvtCleanup;
    }

    private static bool IsServerPath(string path)
    {
        return path != null && path.TrimStart().StartsWith("RSN://", StringComparison.OrdinalIgnoreCase);
    }

    private static string CombineOutputPath(string directory, string fileName)
    {
        return IsServerPath(directory) ? directory.TrimEnd('/', '\\') + "/" + fileName : Path.Combine(directory, fileName);
    }

    private static void SaveRvt(Document doc, string target, ExportOptionsSettings configured)
    {
        configured = configured ?? new ExportOptionsSettings();
        if (!IsServerPath(target))
            Directory.CreateDirectory(Path.GetDirectoryName(target));
        var options = new SaveAsOptions
        {
            OverwriteExistingFile = true,
            Compact = true,
            MaximumBackups = 1
        };
        if (doc.IsWorkshared)
        {
            options.SetWorksharingOptions(new WorksharingSaveAsOptions
            {
                SaveAsCentral = true,
                ClearTransmitted = true
            });
        }
        if (IsServerPath(target))
            doc.SaveAs(ModelPathUtils.ConvertUserVisiblePathToModelPath(target), options);
        else
        {
            doc.SaveAs(target, options);
            if (configured.RvtUnloadLinksAfterSave) UnloadRevitLinks(target);
        }
    }

    private static void UnloadRevitLinks(string path)
    {
        var modelPath = ModelPathUtils.ConvertUserVisiblePathToModelPath(path);
        var data = TransmissionData.ReadTransmissionData(modelPath);
        if (data == null)
            return;
        using (data)
        {
            var changed = false;
            foreach (var id in data.GetAllExternalFileReferenceIds())
            {
                var reference = data.GetDesiredReferenceData(id) ?? data.GetLastSavedReferenceData(id);
                if (reference?.ExternalFileReferenceType != ExternalFileReferenceType.RevitLink)
                    continue;
                data.SetDesiredReferenceData(id, reference.GetPath(), reference.PathType, false);
                changed = true;
            }
            if (changed)
            {
                data.IsTransmitted = true;
                TransmissionData.WriteTransmissionData(modelPath, data);
            }
        }
    }

    private static (int count, List<string> files) ExportNwc(Document doc, ExportJobModel model, string outputDir,
        string outputName, CancellationToken cancellationToken)
    {
        var exports = ViewExports(doc, model, outputName, true, allowWholeModelNwc: true);
        var files = new List<string>();
        foreach (var export in exports)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var configured = model.Options ?? new ExportOptionsSettings();
            var options = new NavisworksExportOptions
            {
                ExportScope = export.View == null ? NavisworksExportScope.Model : NavisworksExportScope.View,
                ConvertElementProperties = configured.NwcConvertElementProperties,
                Parameters = configured.NwcParametersAll ? NavisworksParameters.All : NavisworksParameters.Elements,
                ExportElementIds = configured.NwcExportElementIds,
                ExportLinks = configured.NwcExportLinks,
                ExportParts = configured.NwcExportParts,
                ExportRoomGeometry = configured.NwcExportRoomGeometry,
                ExportRoomAsAttribute = configured.NwcExportRoomAsAttribute,
                Coordinates = configured.NwcSharedCoordinates ? NavisworksCoordinates.Shared : NavisworksCoordinates.Internal,
                DivideFileIntoLevels = configured.NwcDivideFileIntoLevels,
                FindMissingMaterials = configured.NwcFindMissingMaterials,
                ExportUrls = configured.NwcExportUrls,
                ConvertLinkedCADFormats = configured.NwcConvertLinkedCadFormats,
                ConvertLights = configured.NwcConvertLights,
                FacetingFactor = configured.NwcFacetingFactor,
            };
            if (export.View != null) options.ViewId = export.View.Id;
            else Log.Info("NWC: экспорт всей модели без доступного настроенного 3D-вида — " + doc.Title);
            ExportFile.Write(outputDir, export.OutputName, ".nwc", stage =>
            {
                doc.Export(stage, export.OutputName, options);
                cancellationToken.ThrowIfCancellationRequested();
                return true;
            }, Loc.Get("Error_NwcNotCreated"));
            files.Add(Path.Combine(outputDir, export.OutputName + ".nwc"));
        }
        return (exports.Count, files);
    }

    private static (int count, List<string> files) ExportIfc(Document doc, ExportJobModel model, string outputDir,
        string outputName, CancellationToken cancellationToken)
    {
        var exports = ViewExports(doc, model, outputName, false);
        var files = new List<string>();
        foreach (var export in exports)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var configured = model.Options ?? new ExportOptionsSettings();
            var options = new IFCExportOptions
            {
                ExportBaseQuantities = configured.IfcExportBaseQuantities,
                SpaceBoundaryLevel = configured.IfcSpaceBoundaryLevel,
                WallAndColumnSplitting = configured.IfcWallAndColumnSplitting
            };
            if (!string.IsNullOrWhiteSpace(configured.IfcFileVersion) && configured.IfcFileVersion != "Default")
                options.FileVersion = (IFCVersion)Enum.Parse(typeof(IFCVersion), configured.IfcFileVersion, true);
            if (export.View != null)
                options.FilterViewId = export.View.Id;
            ExportFile.Write(outputDir, export.OutputName, ".ifc", stage =>
            {
                var error = Loc.Get("Error_IfcNotCreated");
                using (var tx = new Transaction(doc, "N Plugin: IFC"))
                {
                    if (tx.Start() != TransactionStatus.Started)
                        throw new InvalidOperationException(error);

                    // Keep the exported file while discarding any changes made to the model by the exporter.
                    bool exported;
                    TransactionStatus rollbackStatus;
                    try
                    {
                        exported = doc.Export(stage, export.OutputName, options);
                    }
                    finally
                    {
                        rollbackStatus = tx.RollBack();
                    }

                    AnalyticsStore.Default.Transaction(AnalyticsCommand, outputName, rollbackStatus == TransactionStatus.RolledBack);
                    if (rollbackStatus != TransactionStatus.RolledBack)
                        throw new InvalidOperationException(error);
                    cancellationToken.ThrowIfCancellationRequested();
                    return exported;
                }
            }, Loc.Get("Error_IfcNotCreated"));
            files.Add(Path.Combine(outputDir, export.OutputName + ".ifc"));
        }
        return (exports.Count, files);
    }

    private class ViewExport
    {
        public View3D View;
        public string OutputName;
    }

    private static List<ViewExport> ViewExports(Document doc, ExportJobModel model,
        string outputName, bool requireView, bool allowWholeModelNwc = false)
    {
        var views = new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>()
            .Where(v => !v.IsTemplate).ToList();
        var result = new List<ViewExport>();
        foreach (var configured in model.Views ?? new List<ExportJobView>())
        {
            if (!configured.IsExport) continue;
            var view = views.FirstOrDefault(v => string.Equals(v.Name, configured.ViewName, StringComparison.OrdinalIgnoreCase));
            // The export editor uses Navisworks as the default name for a new view entry.
            var defaultNwcView = allowWholeModelNwc &&
                string.Equals(configured.ViewName, "Navisworks", StringComparison.OrdinalIgnoreCase);
            if (view == null && defaultNwcView)
            {
                view = views.FirstOrDefault(v => string.Equals(v.Name, "3D Navisworks", StringComparison.OrdinalIgnoreCase))
                    ?? views.FirstOrDefault(v => v.Name == "{3D}" && !v.IsSectionBoxActive);
                if (view != null)
                    Log.Info($"NWC: {doc.Title}, выбран вид «{view.Name}» вместо отсутствующего «Navisworks».");
            }
            if (view == null && (!defaultNwcView || views.Count > 0))
                throw new InvalidOperationException(Loc.Get("Navis_3dViewNotFound") + configured.ViewName);
            var name = string.IsNullOrWhiteSpace(configured.OutputName) ? outputName + "_" + configured.ViewName : configured.OutputName;
            result.Add(new ViewExport { View = view, OutputName = FileNameTemplate.Sanitize(name) });
        }

        if (result.Count > 0)
            return result;
        if (!requireView)
        {
            result.Add(new ViewExport { View = null, OutputName = outputName });
            return result;
        }

        var defaultView = views.FirstOrDefault(v => v.Name == "{3D}") ?? views.FirstOrDefault();
        if (defaultView == null && !allowWholeModelNwc)
            throw new InvalidOperationException(Loc.Get("Navis_No3dViewForNwc"));
        result.Add(new ViewExport { View = defaultView, OutputName = outputName });
        return result;
    }

    private static void Cleanup(Document doc, string runId)
    {
        var viewsOnSheets = new HashSet<long>(new FilteredElementCollector(doc).OfClass(typeof(Viewport)).Cast<Viewport>()
            .Select(v => Ids.GetValue(v.ViewId)));
        var views = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
            .Where(v => !(v is ViewSheet) && !v.IsTemplate && v.Id != doc.ActiveView?.Id
                         && v.ViewType != ViewType.Internal && v.ViewType != ViewType.ProjectBrowser
                         && v.ViewType != ViewType.SystemBrowser && v.ViewType != ViewType.Undefined)
            .Where(v => !viewsOnSheets.Contains(Ids.GetValue(v.Id))).ToList();
        var unusedSpaces = new FilteredElementCollector(doc).OfClass(typeof(SpatialElement)).Cast<SpatialElement>()
            .Where(s => s.Location == null || s.Area <= 0).Select(s => s.Id).ToList();
        var usedSymbols = new HashSet<long>(new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance))
            .Cast<FamilyInstance>().Where(f => f.Symbol != null).Select(f => Ids.GetValue(f.Symbol.Id)));
        var unusedSymbols = new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>()
            .Where(s => !usedSymbols.Contains(Ids.GetValue(s.Id))).Select(s => s.Id).ToList();

        using (var tx = new Transaction(doc, Loc.Get("Tx_CleanupBeforeExport")))
        {
            tx.Start();
            foreach (var view in views)
            {
                try { doc.Delete(view.Id); }
                catch { }
            }
            DeleteBatch(doc, unusedSpaces);
            DeleteBatch(doc, unusedSymbols);
            var status = tx.Commit();
            AnalyticsStore.Default.Transaction(AnalyticsCommand, runId, status == TransactionStatus.Committed);
        }
    }

    private static void DeleteBatch(Document doc, IList<ElementId> ids)
    {
        if (ids.Count == 0)
            return;
        try { doc.Delete(ids); }
        catch
        {
            foreach (var id in ids)
            {
                try { doc.Delete(id); }
                catch { }
            }
        }
    }

    private static void LoadViews(UIApplication ui, ModelRow model, ModelExportViewModel vm)
    {
        if (model == null)
            return;
        try
        {
            var views = ReadViewNames(ui, model.Path);
            vm.SetAvailableViews(model, views);
            vm.Status = Loc.Format("Navis_ViewsLoaded", views.Length);
        }
        catch (Exception ex)
        {
            vm.Status = Loc.Get("Export_ErrorLoadingViews") + ex.Message;
        }
    }

    internal static string[] ReadViewNames(UIApplication ui, string path)
    {
        using var opened = OpenDocument(ui, path, false);
        return new FilteredElementCollector(opened.Document).OfClass(typeof(View3D)).Cast<View3D>()
            .Where(view => !view.IsTemplate).Select(view => view.Name)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static NPlugin.Core.Catalog.ModelParameterSnapshot ReadModelSnapshot(Document doc, string path, string revitVersion)
    {
        var snapshot = new NPlugin.Core.Catalog.ModelParameterSnapshot
        {
            ModelFileName = Path.GetFileName(path ?? ""),
            RevitVersion = revitVersion ?? "",
            ModelGuid = doc?.WorksharingCentralGUID.ToString() ?? "",
        };

        if (doc != null)
        {
            var projectInfo = new FilteredElementCollector(doc).OfClass(typeof(ProjectInfo)).FirstElement() as ProjectInfo;
            if (projectInfo != null)
            {
                foreach (Parameter p in projectInfo.Parameters)
                {
                    if (p?.Definition?.Name == null || !p.HasValue)
                        continue;
                    var value = p.AsString() ?? p.AsValueString();
                    if (!string.IsNullOrWhiteSpace(value))
                        snapshot.Parameters[p.Definition.Name] = value;
                }
            }
        }

        return snapshot;
    }

    private static Document FindOpenDocument(UIApplication ui, string path)
    {
        return ui.Application.Documents.Cast<Document>().FirstOrDefault(d => SamePath(d.PathName, path));
    }

    private static bool SamePath(string left, string right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
            return false;
        return string.Equals(left.Trim().Replace('/', '\\'), right.Trim().Replace('/', '\\'), StringComparison.OrdinalIgnoreCase);
    }

    private static OpenedDocument OpenDocument(UIApplication ui, string path, bool audit, bool logOpenWarnings = false)
    {
        var existing = FindOpenDocument(ui, path);
        if (existing != null)
            return new OpenedDocument(existing, false);

        var options = new OpenOptions
        {
            Audit = audit,
            AllowOpeningLocalByWrongUser = true,
            IgnoreExtensibleStorageSchemaConflict = true,
            DetachFromCentralOption = DetachFromCentralOption.DetachAndPreserveWorksets
        };
        var modelPath = ModelPathUtils.ConvertUserVisiblePathToModelPath(path);
        if (!logOpenWarnings)
            return new OpenedDocument(ui.Application.OpenDocumentFile(modelPath, options), true);

        void LogWarnings(object sender, FailuresProcessingEventArgs args)
        {
            var failures = args.GetFailuresAccessor();
            if (failures.GetSeverity() != FailureSeverity.Warning) return;
            var warnings = failures.GetFailureMessages().GroupBy(message => message.GetDescriptionText());
            foreach (var warning in warnings)
                Log.Warn($"Фоновое открытие {Path.GetFileName(path)}: {warning.Key} ({warning.Count()})");
            failures.DeleteAllWarnings();
        }

        var application = ui.Application;
        application.FailuresProcessing += LogWarnings;
        try { return new OpenedDocument(application.OpenDocumentFile(modelPath, options), true); }
        finally { application.FailuresProcessing -= LogWarnings; }
    }

    private sealed class OpenedDocument : IDisposable
    {
        private readonly bool _owns;
        public Document Document { get; }

        public OpenedDocument(Document document, bool owns)
        {
            Document = document;
            _owns = owns;
        }

        public void Dispose()
        {
            if (!_owns)
                return;
            try { Document.Close(false); }
            catch { }
        }
    }
}
