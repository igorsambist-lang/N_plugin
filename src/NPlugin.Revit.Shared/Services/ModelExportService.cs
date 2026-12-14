using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using NPlugin.Core;
using NPlugin.Infrastructure;
using NPlugin.UI.ViewModels;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Services;

public class ModelExportService
{
    private readonly RevitActionRunner _runner;

    public ModelExportService(RevitActionRunner runner)
    {
        _runner = runner;
    }

    public void Attach(ModelExportViewModel vm)
    {
        vm.ExportRequested += settings => _runner.Run(ui => ExportAll(ui, settings, vm));
        vm.LoadViewsRequested += model => _runner.Run(ui => LoadViews(ui, model, vm));
    }

    private static void ExportAll(UIApplication ui, ModelExportSettings settings, ModelExportViewModel vm)
    {
        vm.Busy = true;
        var scheduled = 0;
        var failed = 0;
        try
        {
            foreach (var project in settings.Projects.Where(p => p.Models.Count > 0))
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
                        failed++;
                        if (projectVm != null)
                            projectVm.Status = Loc.Get("Common_ErrorPrefix") + ex.Message;
                    }
                    continue;
                }

                failed += ExportProject(ui, project, vm.UpdateModelStatus);
            }

            vm.Status = Loc.Format("Export_ScheduledDone", scheduled, failed);
        }
        finally
        {
            vm.Busy = false;
        }
    }

    public static int ExportProject(UIApplication ui, ModelExportProjectSettings project,
        Action<string, string, string> statusChanged = null)
    {
        if (string.IsNullOrWhiteSpace(project.OutputDir))
            throw new InvalidOperationException(Loc.Get("Export_OutputDirMissing"));
        if (!IsServerPath(project.OutputDir))
            Directory.CreateDirectory(project.OutputDir);

        var failed = 0;
        foreach (var model in project.Models)
        {
            statusChanged?.Invoke(project.Id, model.Path, Loc.Get("Status_Processing"));
            try
            {
                var result = ExportModel(ui, model, project.OutputDir);
                statusChanged?.Invoke(project.Id, model.Path, result);
            }
            catch (Exception ex)
            {
                failed++;
                statusChanged?.Invoke(project.Id, model.Path, Loc.Get("Common_ErrorPrefix") + ex.Message);
                Log.Error(Loc.Get("Export_ModelPrefix") + model.Path + ": " + ex);
            }
        }
        return failed;
    }

    private static string ExportModel(UIApplication ui, ModelExportModelSettings model, string outputDir)
    {
        if (string.IsNullOrWhiteSpace(model.Path))
            throw new InvalidOperationException(Loc.Get("Export_ModelPathMissing"));
        if (model.Path.IndexOf("://", StringComparison.Ordinal) < 0 && !File.Exists(model.Path))
            throw new FileNotFoundException(Loc.Get("Error_FileNotFound"), model.Path);

        var format = string.IsNullOrWhiteSpace(model.Format) ? ModelExportFormats.RvtDetached : model.Format;
        var outputName = FileNameTemplate.Sanitize(string.IsNullOrWhiteSpace(model.OutputName)
            ? Path.GetFileNameWithoutExtension(model.Path)
            : model.OutputName);
        if (IsServerPath(outputDir) && format != ModelExportFormats.RvtCentral)
            throw new InvalidOperationException(Loc.Get("Export_RevitServerHint"));
        if (format == ModelExportFormats.RvtPackage)
        {
            var summary = ModelExportPackage.Export(model.Path, outputDir, outputName);
            return Loc.Format("Export_DoneRvtPackage", summary.Links, summary.Missing);
        }

        if (IsRvt(format) && FindOpenDocument(ui, model.Path) != null)
            throw new InvalidOperationException(Loc.Get("Export_CloseSourceBeforeRvt"));

        using (var opened = OpenDocument(ui, model.Path, format == ModelExportFormats.RvtAudit))
        {
            var doc = opened.Document;
            switch (format)
            {
                case ModelExportFormats.RvtDetached:
                case ModelExportFormats.RvtCentral:
                case ModelExportFormats.RvtAudit:
                case ModelExportFormats.RvtCleanup:
                    if (format == ModelExportFormats.RvtCleanup)
                        Cleanup(doc);
                    var target = CombineOutputPath(outputDir, outputName + ".rvt");
                    SaveRvt(doc, target, format == ModelExportFormats.RvtCentral);
                    if (format == ModelExportFormats.RvtAudit)
                    {
                        var report = Path.Combine(outputDir, outputName + "_проверка.xlsx");
                        ModelExportReport.Write(doc, model.Path, report);
                        return Loc.Get("Export_DoneRvtAudit");
                    }
                    return format == ModelExportFormats.RvtCleanup ? Loc.Get("Export_DoneRvtCleanup") : Loc.Get("Export_DoneRvt");
                case ModelExportFormats.Nwc:
                    var nwcCount = ExportNwc(doc, model, outputDir, outputName);
                    return Loc.Format("Export_DoneNwc", nwcCount);
                case ModelExportFormats.Ifc:
                    var ifcCount = ExportIfc(doc, model, outputDir, outputName);
                    return Loc.Format("Export_DoneIfc", ifcCount);
                default:
                    throw new InvalidOperationException(Loc.Get("Export_UnknownFormat") + format);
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

    private static void SaveRvt(Document doc, string target, bool central)
    {
        if (!IsServerPath(target))
            Directory.CreateDirectory(Path.GetDirectoryName(target));
        var options = new SaveAsOptions
        {
            OverwriteExistingFile = true,
            Compact = true,
            MaximumBackups = 1
        };
        options.SetWorksharingOptions(new WorksharingSaveAsOptions
        {
            SaveAsCentral = central,
            ClearTransmitted = true
        });
        if (IsServerPath(target))
            doc.SaveAs(ModelPathUtils.ConvertUserVisiblePathToModelPath(target), options);
        else
        {
            doc.SaveAs(target, options);
            UnloadRevitLinks(target);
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

    private static int ExportNwc(Document doc, ModelExportModelSettings model, string outputDir, string outputName)
    {
        var exports = ViewExports(doc, model, outputName, true);
        foreach (var export in exports)
        {
            var options = new NavisworksExportOptions
            {
                ExportScope = NavisworksExportScope.View,
                ViewId = export.View.Id,
                ConvertElementProperties = true,
                Parameters = NavisworksParameters.All,
                ExportElementIds = true,
                ExportLinks = true,
                ExportParts = true,
                ExportRoomGeometry = true,
                ExportRoomAsAttribute = true,
                Coordinates = NavisworksCoordinates.Shared
            };
            ExportFile.Write(outputDir, export.OutputName, ".nwc", stage =>
            {
                doc.Export(stage, export.OutputName, options);
                return true;
            }, Loc.Get("Error_NwcNotCreated"));
        }
        return exports.Count;
    }

    private static int ExportIfc(Document doc, ModelExportModelSettings model, string outputDir, string outputName)
    {
        var exports = ViewExports(doc, model, outputName, false);
        foreach (var export in exports)
        {
            var options = new IFCExportOptions
            {
                ExportBaseQuantities = true,
                SpaceBoundaryLevel = 0,
                WallAndColumnSplitting = false
            };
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

                    if (rollbackStatus != TransactionStatus.RolledBack)
                        throw new InvalidOperationException(error);
                    return exported;
                }
            }, Loc.Get("Error_IfcNotCreated"));
        }
        return exports.Count;
    }

    private class ViewExport
    {
        public View3D View;
        public string OutputName;
    }

    private static List<ViewExport> ViewExports(Document doc, ModelExportModelSettings model,
        string outputName, bool requireView)
    {
        var views = new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>()
            .Where(v => !v.IsTemplate).ToList();
        var result = new List<ViewExport>();
        foreach (var configured in model.Views ?? new List<ModelExportViewSettings>())
        {
            var view = views.FirstOrDefault(v => string.Equals(v.Name, configured.ViewName, StringComparison.OrdinalIgnoreCase));
            if (view == null)
                throw new InvalidOperationException(Loc.Get("Navis_3dViewNotFound") + configured.ViewName);
            var name = string.IsNullOrWhiteSpace(configured.OutputName) ? outputName + "_" + view.Name : configured.OutputName;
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
        if (defaultView == null)
            throw new InvalidOperationException(Loc.Get("Navis_No3dViewForNwc"));
        result.Add(new ViewExport { View = defaultView, OutputName = outputName });
        return result;
    }

    private static void Cleanup(Document doc)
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
            tx.Commit();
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
            using (var opened = OpenDocument(ui, model.Path, false))
            {
                var views = new FilteredElementCollector(opened.Document).OfClass(typeof(View3D)).Cast<View3D>()
                    .Where(v => !v.IsTemplate).Select(v => v.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
                vm.SetAvailableViews(model, views);
                vm.Status = Loc.Format("Navis_ViewsLoaded", views.Count);
            }
        }
        catch (Exception ex)
        {
            vm.Status = Loc.Get("Export_ErrorLoadingViews") + ex.Message;
        }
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

    private static OpenedDocument OpenDocument(UIApplication ui, string path, bool audit)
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
        var document = ui.Application.OpenDocumentFile(modelPath, options);
        return new OpenedDocument(document, true);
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
