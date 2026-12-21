using System.IO;
using System.Reflection;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using NPlugin.Core;
using NPlugin.Core.Documentation;
using NPlugin.Services.Documentation.Dimensions;
using NPlugin.Services;
using NPlugin.Services.Documentation;

namespace NPlugin.Revit.DocumentationAudit;

public sealed class PlanAudit : IExternalApplication
{
    private static string Output => Environment.GetEnvironmentVariable("NPLUGIN_DOCUMENTATION_AUDIT_OUTPUT") ?? throw new InvalidOperationException("Set NPLUGIN_DOCUMENTATION_AUDIT_OUTPUT");
    private static void Log(string text) => File.AppendAllText(Path.Combine(Output, "plan-audit.log"), DateTime.Now.ToString("HH:mm:ss") + " " + text + Environment.NewLine);
    public Result OnStartup(UIControlledApplication app) { app.Idling += Run; return Result.Succeeded; }
    public Result OnShutdown(UIControlledApplication app) => Result.Succeeded;
    private static void Run(object sender, IdlingEventArgs args)
    {
        var ui = (UIApplication)sender;
        ui.Idling -= Run;
        Document doc = null;
        Directory.CreateDirectory(Output);
        try
        {
            Log("START " + typeof(PlanTaggingEngine).Assembly.Location);
            var path = Environment.GetEnvironmentVariable("NPLUGIN_DOCUMENTATION_AUDIT_MODEL") ?? throw new InvalidOperationException("Set model path");
            var options = new OpenOptions();
            if (BasicFileInfo.Extract(path).IsWorkshared) options.DetachFromCentralOption = DetachFromCentralOption.DetachAndDiscardWorksets;
            doc = ui.Application.OpenDocumentFile(ModelPathUtils.ConvertUserVisiblePathToModelPath(path), options);
            var plans = new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>().Where(v => !v.IsTemplate && (v.ViewType == ViewType.FloorPlan || v.ViewType == ViewType.CeilingPlan || v.ViewType == ViewType.EngineeringPlan)).ToList();
            Log("MODEL " + doc.Title + " plans=" + plans.Count);
            var candidates = plans.Select(v => new { View = v, Count = new FilteredElementCollector(doc, v.Id).OfClass(typeof(MEPCurve)).WhereElementIsNotElementType().GetElementCount() }).Where(x => x.Count > 8).OrderByDescending(x => x.Count).ToList();
            Log(string.Join(" | ", candidates.Take(15).Select(c => c.View.Name + "=" + c.Count)));
            var source = candidates.FirstOrDefault(x => x.View.Name.Contains("План антресоли"))?.View ?? candidates.FirstOrDefault(x => x.View.ViewType != ViewType.CeilingPlan)?.View ?? candidates.FirstOrDefault()?.View ?? throw new InvalidOperationException("No MEP plan found");
            var curves = new FilteredElementCollector(doc, source.Id).OfClass(typeof(MEPCurve)).Cast<MEPCurve>().Where(e => e is Pipe || e is Duct).Where(e => e.Location is LocationCurve).Select(e => ((LocationCurve)e.Location).Curve.Evaluate(0.5, true)).ToList();
            var center = curves.Take(300).Select(p => new { Point = p, Count = curves.Count(q => Math.Abs(p.X - q.X) < 10 && Math.Abs(p.Y - q.Y) < 10) }).Where(x => x.Count >= 12).OrderBy(x => Math.Abs(x.Count - 30)).FirstOrDefault()?.Point ?? curves.First();
            var dimensionOnly = Environment.GetEnvironmentVariable("NPLUGIN_DOCUMENTATION_AUDIT_DIMENSIONS_ONLY") == "1";
            foreach (var scale in dimensionOnly ? new[] { 100 } : new[] { 50, 100, 200 })
            {
                try { TestView(doc, source, center, scale, dimensionOnly); }
                catch (Exception ex) { Log("FAILED scale=" + scale + " " + ex); }
            }
            Log("DONE");
        }
        catch (Exception ex) { Log("FATAL " + ex); }
        finally { if (doc != null) doc.Close(false); File.WriteAllText(Path.Combine(Output, "finished.txt"), "finished"); }
    }

    private static void ExportPlanImage(Document doc, ViewPlan view, string name)
    {
        var image = new ImageExportOptions { ExportRange = ExportRange.SetOfViews, FilePath = Path.Combine(Output, name), FitDirection = FitDirectionType.Horizontal, HLRandWFViewsFileType = ImageFileType.PNG, ShadowViewsFileType = ImageFileType.PNG, PixelSize = 1800, ZoomType = ZoomFitType.FitToPage };
        image.SetViewsAndSheets(new[] { view.Id });
        doc.ExportImage(image);
    }
    private static void TestDimensions(ViewPlan view)
    {
        var doc = view.Document;
        var settings = SmartDimensionSettings.CreateDefault();
        settings.SearchRadiusMm = 10000;
        var sources = new List<DimensionSource> { new DimensionSource { Kind = DimensionSourceKind.Host, Priority = 50 } };
        foreach (var link in new FilteredElementCollector(doc, view.Id).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
        {
            Log("DIM LINK " + link.Name + " loaded=" + (link.GetLinkDocument() != null));
            if (link.GetLinkDocument() != null) sources.Add(new DimensionSource { Link = link, Kind = DimensionSourceKind.Architecture, Priority = 0 });
        }
        if (!sources.Any(source => source.Link != null))
        {
            var fixture = CreateFixtureLink(view);
            if (fixture != null) sources.Insert(0, new DimensionSource { Link = fixture, Kind = DimensionSourceKind.Architecture, Priority = 0 });
        }
        int Count() => new FilteredElementCollector(doc, view.Id).OfClass(typeof(Dimension)).GetElementCount();
        var initial = Count();
        var linkSources = sources.Where(source => source.Link != null).ToList();
        var preview = SmartDimensionEngine.Run(view, settings, linkSources, true);
        var afterPreview = Count();
        var result = SmartDimensionEngine.Run(view, settings, linkSources, false);
        var afterCreate = Count();
        var repeated = SmartDimensionEngine.Run(view, settings, linkSources, false);
        var linkedNative = new FilteredElementCollector(doc, view.Id).OfClass(typeof(Dimension)).Cast<Dimension>().Count(dimension => dimension.References.Cast<Reference>().Any(reference => reference.LinkedElementId != ElementId.InvalidElementId));
        Log($"DIM RESULT initial={initial} preview={preview.Potential} afterPreview={afterPreview} created={result.Created} afterCreate={afterCreate} repeated={repeated.Created} duplicate={repeated.Duplicates} excluded={result.Excluded} linkedNative={linkedNative}");
        foreach (var issue in result.Issues.Take(40)) Log("DIM ISSUE " + issue);
        if (result.Created == 0)
        {
            CreateHostFixture(view);
            var hostResult = SmartDimensionEngine.Run(view, settings, new[] { new DimensionSource { Kind = DimensionSourceKind.Host, Priority = 0 } }, false);
            Log($"DIM HOST created={hostResult.Created} excluded={hostResult.Excluded}");
            foreach (var issue in hostResult.Issues.Take(20)) Log("DIM HOST ISSUE " + issue);
        }
        settings.IncludeGridDimensions = true;
        foreach (var rule in settings.Categories) rule.Enabled = false;
        ViewPlan gridView;
        using (var gridTx = new Transaction(doc, "Audit grids without MEP annotations"))
        {
            gridTx.Start();
            gridView = (ViewPlan)doc.GetElement(view.Duplicate(ViewDuplicateOption.Duplicate));
            gridView.Name = "NPlugin native grid audit";
            gridTx.Commit();
        }
        var grids = SmartDimensionEngine.Run(gridView, settings, linkSources, false);
        var gridRepeat = SmartDimensionEngine.Run(gridView, settings, linkSources, false);
        ExportPlanImage(doc, gridView, "grids-100");
        Log($"DIM GRID created={grids.Created} repeated={gridRepeat.Created} duplicates={gridRepeat.Duplicates} excluded={grids.Excluded}");
        foreach (var issue in grids.Issues) Log("DIM GRID ISSUE " + issue);
        foreach (var dimension in new FilteredElementCollector(doc, view.Id).OfClass(typeof(Dimension)).Cast<Dimension>())
            Log($"DIM NATIVE {dimension.Id.Value} value={dimension.Value} refs={dimension.References.Size} linked={dimension.References.Cast<Reference>().Count(reference => reference.LinkedElementId != ElementId.InvalidElementId)}");
    }

    private static void CreateHostFixture(ViewPlan view)
    {
        var doc = view.Document;
        var crop = new PlanCropGeometry(view);
        var target = new FilteredElementCollector(doc, view.Id).OfClass(typeof(MEPCurve)).Cast<MEPCurve>()
            .FirstOrDefault(e => e.Location is LocationCurve location && location.Curve is Line line && Math.Abs(line.Direction.Z) < 0.1 && crop.AcceptsAnchor(line.Evaluate(0.5, true)));
        var type = new FilteredElementCollector(doc).OfClass(typeof(WallType)).Cast<WallType>().FirstOrDefault(w => w.Kind == WallKind.Basic);
        if (target == null || type == null) return;
        var line = (Line)((LocationCurve)target.Location).Curve;
        var axis = new XYZ(line.Direction.X, line.Direction.Y, 0).Normalize();
        var normal = XYZ.BasisZ.CrossProduct(axis);
        var center = line.Evaluate(0.5, true) + normal * (1500.0 / 304.8);
        var z = view.GenLevel.ProjectElevation;
        using var tx = new Transaction(doc, "Create host native reference fixture");
        tx.Start();
        var baseline = new XYZ(center.X, center.Y, z);
        Wall.Create(doc, Line.CreateBound(baseline - axis * 20, baseline + axis * 20), type.Id, view.GenLevel.Id, 16, center.Z - z - 6, false, false);
        tx.Commit();
    }
    private static RevitLinkInstance CreateFixtureLink(ViewPlan view)
    {
        var doc = view.Document;
        var crop = new PlanCropGeometry(view);
        var target = new FilteredElementCollector(doc, view.Id).OfClass(typeof(MEPCurve)).Cast<MEPCurve>()
            .FirstOrDefault(e => e.Location is LocationCurve location && location.Curve is Line line && Math.Abs(line.Direction.Z) < 0.1 && crop.AcceptsAnchor(line.Evaluate(0.5, true)));
        if (target == null) { Log("DIM FIXTURE no suitable real run"); return null; }
        var route = (Line)((LocationCurve)target.Location).Curve;
        var center = route.Evaluate(0.5, true);
        var axis = new XYZ(route.Direction.X, route.Direction.Y, 0).Normalize();
        var normal = XYZ.BasisZ.CrossProduct(axis);
        var model = doc.Application.NewProjectDocument(UnitSystem.Metric);
        var path = Path.Combine(Output, "audit-reference.rvt");
        try
        {
            using (var tx = new Transaction(model, "Create native reference fixture"))
            {
                tx.Start();
                var level = Level.Create(model, 0);
                var wallType = new FilteredElementCollector(model).OfClass(typeof(WallType)).Cast<WallType>().First(type => type.Kind == WallKind.Basic);
                Wall.Create(model, Line.CreateBound(new XYZ(-20, 0, 0), new XYZ(20, 0, 0)), wallType.Id, level.Id, 16, 0, false, false);
                Grid.Create(model, Line.CreateBound(new XYZ(-20, -5, 0), new XYZ(20, -5, 0)));
                Grid.Create(model, Line.CreateBound(new XYZ(-20, 5, 0), new XYZ(20, 5, 0)));
                Grid.Create(model, Line.CreateBound(new XYZ(-20, 10, 0), new XYZ(20, 10, 0)));
                tx.Commit();
            }
            model.SaveAs(path, new SaveAsOptions { OverwriteExistingFile = true });
        }
        finally { model.Close(false); }
        RevitLinkInstance instance;
        using (var tx = new Transaction(doc, "Link reference fixture"))
        {
            tx.Start();
            var modelPath = ModelPathUtils.ConvertUserVisiblePathToModelPath(path);
            var linkType = RevitLinkType.Create(doc, modelPath, new RevitLinkOptions(false));
            instance = RevitLinkInstance.Create(doc, linkType.ElementId);
            var rotation = Math.Atan2(axis.Y, axis.X);
            ElementTransformUtils.RotateElement(doc, instance.Id, Line.CreateBound(XYZ.Zero, XYZ.BasisZ), rotation);
            ElementTransformUtils.MoveElement(doc, instance.Id, center - normal * (1000.0 / 304.8) - XYZ.BasisZ * 6);
            tx.Commit();
        }
        Log($"DIM FIXTURE linked native wall/grid source, rotation={Math.Atan2(axis.Y, axis.X)}, host real MEP id={target.Id.Value}");
        return instance;
    }
    private static void TestView(Document doc, ViewPlan source, XYZ center, int scale, bool dimensionOnly = false)
    {
        ViewPlan view;
        using (var transaction = new Transaction(doc, "Audit plan"))
        {
            transaction.Start();
            view = (ViewPlan)doc.GetElement(source.Duplicate(ViewDuplicateOption.Duplicate));
            view.Name = $"NPlugin plan audit {scale}";
            view.ViewTemplateId = ElementId.InvalidElementId;
            view.Scale = scale;
            var crop = view.CropBox;
            var local = crop.Transform.Inverse.OfPoint(center);
            crop.Min = new XYZ(local.X - 12, local.Y - 12, crop.Min.Z);
            crop.Max = new XYZ(local.X + 12, local.Y + 12, crop.Max.Z);
            view.CropBox = crop;
            view.CropBoxActive = true;
            view.get_Parameter(BuiltInParameter.VIEWER_ANNOTATION_CROP_ACTIVE)?.Set(1);
            transaction.Commit();
        }
        if (dimensionOnly) { TestDimensions(view); ExportPlanImage(doc, view, "dimensions-100"); return; }
        var elements = new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType().ToElements();
        var service = new TagSolverService(null, new NPlugin.UI.ViewModels.TagSolverViewModel(true));
        var method = typeof(TagSolverService).GetMethod("BuildGroups", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var groups = ((List<TagGroup>)method.Invoke(service, new object[] { doc, elements })!).SelectMany(g => g.HasChildren ? g.Children : new List<TagGroup> { g }).Where(g => g.DefaultSelected).ToList();
        Log($"{scale} view={source.Name} groups={groups.Count} targets={groups.Sum(g => g.Elements.Count)} crop={view.CropBoxActive}");
        ElementId manualId;
        XYZ manualHead;
        using (var tx = new Transaction(doc, "Manual test tag"))
        {
            tx.Start();
            var group = groups.OrderByDescending(g => g.Kind == TagGroupKind.Duct).First(g => g.TagSymbols.Count > 0 && g.Elements.Any(e => new PlanCropGeometry(view).AcceptsAnchor(e.GetLocationPoint())));
            var e = group.Elements.First(e => new PlanCropGeometry(view).AcceptsAnchor(e.GetLocationPoint()));
            var tag = IndependentTag.Create(doc, group.TagSymbols[0].Id, view.Id, new Reference(e), false, TagOrientation.Horizontal, e.GetLocationPoint());
            manualId = tag.Id;
            manualHead = tag.TagHeadPosition;
            tx.Commit();
        }
        int CountOwned() => new FilteredElementCollector(doc, view.Id).OfClass(typeof(IndependentTag)).Cast<IndependentTag>().Count(PlanTaggingEngine.IsOwned);
        int CountSpots() => new FilteredElementCollector(doc, view.Id).OfClass(typeof(SpotDimension)).GetElementCount();
        var spots = CountSpots();
        var options = new PipeTaggingOptions { LayoutMode = TagLayoutMode.Automatic, MinPipeLength = 1000.0 / 304.8 };
        var initial = Execute(PlanTaggingMode.AddMissing);
        ExportPlanImage(doc, view, "initial-plan-" + scale);
        var before = CountOwned();
        var skip = Execute(PlanTaggingMode.SkipTaggedViews);
        var repeated = Execute(PlanTaggingMode.AddMissing);
        var afterRepeat = CountOwned();
        Execute(PlanTaggingMode.Analyze);
        var afterAnalyze = CountOwned();
        Execute(PlanTaggingMode.UpdateOwned);
        var recreated = Execute(PlanTaggingMode.RecreateOwned);
        var manual = doc.GetElement(manualId) as IndependentTag;
        var preserved = manual != null && manual.TagHeadPosition.IsAlmostEqualTo(manualHead) && !PlanTaggingEngine.IsOwned(manual);
        var targetIds = new FilteredElementCollector(doc, view.Id).OfClass(typeof(IndependentTag)).Cast<IndependentTag>()
            .Where(PlanTaggingEngine.IsOwned).SelectMany(tag => tag.GetTaggedReferences().Where(reference => reference.LinkedElementId == ElementId.InvalidElementId).Select(reference => reference.ElementId)).ToList();
        var duplicateTargets = targetIds.Count - targetIds.Distinct().Count();
        var invalidTexts = new FilteredElementCollector(doc, view.Id).OfClass(typeof(IndependentTag)).Cast<IndependentTag>().Where(PlanTaggingEngine.IsOwned).Count(tag => string.IsNullOrWhiteSpace(tag.TagText) || tag.TagText.Contains("?"));
        var pass = before > 0 && skip.Created == 0 && duplicateTargets == 0 && afterRepeat == afterAnalyze && preserved && CountSpots() == spots && CountOwned() == afterRepeat && invalidTexts == 0;
        Log($"{scale} RESULT initial={initial.Created} owned={before} repeated={repeated.Created} afterRepeat={afterRepeat} afterAnalysis={afterAnalyze} manualPreserved={preserved} spots={CountSpots()-spots} duplicates={duplicateTargets} invalidTexts={invalidTexts} recreated={recreated.Created} remaining={CountOwned()} PASS={pass}");
        ExportPlanImage(doc, view, "plan-" + scale);
        if (scale == 100)
        {
            ViewPlan dimensionView;
            using (var tx = new Transaction(doc, "Audit dimensions view"))
            {
                tx.Start();
                dimensionView = (ViewPlan)doc.GetElement(view.Duplicate(ViewDuplicateOption.Duplicate));
                dimensionView.Name = "NPlugin native dimension audit";
                tx.Commit();
            }
            TestDimensions(dimensionView);
            ExportPlanImage(doc, dimensionView, "dimensions-100");
        }
        PlanTaggingResult Execute(PlanTaggingMode mode)
        {
            using var tx = new Transaction(doc, "Audit " + mode);
            tx.Start();
            try
            {
                var result = PlanTaggingEngine.Apply(view, groups, options, mode, true, true, false);
                var status = mode == PlanTaggingMode.Analyze ? tx.RollBack() : tx.Commit();
                Log($"{scale} {mode}: {status} created={result.Created} failed={result.Failed} overlaps={result.OverlapPairs} moved={result.Moved} existing={result.AlreadyTagged}");
                foreach (var issue in result.Issues) Log(issue);
                return result;
            }
            catch { if (tx.GetStatus() == TransactionStatus.Started) tx.RollBack(); throw; }
        }
    }
}
