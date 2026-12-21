using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using NPlugin.Core;
using NPlugin.Core.Documentation;
using NPlugin.Core.Parametrization;
using NPlugin.Services;
using NPlugin.Services.Documentation.Dimensions;
using NPlugin.UI.ViewModels;
using NPlugin.UI.Views;

namespace NPlugin.Revit.DocumentationAudit;

internal static class CorrectionAudit
{
    public static void Run(UIApplication ui, Document doc, ViewPlan source, XYZ center, string output, Action<string> log)
    {
        var sameDocument = ui.Application.Documents.Cast<Document>().First(document => document.Equals(doc));
        log($"DOC identity referenceEquals={ReferenceEquals(doc, sameDocument)} equals={doc.Equals(sameDocument)}");
        RunCase("PRINT", () => Print(doc, output, log), log);
        RunCase("NAVIS", () => Navis(doc, log), log);
        RunCase("PARAM", () => Parametrize(doc, log), log);
        ViewPlan plan;
        using (var tx = new Transaction(doc, "Limited regression plan"))
        {
            tx.Start();
            plan = (ViewPlan)doc.GetElement(source.Duplicate(ViewDuplicateOption.Duplicate));
            plan.Name = "NPlugin correction audit";
            plan.ViewTemplateId = ElementId.InvalidElementId;
            plan.Scale = 100;
            var crop = plan.CropBox;
            var local = crop.Transform.Inverse.OfPoint(center);
            crop.Min = new XYZ(local.X - 8, local.Y - 8, crop.Min.Z);
            crop.Max = new XYZ(local.X + 8, local.Y + 8, crop.Max.Z);
            plan.CropBox = crop;
            plan.CropBoxActive = true;
            tx.Commit();
        }
        RunCase("DIMENSION", () => Dimensions(doc, sameDocument, plan, log), log);
        EventHandler<DialogBoxShowingEventArgs> dialog = (_, args) =>
        {
            if (args is TaskDialogShowingEventArgs task && (task.Message.Contains("марок", StringComparison.OrdinalIgnoreCase) || task.Message.Contains("tags", StringComparison.OrdinalIgnoreCase) || task.Message.Contains("видов", StringComparison.OrdinalIgnoreCase)))
            { log("TAG summary dialog acknowledged"); args.OverrideResult((int)TaskDialogResult.Ok); }
        };
        ui.DialogBoxShowing += dialog;
        try
        {
            RunCase("PLAN TAG", () => Tag(doc, sameDocument, plan, true, log), log);
            var three = new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>().FirstOrDefault(v => !v.IsTemplate && v.IsLocked && !v.IsPerspective && new FilteredElementCollector(doc, v.Id).OfClass(typeof(Pipe)).GetElementCount() > 0);
            if (three != null) RunCase("3D TAG", () => Tag(doc, sameDocument, Crop3D(doc, three), false, log), log);
            else log("3D TAG SKIP no locked source with pipes");
        }
        finally { ui.DialogBoxShowing -= dialog; }
    }

    private static View3D Crop3D(Document doc, View3D source)
    {
        var pipe = new FilteredElementCollector(doc, source.Id).OfClass(typeof(Pipe)).Cast<Pipe>().First(p => p.Location is LocationCurve);
        var point = ((LocationCurve)pipe.Location).Curve.Evaluate(0.5, true);
        using var tx = new Transaction(doc, "Bounded 3D regression view"); tx.Start();
        var view = (View3D)doc.GetElement(source.Duplicate(ViewDuplicateOption.Duplicate));
        view.Name = "NPlugin correction 3D";
        view.ViewTemplateId = ElementId.InvalidElementId;
        view.SetSectionBox(new BoundingBoxXYZ { Min = point - new XYZ(5, 5, 5), Max = point + new XYZ(5, 5, 5) });
        view.IsSectionBoxActive = true;
        if (!view.IsLocked) view.SaveOrientationAndLock();
        tx.Commit();
        return view;
    }
    private static void RunCase(string name, Action test, Action<string> log)
    {
        try { test(); }
        catch (Exception ex) { log(name + " FAIL " + ex); }
    }

    private static object Invoke(Type type, string name, object instance, params object[] args) => type.GetMethod(name, BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(instance, args);
    private static void Print(Document doc, string output, Action<string> log)
    {
        var vm = new BatchPrintViewModel();
        var timer = Stopwatch.StartNew();
        Invoke(typeof(PrintService), "LoadSheets", null, doc, vm);
        log($"PRINT sheets={vm.Sheets.Count} elapsedMs={timer.ElapsedMilliseconds} named={vm.Sheets.Count(row => !string.IsNullOrWhiteSpace(row.Number) && !string.IsNullOrWhiteSpace(row.Name))} sized={vm.Sheets.Count(row => !string.IsNullOrWhiteSpace(row.Size))} parameters={vm.SheetParameters.Count}");
        var first = vm.Sheets.First();
        var second = vm.Sheets.Skip(1).First();
        var knownName = "NPlugin temporary set audit";
        try
        {
            using var tx = new Transaction(doc, "Create temporary print set");
            tx.Start();
            var print = doc.PrintManager; print.PrintRange = PrintRange.Select;
            var set = new ViewSet(); set.Insert((View)doc.GetElement(new ElementId(first.Id))); set.Insert((View)doc.GetElement(new ElementId(second.Id)));
            print.ViewSheetSetting.CurrentViewSheetSet.Views = set;
            print.ViewSheetSetting.SaveAs(knownName); tx.Commit();
            Invoke(typeof(PrintService), "LoadSheets", null, doc, vm);
            vm.SelectedSheetSet = knownName; vm.ApplySheetSetCommand.Execute(null);
            log($"PRINT set selected={vm.Sheets.Count(row => row.Checked)} exact={vm.Sheets.Where(row => row.Checked).Select(row => row.Id).ToHashSet().SetEquals(new[] { first.Id, second.Id })}");
        }
        catch (Exception ex) { log("PRINT set setup failed " + ex.Message); }
        first.Checked = false;
        Invoke(typeof(PrintService), "LoadSheets", null, doc, vm);
        log($"PRINT refreshSelectionPreserved={!vm.Sheets.First(row => row.Id == first.Id).Checked}");
        var window = new BatchPrintWindow { ShowActivated = false };
        window.VM.SetSheets(vm.Sheets);
        window.Show();
        window.UpdateLayout();
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
        log($"PRINT gridRows={Visuals<GridViewRowPresenter>(window).Count()} headers={Visuals<GridViewColumnHeader>(window).Count()}");
        window.Close();
        var sheet = (ViewSheet)doc.GetElement(new ElementId(first.Id));
        var path = PrintExportEngine.ExportSheet(doc, sheet, "PDF", new BatchPrintSettings(), Path.Combine(output, "audit-sheet"));
        log($"PRINT PDF exists={File.Exists(path)} bytes={(File.Exists(path) ? new FileInfo(path).Length : 0)}");
        var combined = new ViewSet(); combined.Insert(sheet); combined.Insert((View)doc.GetElement(new ElementId(second.Id)));
        var combinedPath = PrintExportEngine.ExportCombined(doc, combined, "PDF", new BatchPrintSettings(), Path.Combine(output, "audit-combined"));
        log($"PRINT combined PDF exists={File.Exists(combinedPath)} bytes={(File.Exists(combinedPath) ? new FileInfo(combinedPath).Length : 0)}");
    }

    private static IEnumerable<T> Visuals<T>(DependencyObject parent) where T : DependencyObject
    {
        if (parent is T match) yield return match;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            foreach (var child in Visuals<T>(VisualTreeHelper.GetChild(parent, i))) yield return child;
    }

    private static void Navis(Document doc, Action<string> log)
    {
        var vm = new NavisworksViewModel();
        Invoke(typeof(NavisworksViewService), "LoadViews", null, doc, vm);
        log($"NAVIS load count={vm.Views.Count} selected={vm.SelectedView?.Name} status={vm.Status}");
        var selected = vm.SelectedView ?? throw new InvalidOperationException("No 3D template");
        var template = (View3D)doc.GetElement(new ElementId(selected.Id));
        log($"NAVIS template={template.IsTemplate} detail={template.DetailLevel} annotation={vm.HideAnnotations} imports={vm.HideImports}");
        vm.FineDetail = false;
        Invoke(typeof(NavisworksViewService), "SaveTemplate", null, doc, vm.CaptureSettings(), vm);
        log($"NAVIS saved detail={template.DetailLevel} status={vm.Status}");
        Invoke(typeof(NavisworksViewService), "LoadViews", null, doc, vm);
        log($"NAVIS reload sameId={vm.SelectedView?.Id == selected.Id} storedDetail={!vm.FineDetail} count={vm.Views.Count}");
        vm.NewName = "NPlugin correction NWC";
        Invoke(typeof(NavisworksViewService), "Create", null, doc, vm.CaptureSettings(), vm);
        var view = new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>().FirstOrDefault(v => !v.IsTemplate && v.Name == vm.NewName);
        log($"NAVIS created={view != null} detail={view?.DetailLevel} section={view?.IsSectionBoxActive} annotations={view?.AreAnnotationCategoriesHidden} imports={view?.AreImportCategoriesHidden} status={vm.Status}");
    }

    private static void Parametrize(Document doc, Action<string> log)
    {
        var pipe = new FilteredElementCollector(doc).OfClass(typeof(Pipe)).Cast<Pipe>().First(p => p.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS) is { IsReadOnly: false });
        var comments = pipe.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
        using (var tx = new Transaction(doc, "Prepare disposable audit value")) { tx.Start(); comments.Set("NPLUGIN_AUDIT_START"); tx.Commit(); }
        var config = new ParametrizationConfig { Scope = ParametrizationScope.Document };
        var strategy = new ParametrizationStrategy { Categories = "OST_PipeCurves", ParameterFilter = "ALL_MODEL_INSTANCE_COMMENTS=NPLUGIN_AUDIT_START" };
        strategy.Rules.Add(new ParametrizationRule { Formula = "$[ALL_MODEL_INSTANCE_COMMENTS]=\"NPLUGIN_AUDIT_RESULT\"" });
        config.Strategies.Add(strategy);
        var vm = new ParametrizationViewModel();
        var uidoc = new UIDocument(doc);
        Invoke(typeof(ParametrizationService), "Run", null, uidoc, config, true, vm);
        log($"PARAM check value={comments.AsString()} results={vm.Results.Count} status={vm.Status}");
        Invoke(typeof(ParametrizationService), "Run", null, uidoc, config, false, vm);
        log($"PARAM write value={comments.AsString()} results={vm.Results.Count} status={vm.Status}");
    }

    private static void Dimensions(Document doc, Document sameDocument, ViewPlan plan, Action<string> log)
    {
        var pipe = new FilteredElementCollector(doc, plan.Id).OfClass(typeof(Pipe)).Cast<Pipe>()
            .Where(p => p.Location is LocationCurve location && location.Curve is Line line && Math.Abs(line.Direction.Z) < 0.01)
            .OrderBy(p => ((LocationCurve)p.Location).Curve.Evaluate(0.5, true).DistanceTo(plan.CropBox.Transform.OfPoint((plan.CropBox.Min + plan.CropBox.Max) / 2))).FirstOrDefault();
        if (pipe != null)
        {
            var axis = (Line)((LocationCurve)pipe.Location).Curve;
            var mid = axis.Evaluate(0.5, true);
            var origin = new XYZ(mid.X, mid.Y, 0) + XYZ.BasisZ.CrossProduct(axis.Direction).Normalize() * 2;
            var direction = new XYZ(axis.Direction.X, axis.Direction.Y, 0).Normalize();
            using var tx = new Transaction(doc, "Temporary audit grid"); tx.Start();
            Autodesk.Revit.DB.Grid.Create(doc, Line.CreateBound(origin - direction * 12, origin + direction * 12)); tx.Commit();
            log("DIMENSION temporary grid added for real pipe " + pipe.Id.Value);
        }
        var vm = new SmartDimensionViewModel { ActiveView = false };
        foreach (var rule in vm.Settings.Categories) { rule.Enabled = rule.Category == DimensionTargetKind.Pipe; rule.Support = DimensionSupport.Grid; }
        var service = new SmartDimensionService(null, vm);
        Invoke(typeof(SmartDimensionService), "Load", service, doc);
        foreach (var row in vm.Views) row.IsSelected = row.Id == plan.Id.Value;
        foreach (var row in vm.Sources) row.Selected = row.Id == 0;
        Invoke(typeof(SmartDimensionService), "Execute", service, sameDocument, true);
        log($"DIMENSION views={vm.Views.Count} results={vm.Results.Count} status={vm.Status}");
        foreach (var row in vm.Results.Take(3)) log("DIMENSION " + row);
        vm.Results.Clear();
        Invoke(typeof(SmartDimensionService), "Execute", service, sameDocument, false);
        log($"DIMENSION create status={vm.Status}");
        foreach (var row in vm.Results.Take(3)) log("DIMENSION CREATE " + row);
    }

    private static void Tag(Document doc, Document sameDocument, View view, bool planOnly, Action<string> log)
    {
        var vm = new TagSolverViewModel(planOnly) { UseActiveView = false };
        vm.AvailableViews.Add(new TagViewRow { Id = view.Id.Value, Name = view.Name, IsSelected = true });
        var service = new TagSolverService(null, vm);
        Invoke(typeof(TagSolverService), "Load", service, doc);
        log($"TAG plan={planOnly} categories={vm.Categories.Count} status={vm.Status}");
        vm.CreateTags = true; vm.SolveCollisions = planOnly; vm.PlaceElevationMarks = false; vm.AllowCrowded = true;
        if (!planOnly)
        {
            var leaves = vm.Categories.SelectMany(row => row.HasChildren ? row.Children.AsEnumerable() : new[] { row }).Where(row => row.TagTypes.Count > 0).ToList();
            var chosen = leaves.OrderBy(row => row.Count).FirstOrDefault();
            foreach (var row in vm.Categories) row.IsSelected = false;
            if (chosen != null) { chosen.IsSelected = true; log($"3D selected category={chosen.Name} targets={chosen.Count}"); }
        }
        vm.PlanMode = PlanTaggingMode.Analyze;
        var settings = Invoke(typeof(TagSolverViewModel), "CaptureSettings", vm);
        Invoke(typeof(TagSolverService), "Solve", service, sameDocument, settings);
        log($"TAG plan={planOnly} done={vm.ViewsDone} status={vm.Status}");
    }
}