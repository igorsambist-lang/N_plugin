using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using NPlugin.Core;
using NPlugin.Core.Documentation;
using NPlugin.Core.Parametrization;
using NPlugin.Services.Documentation;
using NPlugin.Infrastructure;
using NPlugin.Services;
using NPlugin.Services.Documentation.Dimensions;
using NPlugin.UI.ViewModels;

namespace NPlugin.Revit.ModelAudit;

public sealed class ModelAudit : IExternalApplication
{
    private static string Output => Environment.GetEnvironmentVariable("NPLUGIN_MODEL_AUDIT_OUTPUT");
    private static void Log(string message) => File.AppendAllText(Path.Combine(Output, "audit.log"), DateTime.Now.ToString("HH:mm:ss") + " " + message + Environment.NewLine);
    public Result OnStartup(UIControlledApplication app) { PluginAssemblyResolver.Install(Path.GetDirectoryName(typeof(ModelAudit).Assembly.Location)); app.Idling += Audit; return Result.Succeeded; }
    public Result OnShutdown(UIControlledApplication app) => Result.Succeeded;
    private static void Audit(object sender, IdlingEventArgs args)
    {
        var ui = (UIApplication)sender; ui.Idling -= Audit;
        Document doc = null;
        try
        {
            Log("START " + typeof(PrintService).Assembly.Location);
            var path = Environment.GetEnvironmentVariable("NPLUGIN_MODEL_AUDIT_RVT");
            var options = new OpenOptions();
            if (BasicFileInfo.Extract(path).IsWorkshared) options.DetachFromCentralOption = DetachFromCentralOption.DetachAndDiscardWorksets;
            doc = ui.Application.OpenDocumentFile(ModelPathUtils.ConvertUserVisiblePathToModelPath(path), options);
            Log("MODEL " + doc.Title);
            var parameterOnly = Environment.GetEnvironmentVariable("NPLUGIN_MODEL_AUDIT_PARAMETER_ONLY") == "1";
            if (parameterOnly) { Check("PARAM", () => CheckParametrization(doc)); Check("PRINT", () => CheckPrint(doc)); Log("DONE"); return; }
            var extraOnly = Environment.GetEnvironmentVariable("NPLUGIN_MODEL_AUDIT_EXTRA_ONLY") == "1";
            if (extraOnly) { Check("PRINT", () => CheckPrint(doc)); Check("SHEET COPY", () => CheckSheetCopy(doc)); Check("OWNERSHIP", () => CheckOwnership(doc)); Check("SCHEDULE", () => CheckSchedule(doc)); Check("MEP", () => CheckMepConnections(doc)); Log("DONE"); return; }
            var printOnly = Environment.GetEnvironmentVariable("NPLUGIN_MODEL_AUDIT_PRINT_ONLY") == "1";
            if (printOnly) { Check("PRINT", () => CheckPrint(doc)); Log("DONE"); return; }
            var equipmentOnly = Environment.GetEnvironmentVariable("NPLUGIN_MODEL_AUDIT_EQUIPMENT_ONLY") == "1";
            var dimensionsOnly = Environment.GetEnvironmentVariable("NPLUGIN_MODEL_AUDIT_DIMENSIONS_ONLY") == "1";
            if (!equipmentOnly && !dimensionsOnly) Check("INDEX", CheckIndex);
            if (!equipmentOnly && !dimensionsOnly) Check("PRINT", () => CheckPrint(doc));
            if (!equipmentOnly && !dimensionsOnly) Check("NAVIS", () => CheckNavis(doc));
            if (!equipmentOnly && !dimensionsOnly) Check("PARAM", () => CheckParametrization(doc));
            if (dimensionsOnly && Environment.GetEnvironmentVariable("NPLUGIN_MODEL_AUDIT_RECHECK_PARAM") == "1")
            {
                Check("PARAM", () => CheckParametrization(doc));
                Check("PRINT", () => CheckPrint(doc));
            }
            var plans = new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>().Where(view => !view.IsTemplate && (view.ViewType == ViewType.FloorPlan || view.ViewType == ViewType.EngineeringPlan || view.ViewType == ViewType.CeilingPlan)).ToList();
            var requestedView = Environment.GetEnvironmentVariable("NPLUGIN_MODEL_AUDIT_PLAN");
            var selectedPlans = string.IsNullOrWhiteSpace(requestedView) ? plans.Take(24) : plans.Where(view => view.Name == requestedView);
            var plan = selectedPlans.Select(view => new { View = view, Count = new FilteredElementCollector(doc, view.Id).OfClass(typeof(MEPCurve)).GetElementCount() }).OrderByDescending(item => item.Count).FirstOrDefault();
            Log($"PLANS {plans.Count}, tested={plan?.View.Name}, curves={plan?.Count}");
            var resumeOnly = Environment.GetEnvironmentVariable("NPLUGIN_MODEL_AUDIT_RESUME_ONLY") == "1";
            if (plan != null && dimensionsOnly) Check("DIM", () => CheckDimensions(doc, plan.View));
            else if (plan != null && resumeOnly) Check("DIM RESUME", () => CheckDimensionResume(doc, plan.View));
            else if (plan != null) { Check("TAG", () => CheckTags(doc, plan.View)); Check("TAG CREATE", () => CheckTagCreation(doc, plan.View)); if (!equipmentOnly || Environment.GetEnvironmentVariable("NPLUGIN_MODEL_AUDIT_FINAL_DIMENSIONS") == "1") Check("DIM", () => CheckDimensions(doc, plan.View)); }
            Log("DONE");
        }
        catch (Exception ex) { Log("FATAL " + ex); }
        finally { if (doc != null) doc.Close(false); File.WriteAllText(Path.Combine(Output, "finished.txt"), "done"); }
    }
    private static void Check(string name, Action action) { try { action(); } catch (Exception e) { Log(name + " FAILED " + e); } }
    private static object Invoke(Type type, string method, object instance, params object[] parameters) => type.GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance).Invoke(instance, parameters);
    private static void CheckIndex()
    {
        var random = new Random(42);
        OutlineUV Box(double maxSize)
        {
            var x = random.NextDouble() * 400 - 200; var y = random.NextDouble() * 400 - 200;
            return new OutlineUV(new UV(x, y), new UV(x + random.NextDouble() * maxSize, y + random.NextDouble() * maxSize));
        }
        var boxes = Enumerable.Range(0, 3000).Select(i => Box(i % 100 == 0 ? 5000 : 12)).ToList();
        var type = typeof(SmartDimensionEngine).Assembly.GetType("NPlugin.Services.Documentation.Dimensions.OutlineSpatialIndex");
        if (type == null) { Log("INDEX unavailable in this build"); return; }
        var index = Activator.CreateInstance(type, new object[] { boxes, 12.0 });
        var method = type.GetMethod("Intersects"); var mismatches = 0;
        for (var i = 0; i < 1000; i++)
        {
            var query = Box(i % 100 == 0 ? 5000 : 8);
            if ((bool)method.Invoke(index, new object[] { query }) != boxes.Any(box => box.Intersects(query))) mismatches++;
        }
        Log($"INDEX queries=1000 mismatches={mismatches}");
    }
    private static void CheckPrint(Document doc)
    {
        var vm = new BatchPrintViewModel(); var timer = Stopwatch.StartNew();
        Invoke(typeof(PrintService), "LoadSheets", null, doc, vm);
        var count = vm.Sheets.Count; Log($"PRINT sheets={count} ms={timer.ElapsedMilliseconds}");
        if (count == 0) return;
        var set = new FilteredElementCollector(doc).OfClass(typeof(ViewSheetSet)).Cast<ViewSheetSet>().FirstOrDefault(s => s.Views.Cast<View>().OfType<ViewSheet>().Any(v => !v.IsPlaceholder && v.CanBePrinted));
        if (set != null)
        {
            var expected = set.Views.Cast<View>().OfType<ViewSheet>().Count(v => !v.IsPlaceholder && v.CanBePrinted);
            vm.SelectedSheetSet = set.Name; Log($"PRINT selectedSet={set.Name} filtered={vm.Sheets.Count} expected={expected}");
        }
        else
        {
            var id = vm.Sheets[0].Id; vm.SetParamValues(new[] { new KeyValuePair<string, string>("$set$audit|" + id, "") });
            vm.SelectedSheetSet = "audit"; Log($"PRINT synthetic filtered={vm.Sheets.Count} expected=1");
        }
        vm.SelectedSheetSet = null; Log($"PRINT cleared={vm.Sheets.Count} expected={count}");
        vm.GroupByFormat = true; Log("PRINT formatFolder=" + vm.CaptureSettings().GroupByFormat);
        var pdfDir = Path.Combine(Output, "PDF"); Directory.CreateDirectory(pdfDir);
        var sheet = (ViewSheet)doc.GetElement(Ids.Of(vm.Sheets[0].Id));
        var pdf = PrintExportEngine.ExportSheet(doc, sheet, "PDF", vm.CaptureSettings(), Path.Combine(pdfDir, "audit-sheet"));
        Log($"PRINT PDF exists={File.Exists(pdf)} bytes={(File.Exists(pdf) ? new FileInfo(pdf).Length : 0)}");
        var previous = File.ReadAllBytes(pdf);
        var duplicate = PrintExportEngine.ExportSheet(doc, sheet, "PDF", vm.CaptureSettings(), Path.Combine(pdfDir, "audit-sheet"));
        if (duplicate == pdf || !File.Exists(duplicate) || new FileInfo(duplicate).Length == 0 || !previous.SequenceEqual(File.ReadAllBytes(pdf)))
            throw new InvalidOperationException("Duplicate PDF export replaced or lost a file.");
        Log($"PRINT repeat PDF previousPreserved=True new={Path.GetFileName(duplicate)} bytes={new FileInfo(duplicate).Length}");
        var formats = Environment.GetEnvironmentVariable("NPLUGIN_MODEL_AUDIT_FORMATS");
        if (!string.IsNullOrWhiteSpace(formats)) foreach (var format in formats.Split(','))
        {
            Check("PRINT " + format, () =>
            {
                var directory = Path.Combine(Output, format); Directory.CreateDirectory(directory);
                var exported = PrintExportEngine.ExportSheet(doc, sheet, format, vm.CaptureSettings(), Path.Combine(directory, "audit-sheet"));
                if (!File.Exists(exported) || new FileInfo(exported).Length == 0) throw new InvalidOperationException("No export file");
                Log($"PRINT {format} exists=True bytes={new FileInfo(exported).Length}");
                if (format == "DWF")
                {
                    var views = new ViewSet(); views.Insert(sheet);
                    var combined = PrintExportEngine.ExportCombined(doc, views, format, vm.CaptureSettings(), Path.Combine(directory, "audit-combined"));
                    if (!File.Exists(combined) || new FileInfo(combined).Length == 0) throw new InvalidOperationException("No combined DWF export file.");
                    Log($"PRINT DWF combined bytes={new FileInfo(combined).Length}");
                }
            });
        }
    }
    private static void CheckNavis(Document doc)
    {
        var vm = new NavisworksViewModel(); Invoke(typeof(NavisworksViewService), "LoadViews", null, doc, vm);
        Log($"NAVIS templates={vm.Views.Count} selected={vm.SelectedView?.Name} hideLinks={vm.HideLinks} status={vm.Status}");
        if (vm.SelectedView == null) return;
        vm.NewName = "NPlugin audit NWC"; vm.HideLinks = true;
        var exportNwc = Environment.GetEnvironmentVariable("NPLUGIN_MODEL_AUDIT_NWC") == "1";
        if (exportNwc && OptionalFunctionalityUtils.IsNavisworksExporterAvailable()) { vm.ExportNwc = true; vm.NwcFolder = Path.Combine(Output, "NWC"); }
        Invoke(typeof(NavisworksViewService), "Create", null, doc, vm.CaptureSettings(), vm);
        var v = new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>().FirstOrDefault(x => x.Name == vm.NewName);
        if (v != null)
        {
            Invoke(typeof(NavisworksViewService), "Create", null, doc, vm.CaptureSettings(), vm);
            var after = new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>().Where(x => x.Name.StartsWith(vm.NewName, StringComparison.Ordinal)).ToList();
            if (after.Count != 1 || after[0].Id != v.Id) throw new InvalidOperationException("Navisworks view was duplicated on update.");
            Log("NAVIS repeated update preserved view ID");
            if (vm.ExportNwc)
            {
                var files = Directory.GetFiles(vm.NwcFolder, "*.nwc");
                if (files.Length != 2 || files.Any(file => new FileInfo(file).Length == 0)) throw new InvalidOperationException("NWC repeat export missing or empty: " + vm.Status);
                Log("NAVIS NWC outputs=" + string.Join(",", files.Select(file => Path.GetFileName(file) + ":" + new FileInfo(file).Length)));
            }
        }
        if (v != null) Log($"NAVIS created={v.Name} visibleLinks={new FilteredElementCollector(doc, v.Id).OfClass(typeof(RevitLinkInstance)).GetElementCount()}");
        else Log("NAVIS failed " + vm.Status);
    }
    private static void CheckSheetCopy(Document doc)
    {
        var source = new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>().FirstOrDefault(sheet => !sheet.IsPlaceholder && sheet.GetAllViewports().Count > 0);
        if (source == null) { Log("SHEET COPY SKIP no populated sheet"); return; }
        using var group = new TransactionGroup(doc, "Audit sheet copy"); group.Start();
        try
        {
            var number = "AUDIT-" + Guid.NewGuid().ToString("N").Substring(0, 6);
            var warnings = new List<string>(); ElementId id;
            using (var tx = new Transaction(doc, "Audit sheet copy"))
            {
                tx.Start();
                id = (ElementId)Invoke(typeof(SheetCopyService), "CopySheet", null, doc, source, 1, number, new SheetCopySettings(), ViewUtils.GetViewNames(doc), warnings);
                if (tx.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Sheet copy was rolled back.");
            }
            var copy = doc.GetElement(id) as ViewSheet;
            if (copy == null || copy.SheetNumber != number) throw new InvalidOperationException("Copied sheet missing or wrong number.");
            Log($"SHEET COPY created=True sourceViews={source.GetAllViewports().Count} copiedViews={copy.GetAllViewports().Count} warnings={warnings.Count}");
            foreach (var warning in warnings) Log("SHEET COPY WARNING " + warning);
            if (copy.GetAllViewports().Count != source.GetAllViewports().Count) throw new InvalidOperationException("Sheet copy omitted one or more viewports.");
        }
        finally { group.RollBack(); }
    }

    private static void CheckOwnership(Document doc)
    {
        using var group = new TransactionGroup(doc, "Audit annotation ownership"); group.Start();
        try
        {
            using var tx = new Transaction(doc, "Audit ownership"); tx.Start();
            var family = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>().First(t => t.ViewFamily == ViewFamily.Drafting);
            var view = ViewDrafting.Create(doc, family.Id);
            var type = new FilteredElementCollector(doc).OfClass(typeof(TextNoteType)).Cast<TextNoteType>().First();
            var manual = TextNote.Create(doc, view.Id, XYZ.Zero, "Manual note", type.Id);
            var table = TextNote.Create(doc, view.Id, new XYZ(1, 0, 0), "Imported table", type.Id);
            var aero = TextNote.Create(doc, view.Id, new XYZ(2, 0, 0), "Calculation note", type.Id);
            var manualId = manual.Id; var tableId = table.Id; var aeroId = aero.Id;
            Invoke(typeof(TableImportService), "TagOwnedElement", null, table);
            var ownership = typeof(NPlugin.Services.Aerodynamics.AeroUtils).Assembly.GetType("NPlugin.Services.Aerodynamics.AeroAnnotationOwnership");
            Invoke(ownership, "Mark", null, aero);
            if (!(bool)Invoke(ownership, "IsOwned", null, aero) || (bool)Invoke(ownership, "IsOwned", null, manual)) throw new InvalidOperationException("Aero ownership classification failed.");
            if (!(bool)Invoke(typeof(TableImportService), "IsOwnedElement", null, table)) throw new InvalidOperationException("Table tag not attached.");
            if (tx.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Ownership setup was not committed.");
            using var cleanup = new Transaction(doc, "Audit table cleanup"); cleanup.Start();
            Invoke(typeof(TableImportService), "ClearView", null, doc, view);
            doc.Regenerate();
            Log($"OWNERSHIP table={doc.GetElement(tableId) != null} manual={doc.GetElement(manualId) != null} aero={doc.GetElement(aeroId) != null}");
            if (doc.GetElement(tableId) != null || doc.GetElement(manualId) == null || doc.GetElement(aeroId) == null) throw new InvalidOperationException("Table cleanup affected manual or aerodynamic text.");
            cleanup.RollBack();
            Log("OWNERSHIP table-only cleanup and aerodynamic ownership passed");
        }
        finally { group.RollBack(); }
    }

    private static void CheckSchedule(Document doc)
    {
        var schedule = new FilteredElementCollector(doc).OfClass(typeof(ViewSchedule)).Cast<ViewSchedule>().FirstOrDefault(view => !view.IsTemplate && !view.IsTitleblockRevisionSchedule);
        if (schedule == null) { Log("SCHEDULE SKIP no schedule"); return; }
        var workbookType = typeof(ScheduleExportService).Assembly.GetReferencedAssemblies().Where(a => a.Name == "ClosedXML").Select(Assembly.Load).Single().GetType("ClosedXML.Excel.XLWorkbook");
        using var workbook = (IDisposable)Activator.CreateInstance(workbookType);
        var path = Path.Combine(Output, "audit-schedule.xlsx");
        Invoke(typeof(ScheduleExportService), "WriteSchedule", null, workbook, schedule, "Audit");
        workbookType.GetMethod("SaveAs", new[] { typeof(string) }).Invoke(workbook, new object[] { path });
        if (!File.Exists(path) || new FileInfo(path).Length == 0) throw new InvalidOperationException("Schedule file missing.");
        Log($"SCHEDULE exported={schedule.Name} bytes={new FileInfo(path).Length}");
    }

    private static void CheckMepConnections(Document doc)
    {
        var curve = new FilteredElementCollector(doc).OfClass(typeof(MEPCurve)).Cast<MEPCurve>().FirstOrDefault(element => MepGeometry.GetConnectors(element).Any(connector => connector.ConnectorType != ConnectorType.Logical && connector.IsConnected && connector.AllRefs.Cast<Connector>().Any(other => other.Owner != null && other.Owner.Id != element.Id && other.ConnectorType != ConnectorType.Logical && (other.Owner is MEPCurve || other.Owner is FamilyInstance))));
        if (curve == null) { Log("MEP SKIP no physical connection"); return; }
        var snapshot = Invoke(typeof(MepEditService), "CaptureConnections", null, (object)new Element[] { curve });
        Invoke(typeof(MepEditService), "VerifyConnections", null, doc, snapshot);
        var first = MepGeometry.GetConnectors(curve).First(connector => connector.ConnectorType != ConnectorType.Logical && connector.IsConnected && connector.AllRefs.Cast<Connector>().Any(other => other.Owner != null && other.Owner.Id != curve.Id && other.ConnectorType != ConnectorType.Logical && (other.Owner is MEPCurve || other.Owner is FamilyInstance)));
        var second = first.AllRefs.Cast<Connector>().First(other => other.Owner != null && other.Owner.Id != curve.Id && other.ConnectorType != ConnectorType.Logical && (other.Owner is MEPCurve || other.Owner is FamilyInstance));
        using var tx = new Transaction(doc, "Test rejected broken connection"); tx.Start();
        try
        {
            first.DisconnectFrom(second); doc.Regenerate();
            try { Invoke(typeof(MepEditService), "VerifyConnections", null, doc, snapshot); }
            catch (TargetInvocationException ex) when (ex.InnerException is InvalidOperationException) { Log("MEP broken connection detected; rollback"); return; }
            throw new InvalidOperationException("MEP verification accepted a disconnected element.");
        }
        finally { tx.RollBack(); }
    }

    private static void CheckParametrization(Document doc)
    {
        var pipe = new FilteredElementCollector(doc).OfClass(typeof(Autodesk.Revit.DB.Plumbing.Pipe)).Cast<Autodesk.Revit.DB.Plumbing.Pipe>()
            .FirstOrDefault(p => p.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS) is { IsReadOnly: false });
        if (pipe == null) { Log("PARAM SKIP no writable pipe comments"); return; }
        using var group = new TransactionGroup(doc, "Parameter audit");
        group.Start();
        try
        {
            var comments = pipe.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
            var marker = "NPLUGIN_AUDIT_" + Guid.NewGuid().ToString("N");
            using (var tx = new Transaction(doc, "Audit seed")) { tx.Start(); comments.Set(marker); tx.Commit(); }
            var config = new ParametrizationConfig { Scope = ParametrizationScope.Document, RollbackOnError = true };
            var strategy = new ParametrizationStrategy { Categories = "OST_PipeCurves", ParameterFilter = "ALL_MODEL_INSTANCE_COMMENTS=" + marker };
            strategy.Rules.Add(new ParametrizationRule { Formula = "$[ALL_MODEL_INSTANCE_COMMENTS]=\"NPLUGIN_AUDIT_RESULT\"" });
            strategy.Rules.Add(new ParametrizationRule { Formula = "$[NPLUGIN_PARAMETER_DOES_NOT_EXIST]=1", ParameterFilter = "ALL_MODEL_INSTANCE_COMMENTS=NPLUGIN_AUDIT_RESULT" });
            config.Strategies.Add(strategy);
            var vm = new ParametrizationViewModel(); var uidoc = new UIDocument(doc);
            Invoke(typeof(ParametrizationService), "Run", null, uidoc, config, false, vm);
            if (comments.AsString() != marker) throw new InvalidOperationException("Atomic parameter rule failed to roll back.");
            Log("PARAM atomic rollback preserved seed");
            strategy.Rules.RemoveAt(1);
            Invoke(typeof(ParametrizationService), "Run", null, uidoc, config, true, vm);
            if (comments.AsString() != marker) throw new InvalidOperationException("Parameter check modified model.");
            Invoke(typeof(ParametrizationService), "Run", null, uidoc, config, false, vm);
            if (comments.AsString() != "NPLUGIN_AUDIT_RESULT") throw new InvalidOperationException("Parameter write failed: " + vm.Status);
            Log("PARAM check/write passed");
        }
        finally { group.RollBack(); }
    }

    private static void CheckTags(Document doc, ViewPlan plan)
    {
        var vm = new TagSolverViewModel(true) { UseActiveView = false };
        vm.AvailableViews.Add(new TagViewRow { Id = Ids.GetValue(plan.Id), Name = plan.Name, IsSelected = true });
        var service = new TagSolverService(null, vm); Invoke(typeof(TagSolverService), "Load", service, doc);
        foreach (var row in vm.Categories) Log($"TAG {row.Name} elements={row.Count} types={row.TagTypes.Count}");
        var equipment = new FilteredElementCollector(doc, plan.Id).OfCategory(BuiltInCategory.OST_MechanicalEquipment).WhereElementIsNotElementType().GetElementCount();
        Log($"TAG categories={vm.Categories.Count} equipmentInView={equipment}");
    }
    private static void CheckTagCreation(Document doc, ViewPlan plan)
    {
        using (var rollback = new TransactionGroup(doc, "Audit actual tags"))
        {
            rollback.Start();
            ViewPlan view;
            using (var tx = new Transaction(doc, "Audit duplicate view"))
            {
                tx.Start(); view = (ViewPlan)doc.GetElement(plan.Duplicate(ViewDuplicateOption.Duplicate));
                view.Name = "NPlugin audit category marks"; view.ViewTemplateId = ElementId.InvalidElementId; tx.Commit();
            }
            var service = new TagSolverService(null, new TagSolverViewModel(true));
            var roots = (List<TagGroup>)Invoke(typeof(TagSolverService), "BuildGroups", service, doc, new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType().ToElements());
            var equipmentOnly = Environment.GetEnvironmentVariable("NPLUGIN_MODEL_AUDIT_EQUIPMENT_ONLY") == "1";
            foreach (var root in roots)
            {
                if (equipmentOnly && root.Key != "CAT:OST_MechanicalEquipment") continue;
                if (root.TagSymbols.Count == 0) { Log("TAG CREATE missing family " + root.Name); continue; }
                var sample = root.Elements.Take(2).ToList(); root.Elements = sample;
                using (var tx = new Transaction(doc, "Audit category " + root.Name))
                {
                    tx.Start();
                    var report = PlanTaggingEngine.Apply(view, new List<TagGroup> { root }, new PipeTaggingOptions { PipeIsSegment = true, TagVerticalPipes = true }, PlanTaggingMode.AddMissing, true, false, true);
                    Log($"TAG CREATE {root.Name} sample={sample.Count} created={report.Created} failed={report.Failed} issues={report.Issues.Count}");
                    foreach (var issue in report.Issues.Take(2)) Log("TAG ISSUE " + issue);
                    foreach (var tag in new FilteredElementCollector(doc, view.Id).OfClass(typeof(IndependentTag)).Cast<IndependentTag>().Where(t => t.OwnerViewId == view.Id))
                    {
                        Log($"TAG NATIVE {root.Name} text={tag.TagText} type={doc.GetElement(tag.GetTypeId())?.Name}");
                        if (!TagTextValidator.IsReadable(tag.TagText)) throw new InvalidOperationException("Empty native tag text: " + tag.TagText);
                    }
                    tx.RollBack();
                }
            }
            rollback.RollBack();
        }
    }
    private static void CheckDimensionResume(Document doc, ViewPlan plan)
    {
        var sources = new List<DimensionSource> { new DimensionSource { Kind = DimensionSourceKind.Host, Priority = 30 } };
        foreach (var link in new FilteredElementCollector(doc, plan.Id).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>().Where(v => v.GetLinkDocument() != null))
            sources.Add(new DimensionSource { Link = link, Kind = DimensionSourceKind.OtherLink, Priority = 10 });
        var settings = SmartDimensionSettings.CreateDefault();
        settings.KeepCompletedOnCancel = true;
        int Count() => new FilteredElementCollector(doc, plan.Id).OfClass(typeof(Dimension)).GetElementCount();
        var before = Count();
        var processed = 0; var timer = Stopwatch.StartNew(); SmartDimensionReport report = null;
        SmartDimensionService.RunBatch(new[] { plan }, settings, sources, false, () => processed >= 12 || timer.Elapsed.TotalSeconds > 90,
            (view, value) => report = value, (view, error) => throw new InvalidOperationException(error),
            text => { }, (current, maximum) => processed = current);
        var saved = Count() - before;
        if (report == null || saved != report.Created || saved <= 0) throw new InvalidOperationException($"Cancel did not preserve created dimensions: {saved}/{report?.Created}.");
        Log($"DIM RESUME saved={saved} processed={processed} elapsed={timer.Elapsed.TotalSeconds:F1}s");
        processed = 0; timer.Restart(); report = null;
        SmartDimensionService.RunBatch(new[] { plan }, settings, sources, false, () => processed >= 12 || timer.Elapsed.TotalSeconds > 90,
            (view, value) => report = value, (view, error) => throw new InvalidOperationException(error), text => { }, (current, maximum) => processed = current);
        Log($"DIM RESUME again created={report?.Created} duplicates={report?.Duplicates} total={Count() - before}");
        if (report == null || report.Duplicates <= 0) throw new InvalidOperationException("Resume did not recognize prior native dimensions.");
    }

    private static void CheckDimensions(Document doc, ViewPlan plan)
    {
        var sources = new List<DimensionSource> { new DimensionSource { Kind = DimensionSourceKind.Host, Priority = 30 } };
        foreach (var link in new FilteredElementCollector(doc, plan.Id).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>().Where(v => v.GetLinkDocument() != null)) sources.Add(new DimensionSource { Link = link, Kind = DimensionSourceKind.OtherLink, Priority = 10 });
        var settings = SmartDimensionSettings.CreateDefault(); var timer = Stopwatch.StartNew(); var ticks = 0; var processed = 0;
        var maxSeconds = int.TryParse(Environment.GetEnvironmentVariable("NPLUGIN_MODEL_AUDIT_SECONDS"), out var seconds) ? seconds : 90;
        var maxTargets = int.TryParse(Environment.GetEnvironmentVariable("NPLUGIN_MODEL_AUDIT_TARGETS"), out var targets) ? targets : 30;
        using (var tx = new TransactionGroup(doc, "Audit dimension iteration"))
        {
            tx.Start(); var result = SmartDimensionEngine.Run(plan, settings, sources, false, () => timer.Elapsed.TotalSeconds >= maxSeconds || processed >= maxTargets, text => { if (++ticks % 10 == 1) Log("DIM phase " + text); }, (done,total) => { processed = done; if (done % 5 == 0) Log($"DIM {done}/{total} elapsed={timer.Elapsed.TotalSeconds:F1}s"); });
            tx.RollBack(); Log($"DIM bounded progress={processed} callbacks={ticks} created={result.Created} elapsed={timer.Elapsed.TotalSeconds:F1}s cancelled={timer.Elapsed.TotalSeconds>=maxSeconds || processed>=maxTargets}");
        }
    }
}
