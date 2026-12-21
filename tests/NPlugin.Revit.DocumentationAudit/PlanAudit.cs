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
            var equipmentOnly = Environment.GetEnvironmentVariable("NPLUGIN_DOCUMENTATION_AUDIT_EQUIPMENT_ONLY") == "1";
            var parallelOnly = Environment.GetEnvironmentVariable("NPLUGIN_DOCUMENTATION_AUDIT_PARALLEL_ONLY") == "1";
            var denseOnly = Environment.GetEnvironmentVariable("NPLUGIN_DOCUMENTATION_AUDIT_DENSE_ONLY") == "1";
            var realLinks = Environment.GetEnvironmentVariable("NPLUGIN_DOCUMENTATION_AUDIT_REAL_LINKS");
            var wallRefreshOnly = Environment.GetEnvironmentVariable("NPLUGIN_DOCUMENTATION_AUDIT_WALL_REFRESH_ONLY") == "1";
            var auditPlans = equipmentOnly || parallelOnly || denseOnly || !string.IsNullOrWhiteSpace(realLinks) ? plans.Where(v => v.Name == "План антресоли на отметке 3.000(2)").DefaultIfEmpty(plans.First()).ToList() : plans;
            var candidates = auditPlans.Select(v => new { View = v, Count = new FilteredElementCollector(doc, v.Id).OfClass(typeof(MEPCurve)).WhereElementIsNotElementType().GetElementCount() }).Where(x => x.Count > 8).OrderByDescending(x => x.Count).ToList();
            Log(string.Join(" | ", candidates.Take(15).Select(c => c.View.Name + "=" + c.Count)));
            var source = candidates.FirstOrDefault(x => x.View.Name.Contains("План антресоли"))?.View ?? candidates.FirstOrDefault(x => x.View.ViewType != ViewType.CeilingPlan)?.View ?? candidates.FirstOrDefault()?.View ?? throw new InvalidOperationException("No MEP plan found");
            var curves = new FilteredElementCollector(doc, source.Id).OfClass(typeof(MEPCurve)).Cast<MEPCurve>().Where(e => e is Pipe || e is Duct).Where(e => e.Location is LocationCurve).Select(e => ((LocationCurve)e.Location).Curve.Evaluate(0.5, true)).ToList();
            var center = curves.Take(300).Select(p => new { Point = p, Count = curves.Count(q => Math.Abs(p.X - q.X) < 10 && Math.Abs(p.Y - q.Y) < 10) }).Where(x => x.Count >= 12).OrderBy(x => Math.Abs(x.Count - 30)).FirstOrDefault()?.Point ?? curves.First();
            if (Environment.GetEnvironmentVariable("NPLUGIN_DOCUMENTATION_AUDIT_CORRECTIONS") == "1")
            {
                CorrectionAudit.Run(ui, doc, source, center, Output, Log);
                Log("DONE");
                return;
            }
            var dimensionOnly = Environment.GetEnvironmentVariable("NPLUGIN_DOCUMENTATION_AUDIT_DIMENSIONS_ONLY") == "1";
            if (denseOnly)
            {
                var fixture = TestDenseLayout(doc, source, center);
                if (!string.IsNullOrWhiteSpace(realLinks))
                {
                    if (fixture != ElementId.InvalidElementId)
                    {
                        using var tx = new Transaction(doc, "Remove synthetic density reference before real coordination test");
                        tx.Start(); doc.Delete(fixture); tx.Commit();
                    }
                    TestRealLinks(doc, source, center, realLinks);
                }
                Log("DONE");
                return;
            }
            if (!string.IsNullOrWhiteSpace(realLinks))
            {
                if (wallRefreshOnly)
                {
                    WallRefreshAudit.Run(ui, doc, source, center, realLinks, Output, Log, ExportPlanImage);
                    var sourceId = source.Id;
                    doc.Close(false);
                    doc = null;
                    doc = ui.Application.OpenDocumentFile(ModelPathUtils.ConvertUserVisiblePathToModelPath(path), options);
                    TestRealLinks(doc, (ViewPlan)doc.GetElement(sourceId), center, realLinks);
                }
                else TestRealLinks(doc, source, center, realLinks);
                Log("DONE");
                return;
            }
            if (dimensionOnly && !equipmentOnly && !parallelOnly) TestTopology(source);
            foreach (var scale in dimensionOnly ? new[] { 100 } : new[] { 50, 100, 200 })
            {
                try { if (equipmentOnly) TestEquipment(source); else TestView(doc, source, center, scale, dimensionOnly); }
                catch (Exception ex) { Log("FAILED scale=" + scale + " " + ex); }
            }
            if (dimensionOnly && !equipmentOnly && !parallelOnly) TestEquipment(source);
            Log("DONE");
        }
        catch (Exception ex) { Log("FATAL " + ex); }
        finally { if (doc != null) doc.Close(false); File.WriteAllText(Path.Combine(Output, "finished.txt"), "finished"); }
    }

    private static void TestRealLinks(Document doc, ViewPlan source, XYZ center, string directory)
    {
        var sources = new List<DimensionSource>();
        var structuralOnly = Environment.GetEnvironmentVariable("NPLUGIN_DOCUMENTATION_AUDIT_REAL_STRUCTURE_ONLY") == "1";
        var linkModels = new[] { ("Donskaya_PD_AR", DimensionSourceKind.Architecture), ("Donskaya_PD_ST", DimensionSourceKind.Structure) };
        foreach (var pair in linkModels.Where(pair => !structuralOnly || pair.Item2 == DimensionSourceKind.Structure))
        {
            try
            {
                var path = Path.Combine(directory, pair.Item1 + ".rvt");
                if (!File.Exists(path)) throw new FileNotFoundException("Reference copy missing", path);
                var existing = new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>().FirstOrDefault(link => link.Name.Contains(pair.Item1, StringComparison.OrdinalIgnoreCase));
                RevitLinkInstance instance = null;
                var modelPath = ModelPathUtils.ConvertUserVisiblePathToModelPath(path);
                if (existing != null)
                {
                    instance = existing;
                    if (existing.GetLinkDocument() == null)
                    {
                        try { ((RevitLinkType)doc.GetElement(existing.GetTypeId())).LoadFrom(modelPath, new WorksetConfiguration(WorksetConfigurationOption.OpenAllWorksets)); }
                        catch (Exception ex) { Log("REAL LINK reload failed " + ex.Message); instance = null; }
                    }
                }
                if (instance == null || instance.GetLinkDocument() == null)
                {
                    using var tx = new Transaction(doc, "Load real local coordination model");
                    tx.Start();
                    var link = RevitLinkType.Create(doc, modelPath, new RevitLinkOptions(false));
                    instance = RevitLinkInstance.Create(doc, link.ElementId);
                    tx.Commit();
                }
                var linked = instance.GetLinkDocument();
                if (linked == null) throw new InvalidOperationException("Link unavailable: " + pair.Item1);
                var walls = new FilteredElementCollector(linked).OfClass(typeof(Wall)).GetElementCount();
                var grids = new FilteredElementCollector(linked).OfClass(typeof(Grid)).GetElementCount();
                var columns = new FilteredElementCollector(linked).WherePasses(new ElementMulticategoryFilter(new[] { BuiltInCategory.OST_Columns, BuiltInCategory.OST_StructuralColumns })).WhereElementIsNotElementType().GetElementCount();
                Log($"REAL LINK {pair.Item1} id={instance.Id.Value} reused={existing != null} origin={instance.GetTotalTransform().Origin} walls={walls} columns={columns} grids={grids}");
                sources.Add(new DimensionSource { Link = instance, Kind = pair.Item2, Priority = pair.Item2 == DimensionSourceKind.Architecture ? 10 : 20 });
            }
            catch (Exception ex) { Log($"REAL LINK FAILED {pair.Item1} {ex.Message}"); }
        }
        if (structuralOnly && sources.Count > 0)
        {
            var link = sources[0].Link;
            var columns = new FilteredElementCollector(link.GetLinkDocument()).WherePasses(new ElementMulticategoryFilter(new[] { BuiltInCategory.OST_Columns, BuiltInCategory.OST_StructuralColumns })).WhereElementIsNotElementType().ToElements();
            var columnPoints = columns.Select(element => element.GetLocationPoint()).Where(point => point != null).Select(point => link.GetTotalTransform().OfPoint(point)).ToList();
            double DistanceXY(XYZ left, XYZ right) => new XYZ(left.X - right.X, left.Y - right.Y, 0).GetLength();
            var nearestColumn = columnPoints.OrderBy(point => DistanceXY(point, center)).FirstOrDefault();
            if (nearestColumn != null)
            {
                var nearestRoute = new FilteredElementCollector(doc, source.Id).OfClass(typeof(MEPCurve)).Cast<MEPCurve>().Select(element => element.GetLocationPoint()).Where(point => point != null).OrderBy(point => DistanceXY(point, nearestColumn)).FirstOrDefault();
                if (nearestRoute != null && DistanceXY(nearestRoute, nearestColumn) <= 24) center = (nearestColumn + nearestRoute) / 2;
                Log($"REAL STRUCTURE center={center} nearestColumn={nearestColumn} nearestRoute={nearestRoute}");
            }
        }
        ViewPlan view;
        using (var tx = new Transaction(doc, "Real coordination plan audit"))
        {
            tx.Start();
            view = (ViewPlan)doc.GetElement(source.Duplicate(ViewDuplicateOption.Duplicate));
            view.Name = structuralOnly ? "NPlugin real structural references" : "NPlugin real coordination links";
            view.ViewTemplateId = ElementId.InvalidElementId;
            view.Scale = 100;
            var crop = view.CropBox;
            var local = crop.Transform.Inverse.OfPoint(center);
            var halfSize = structuralOnly ? 12 : 25;
            crop.Min = new XYZ(local.X - halfSize, local.Y - halfSize, crop.Min.Z);
            crop.Max = new XYZ(local.X + halfSize, local.Y + halfSize, crop.Max.Z);
            view.CropBox = crop;
            view.CropBoxActive = true;
            var hidden = sources.Where(item => item.Link.IsHidden(view)).Select(item => item.Link.Id).ToList();
            if (hidden.Count > 0) view.UnhideElements(hidden);
            tx.Commit();
        }
        var visible = new FilteredElementCollector(doc, view.Id).OfClass(typeof(RevitLinkInstance)).ToElementIds();
        var selected = sources.Where(item => visible.Contains(item.Link.Id)).ToList();
        Log($"REAL LINK visible={selected.Count}/{sources.Count}");
        if (selected.Count == 0) return;
        var settings = SmartDimensionSettings.CreateDefault();
        settings.IncludeGridDimensions = true;
        settings.SearchRadiusMm = 10000;
        var result = SmartDimensionEngine.Run(view, settings, selected, false, progressCount: (done, total) => { if (done % 25 == 0 || done == total) Log($"REAL PROGRESS {done}/{total}"); });
        var repeat = SmartDimensionEngine.Run(view, settings, selected, false);
        var native = new FilteredElementCollector(doc, view.Id).OfClass(typeof(Dimension)).Cast<Dimension>().ToList();
        Log($"REAL RESULT targets={result.Elements} created={result.Created} visible={native.Count} repeat={repeat.Created} excluded={result.Excluded}");
        var actualColumnReferences = 0;
        foreach (var item in selected)
        {
            var linked = item.Link.GetLinkDocument();
            var matched = native.Where(d => d.References.Cast<Reference>().Any(r => r.ElementId == item.Link.Id && r.LinkedElementId != ElementId.InvalidElementId)).ToList();
            var elements = matched.SelectMany(d => d.References.Cast<Reference>().Where(r => r.ElementId == item.Link.Id && r.LinkedElementId != ElementId.InvalidElementId)).Select(r => linked.GetElement(r.LinkedElementId)).Where(element => element != null).ToList();
            var columnReferences = elements.Count(element => element.Category?.Id.Value == (long)BuiltInCategory.OST_Columns || element.Category?.Id.Value == (long)BuiltInCategory.OST_StructuralColumns);
            actualColumnReferences += columnReferences;
            Log($"REAL NATIVE {item.Kind} dimensions={matched.Count} wallReferences={elements.Count(element => element is Wall)} gridReferences={elements.Count(element => element is Grid)} columnReferences={columnReferences}");
        }
        foreach (var issue in result.Issues.Take(40)) Log("REAL ISSUE " + issue);
        LogPlacement(view, "real-links");
        Log(DimensionLayoutAudit.Measure(view, "real-links"));
        ExportPlanImage(doc, view, "real-links-100");
        if (structuralOnly && actualColumnReferences == 0)
        {
            ViewPlan columnView;
            using (var tx = new Transaction(doc, "Structural column reference audit"))
            {
                tx.Start();
                columnView = (ViewPlan)doc.GetElement(view.Duplicate(ViewDuplicateOption.Duplicate));
                columnView.Name = "NPlugin real structural columns";
                tx.Commit();
            }
            settings.IncludeGridDimensions = false;
            foreach (var rule in settings.Categories) rule.Support = DimensionSupport.Column;
            var columnResult = SmartDimensionEngine.Run(columnView, settings, selected, false);
            var columnRepeat = SmartDimensionEngine.Run(columnView, settings, selected, false);
            Log($"REAL COLUMNS created={columnResult.Created} visible={new FilteredElementCollector(doc, columnView.Id).OfClass(typeof(Dimension)).GetElementCount()} repeat={columnRepeat.Created} excluded={columnResult.Excluded}");
            foreach (var issue in columnResult.Issues.Take(20)) Log("REAL COLUMN ISSUE " + issue);
            ExportPlanImage(doc, columnView, "real-columns-100");
        }
    }

    private static ElementId TestDenseLayout(Document doc, ViewPlan source, XYZ center)
    {
        var views = new List<(ViewPlan View, bool Chain)>();
        using (var tx = new Transaction(doc, "Dense layout comparison"))
        {
            tx.Start();
            foreach (var scale in Environment.GetEnvironmentVariable("NPLUGIN_DOCUMENTATION_AUDIT_DENSE_200_ONLY") == "1" ? new[] { 200 } : new[] { 100, 200 })
            foreach (var chain in new[] { false, true })
            {
                var view = (ViewPlan)doc.GetElement(source.Duplicate(ViewDuplicateOption.Duplicate));
                view.Name = $"NPlugin density {scale} {(chain ? "chain" : "independent")}";
                view.ViewTemplateId = ElementId.InvalidElementId;
                view.Scale = scale;
                var crop = view.CropBox;
                var local = crop.Transform.Inverse.OfPoint(center);
                crop.Min = new XYZ(local.X - 12, local.Y - 12, crop.Min.Z);
                crop.Max = new XYZ(local.X + 12, local.Y + 12, crop.Max.Z);
                view.CropBox = crop;
                view.CropBoxActive = true;
                view.get_Parameter(BuiltInParameter.VIEWER_ANNOTATION_CROP_ACTIVE)?.Set(1);
                views.Add((view, chain));
            }
            tx.Commit();
        }
        var referenceView = views[0].View;
        var fixtureId = ElementId.InvalidElementId;
        var links = new FilteredElementCollector(doc, referenceView.Id).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>().Where(link => link.GetLinkDocument() != null).ToList();
        if (links.Count == 0)
        {
            var fixture = CreateFixtureLink(referenceView);
            if (fixture != null) { links.Add(fixture); fixtureId = fixture.Id; }
        }
        var sources = links.Select(link => new DimensionSource { Link = link, Kind = DimensionSourceKind.Architecture, Priority = 0 }).ToList();
        foreach (var scenario in views)
        {
            var settings = SmartDimensionSettings.CreateDefault();
            settings.SearchRadiusMm = 10000;
            settings.StrictDenseText = Environment.GetEnvironmentVariable("NPLUGIN_DOCUMENTATION_AUDIT_STRICT_DENSE") == "1";
            foreach (var rule in settings.Categories.Where(r => r.Category == DimensionTargetKind.Duct || r.Category == DimensionTargetKind.Pipe)) rule.CombineParallel = scenario.Chain;
            var view = scenario.View;
            int Count() => new FilteredElementCollector(doc, view.Id).OfClass(typeof(Dimension)).GetElementCount();
            var report = SmartDimensionEngine.Run(view, settings, sources, false);
            var initial = Count();
            var repeat = SmartDimensionEngine.Run(view, settings, sources, false);
            var label = $"{view.Scale}-{(scenario.Chain ? "chain" : "independent")}";
            Log($"DENSE {label} created={report.Created} initial={initial} repeat={repeat.Created} actual={Count()} excluded={report.Excluded}");
            LogPlacement(view, label);
            Log(DimensionLayoutAudit.Measure(view, label));
            foreach (var issue in report.Issues) Log($"DENSE ISSUE {label} {issue}");
            ExportPlanImage(doc, view, "density-" + label);
        }
        return fixtureId;
    }

    private static void ExportPlanImage(Document doc, ViewPlan view, string name)
    {
        var image = new ImageExportOptions { ExportRange = ExportRange.SetOfViews, FilePath = Path.Combine(Output, name), FitDirection = FitDirectionType.Horizontal, HLRandWFViewsFileType = ImageFileType.PNG, ShadowViewsFileType = ImageFileType.PNG, PixelSize = 1800, ZoomType = ZoomFitType.FitToPage };
        image.SetViewsAndSheets(new[] { view.Id });
        doc.ExportImage(image);
    }

    private static void TestTopology(ViewPlan view)
    {
        var settings = SmartDimensionSettings.CreateDefault();
        var planner = typeof(SmartDimensionEngine).Assembly.GetType("NPlugin.Services.Documentation.Dimensions.MepRunPlanner", true)!;
        var build = planner.GetMethod("Build", BindingFlags.Public | BindingFlags.Static)!;
        var curves = new FilteredElementCollector(view.Document, view.Id).OfClass(typeof(MEPCurve)).Cast<MEPCurve>().ToList();
        var owners = new Dictionary<ElementId, ElementId>();
        int runs = 0;
        foreach (var group in curves.GroupBy(curve => curve.Category.Id))
        {
            var result = (System.Collections.IEnumerable)build.Invoke(null, new object[] { view, group, settings, DimensionAnchor.Center })!;
            foreach (var run in result)
            {
                runs++;
                var representative = (MEPCurve)run.GetType().GetProperty("Representative")!.GetValue(run)!;
                foreach (var member in (IEnumerable<MEPCurve>)run.GetType().GetProperty("Members")!.GetValue(run)!) owners.Add(member.Id, representative.Id);
            }
        }
        var fittings = new FilteredElementCollector(view.Document, view.Id).WherePasses(new ElementMulticategoryFilter(new[] { BuiltInCategory.OST_DuctFitting, BuiltInCategory.OST_PipeFitting, BuiltInCategory.OST_CableTrayFitting, BuiltInCategory.OST_ConduitFitting })).WhereElementIsNotElementType().OfType<FamilyInstance>();
        int bends = 0, branches = 0, straight = 0, offsets = 0, errors = 0;
        foreach (var fitting in fittings)
        {
            try
            {
                var ports = fitting.MEPModel?.ConnectorManager?.Connectors.Cast<Connector>().Where(c => c.ConnectorType == ConnectorType.End).ToList();
                if (ports == null) continue;
                var connections = ports.Where(c => c.IsConnected).SelectMany(c => c.AllRefs.Cast<Connector>().Where(other => other.Owner is MEPCurve && other.ConnectorType == ConnectorType.End && c.IsConnectedTo(other))).Select(c => (MEPCurve)c.Owner).Where(c => owners.ContainsKey(c.Id)).GroupBy(c => c.Id).Select(g => g.First()).ToList();
                if (connections.Count < 2) continue;
                bool? passed = null;
                var type = "";
                if (ports.Count > 2) { branches++; type = "branch"; passed = connections.Select(c => owners[c.Id]).Distinct().Count() == connections.Count; }
                else if (connections.Count == 2 && connections.All(c => c.Location is LocationCurve lc && lc.Curve is Line))
                {
                    var a = (Line)((LocationCurve)connections[0].Location).Curve;
                    var b = (Line)((LocationCurve)connections[1].Location).Curve;
                    var da = new XYZ(a.Direction.X, a.Direction.Y, 0).Normalize();
                    var db = new XYZ(b.Direction.X, b.Direction.Y, 0).Normalize();
                    var same = owners[connections[0].Id] == owners[connections[1].Id];
                    if (Math.Abs(da.DotProduct(db)) < Math.Cos(Math.PI / 180)) { bends++; type = "bend"; passed = !same; }
                    else if (Math.Abs((b.GetEndPoint(0) - a.GetEndPoint(0)).DotProduct(XYZ.BasisZ.CrossProduct(da))) > 1 / 304.8) { offsets++; type = "offset"; passed = !same; }
                    else
                    {
                        straight++; type = "straight"; passed = same;
                        if (!same)
                        {
                            var compatible = planner.GetMethod("SameRun", BindingFlags.NonPublic | BindingFlags.Static)!;
                            bool Match(MEPCurve left, MEPCurve right) => (bool)compatible.Invoke(null, new object[] { left, right, Math.Cos(Math.PI / 180), 1 / 304.8, DimensionAnchor.Center })!;
                            var leftRun = curves.Where(c => owners.TryGetValue(c.Id, out var id) && id == owners[connections[0].Id]).ToList();
                            var rightRun = curves.Where(c => owners.TryGetValue(c.Id, out var id) && id == owners[connections[1].Id]).ToList();
                            var incompatible = leftRun.SelectMany(left => rightRun.Where(right => !Match(left, right)).Select(right => $"{left.Id.Value}/{right.Id.Value}")).ToList();
                            Log($"TOPOLOGY BOUNDARY fitting={fitting.Id.Value} systems={string.Join(",", connections.Select(c => c.MEPSystem?.Id.Value))} pairCompatible={Match(connections[0], connections[1])} incompatible={string.Join(",", incompatible)}");
                            // The complete runs must be compatible; a nearly straight local junction can be a valid boundary.
                            if (incompatible.Count > 0) { type = "straight-boundary"; passed = true; }
                        }
                    }
                }
                if (passed.HasValue)
                {
                    if (!passed.Value) errors++;
                    Log($"TOPOLOGY {type} fitting={fitting.Id.Value} members={string.Join(",", connections.Select(c => c.Id.Value + ":" + owners[c.Id].Value))} pass={passed}");
                }
            }
            catch (Exception ex) { errors++; Log($"TOPOLOGY ERROR {fitting.Id.Value} {ex.Message}"); }
        }
        Log($"TOPOLOGY RESULT curves={curves.Count} planned={owners.Count} runs={runs} bends={bends} branches={branches} straight={straight} offsets={offsets} errors={errors}");
        TestVerticalTransitions(curves, owners);
    }

    private static void TestVerticalTransitions(List<MEPCurve> curves, Dictionary<ElementId, ElementId> owners)
    {
        var fittingCategories = new[] { BuiltInCategory.OST_DuctFitting, BuiltInCategory.OST_PipeFitting, BuiltInCategory.OST_CableTrayFitting, BuiltInCategory.OST_ConduitFitting };
        bool Vertical(MEPCurve curve) => curve.Location is LocationCurve location && location.Curve is Line line && new XYZ(line.Direction.X, line.Direction.Y, 0).GetLength() * line.Length * 304.8 <= 1;
        List<Connector> Ports(Element element) => (element is MEPCurve mep ? mep.ConnectorManager?.Connectors : (element as FamilyInstance)?.MEPModel?.ConnectorManager?.Connectors)?.Cast<Connector>().Where(c => c.ConnectorType == ConnectorType.End).ToList() ?? new List<Connector>();
        var unique = new HashSet<string>();
        int transitions = 0, aligned = 0, shifted = 0, bends = 0, boundary = 0, errors = 0;
        var verticals = curves.Where(Vertical).ToList();
        foreach (var curve in verticals.Where(c => owners.ContainsKey(c.Id))) Log($"VERTICAL INVALID represented={curve.Id.Value}");
        foreach (var vertical in verticals)
        {
            var visited = new HashSet<ElementId>();
            var queue = new Queue<Element>(); queue.Enqueue(vertical);
            var ends = new List<MEPCurve>();
            while (queue.Count > 0)
            {
                var element = queue.Dequeue();
                if (!visited.Add(element.Id)) continue;
                if (element is MEPCurve horizontal && !Vertical(horizontal)) { if (owners.ContainsKey(horizontal.Id)) ends.Add(horizontal); continue; }
                if (!(element is MEPCurve) && !fittingCategories.Contains((BuiltInCategory)(element.Category?.Id.Value ?? 0))) continue;
                var ports = Ports(element);
                if (ports.Count != 2) continue;
                foreach (var port in ports.Where(c => c.IsConnected))
                    foreach (Connector connected in port.AllRefs)
                        if (connected.Owner.Id != element.Id && connected.ConnectorType == ConnectorType.End && port.IsConnectedTo(connected)) queue.Enqueue(connected.Owner);
            }
            if (ends.Count != 2) continue;
            var key = string.Join("/", ends.Select(c => c.Id.Value).OrderBy(id => id));
            if (!unique.Add(key)) continue;
            var a = (Line)((LocationCurve)ends[0].Location).Curve;
            var b = (Line)((LocationCurve)ends[1].Location).Curve;
            var da = new XYZ(a.Direction.X, a.Direction.Y, 0).Normalize();
            var db = new XYZ(b.Direction.X, b.Direction.Y, 0).Normalize();
            var same = owners[ends[0].Id] == owners[ends[1].Id];
            var distance = Math.Abs((b.GetEndPoint(0) - a.GetEndPoint(0)).DotProduct(XYZ.BasisZ.CrossProduct(da))) * 304.8;
            bool expectedSame = false;
            string kind;
            if (Math.Abs(da.DotProduct(db)) < Math.Cos(Math.PI / 180)) { bends++; kind = "bend"; }
            else if (distance > 1.00001) { shifted++; kind = "shifted"; }
            else if (ends[0].Category.Id != ends[1].Category.Id || ends[0].MEPSystem != null && ends[1].MEPSystem != null && ends[0].MEPSystem.Id != ends[1].MEPSystem.Id) { boundary++; kind = "system-boundary"; }
            else { aligned++; expectedSame = true; kind = "aligned"; }
            var pass = expectedSame == same;
            transitions++; if (!pass) errors++;
            Log($"VERTICAL {kind} vertical={vertical.Id.Value} ends={key} offsetMm={distance:F3} merged={same} pass={pass}");
        }
        Log($"VERTICAL RESULT curves={verticals.Count} transitions={transitions} aligned={aligned} shifted={shifted} bends={bends} boundaries={boundary} representedVerticals={verticals.Count(c => owners.ContainsKey(c.Id))} errors={errors}");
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
        LogPlacement(view, "optimized");
        ViewPlan control;
        using (var tx = new Transaction(doc, "Audit placement without model obstacle scoring"))
        {
            tx.Start();
            control = (ViewPlan)doc.GetElement(view.Duplicate(ViewDuplicateOption.Duplicate));
            control.Name = "NPlugin placement control";
            tx.Commit();
        }
        settings.AvoidModelText = false;
        SmartDimensionEngine.Run(control, settings, linkSources, false);
        LogPlacement(control, "control");
        ExportPlanImage(doc, control, "placement-control");
        settings.AvoidModelText = true;
        if (result.Created == 0)
        {
            CreateHostFixture(view);
            var hostResult = SmartDimensionEngine.Run(view, settings, new[] { new DimensionSource { Kind = DimensionSourceKind.Host, Priority = 0 } }, false);
            Log($"DIM HOST created={hostResult.Created} excluded={hostResult.Excluded}");
            foreach (var issue in hostResult.Issues.Take(20)) Log("DIM HOST ISSUE " + issue);
        }
        ViewPlan parallelView;
        using (var parallelTx = new Transaction(doc, "Audit parallel MEP chain"))
        {
            parallelTx.Start();
            parallelView = (ViewPlan)doc.GetElement(view.Duplicate(ViewDuplicateOption.Duplicate));
            parallelView.Name = "NPlugin parallel MEP audit";
            parallelTx.Commit();
        }
        foreach (var rule in settings.Categories.Where(r => r.Category == DimensionTargetKind.Duct || r.Category == DimensionTargetKind.Pipe)) rule.CombineParallel = true;
        var parallelPreview = SmartDimensionEngine.Run(parallelView, settings, linkSources, true);
        var parallelResult = SmartDimensionEngine.Run(parallelView, settings, linkSources, false);
        List<Dimension> NativeParallel() => new FilteredElementCollector(doc, parallelView.Id).OfClass(typeof(Dimension)).Cast<Dimension>().ToList();
        var firstNative = NativeParallel();
        IEnumerable<ElementId> TargetIds(Dimension dimension) => dimension.References.Cast<Reference>().Where(reference => reference.LinkedElementId == ElementId.InvalidElementId && (doc.GetElement(reference.ElementId) is MEPCurve || doc.GetElement(reference.ElementId) is FamilyInstance)).Select(reference => reference.ElementId);
        var firstTargets = firstNative.SelectMany(TargetIds).ToHashSet();
        var firstIds = firstNative.Select(dimension => dimension.Id).ToHashSet();
        var parallelRepeat = SmartDimensionEngine.Run(parallelView, settings, linkSources, false);
        var parallelNative = NativeParallel();
        foreach (var added in parallelNative.Where(d => !firstIds.Contains(d.Id)))
            Log($"DIM PARALLEL REPEAT id={added.Id.Value} targets={string.Join(",", TargetIds(added).Select(id => id.Value))} previouslyDimensioned={string.Join(",", TargetIds(added).Where(firstTargets.Contains).Select(id => id.Value))}");
        var third = SmartDimensionEngine.Run(parallelView, settings, linkSources, false);
        Log($"DIM PARALLEL STABILITY first={firstNative.Count} second={parallelNative.Count} thirdCreated={third.Created} final={NativeParallel().Count}");
        Log($"DIM PARALLEL preview={parallelPreview.Potential} created={parallelResult.Created} visible={parallelNative.Count} chains={parallelNative.Count(d => d.References.Size > 2)} repeated={parallelRepeat.Created} excluded={parallelResult.Excluded}");
        LogPlacement(parallelView, "parallel");
        foreach (var dimension in parallelNative.Where(d => d.References.Size > 2)) Log($"DIM PARALLEL NATIVE {dimension.Id.Value} refs={dimension.References.Size} segments={dimension.Segments.Size} values={string.Join(",", dimension.Segments.Cast<DimensionSegment>().Select(s => s.Value))}");
        foreach (var issue in parallelResult.Issues) Log("DIM PARALLEL ISSUE " + issue);
        ExportPlanImage(doc, parallelView, "parallel-100");
        settings.IncludeGridDimensions = true;
        foreach (var rule in settings.Categories) rule.Enabled = false;
        ViewPlan gridView;
        using (var gridTx = new Transaction(doc, "Audit grids without MEP annotations"))
        {
            gridTx.Start();
            gridView = (ViewPlan)doc.GetElement(view.Duplicate(ViewDuplicateOption.Duplicate));
            gridView.Name = "NPlugin native grid audit";
            var gridCrop = gridView.CropBox;
            var center = (gridCrop.Min + gridCrop.Max) / 2;
            gridCrop.Min = new XYZ(center.X - 32, center.Y - 32, gridCrop.Min.Z);
            gridCrop.Max = new XYZ(center.X + 32, center.Y + 32, gridCrop.Max.Z);
            gridView.CropBox = gridCrop;
            gridTx.Commit();
        }
        var grids = SmartDimensionEngine.Run(gridView, settings, linkSources, false);
        var gridRepeat = SmartDimensionEngine.Run(gridView, settings, linkSources, false);
        ExportPlanImage(doc, gridView, "grids-100");
        Log($"DIM GRID created={grids.Created} repeated={gridRepeat.Created} duplicates={gridRepeat.Duplicates} excluded={grids.Excluded}");
        foreach (var dimension in new FilteredElementCollector(doc, gridView.Id).OfClass(typeof(Dimension)).Cast<Dimension>())
            Log($"DIM GRID NATIVE {dimension.Id.Value} refs={dimension.References.Size} segments={dimension.Segments.Size} values={string.Join(",", dimension.Segments.Cast<DimensionSegment>().Select(s => s.Value))} value={dimension.Value}");
        foreach (var issue in grids.Issues) Log("DIM GRID ISSUE " + issue);
        TestBatchAndRefresh(view, parallelView, gridView, linkSources);
        foreach (var dimension in new FilteredElementCollector(doc, view.Id).OfClass(typeof(Dimension)).Cast<Dimension>())
            Log($"DIM NATIVE {dimension.Id.Value} value={dimension.Value} refs={dimension.References.Size} linked={dimension.References.Cast<Reference>().Count(reference => reference.LinkedElementId != ElementId.InvalidElementId)}");
    }

    private static void LogPlacement(ViewPlan view, string label)
    {
        var type = typeof(SmartDimensionEngine).Assembly.GetType("NPlugin.Services.Documentation.Dimensions.DimensionPlacement", true)!;
        var placement = Activator.CreateInstance(type, view, true)!;
        var crossing = type.GetMethod("ModelCrossingScore")!;
        var dimensions = new FilteredElementCollector(view.Document, view.Id).OfClass(typeof(Dimension)).Cast<Dimension>().Where(d => d is not SpotDimension).ToList();
        var scores = new List<double>();
        foreach (var dimension in dimensions)
        {
            if (dimension.Curve is not Line line) continue;
            var segments = dimension.Segments.Cast<DimensionSegment>().ToList();
            if (segments.Count == 0) Add(dimension.Origin, dimension.Value ?? 0);
            else foreach (var segment in segments) Add(segment.Origin, segment.Value ?? 0);
            void Add(XYZ origin, double value)
            {
                if (value <= view.Document.Application.ShortCurveTolerance) return;
                var geometry = Line.CreateBound(origin - line.Direction * (value / 2), origin + line.Direction * (value / 2));
                scores.Add((double)crossing.Invoke(placement, new object[] { geometry })!);
            }
        }
        Log($"PLACEMENT {label} dimensions={dimensions.Count} segments={scores.Count} crossingSegments={scores.Count(s => s > 0)} crossingScore={scores.Sum()} scorePerSegment={(scores.Count == 0 ? 0 : scores.Average()):F3}");
    }

    private static void TestBatchAndRefresh(ViewPlan source, ViewPlan parallelView, ViewPlan gridView, List<DimensionSource> sources)
    {
        var doc = source.Document;
        var settings = SmartDimensionSettings.CreateDefault();
        settings.SearchRadiusMm = 10000;
        settings.IncludeGridDimensions = true;
        var ownership = typeof(SmartDimensionEngine).Assembly.GetType("NPlugin.Services.Documentation.Dimensions.DimensionOwnership", true)!.GetMethod("IsOwned")!;
        bool Owned(Dimension d) => (bool)ownership.Invoke(null, new object[] { d })!;
        List<Dimension> Native(ViewPlan view) => new FilteredElementCollector(doc, view.Id).OfClass(typeof(Dimension)).Cast<Dimension>().Where(d => d is not SpotDimension).ToList();
        var views = new List<ViewPlan>();
        using (var tx = new Transaction(doc, "Audit separate batch views"))
        {
            tx.Start();
            foreach (var scale in new[] { 50, 200, 100 })
            {
                var view = (ViewPlan)doc.GetElement(source.Duplicate(ViewDuplicateOption.Duplicate));
                view.Name = $"NPlugin batch audit {scale}";
                view.Scale = scale;
                views.Add(view);
            }
            tx.Commit();
        }
        void Complete(ViewPlan view, SmartDimensionReport report)
        {
            Log($"BATCH {settings.Mode} view={view.Name} created={report.Created} potential={report.Potential} excluded={report.Excluded}");
            if (settings.Mode == DimensionRunMode.UpdateOwned || settings.Mode == DimensionRunMode.RecreateOwned)
                foreach (var issue in report.Issues) Log($"BATCH {settings.Mode} ISSUE {issue}");
        }
        void Failure(ViewPlan view, string message) => Log($"BATCH FAILED view={view.Name} {message}");
        var batch = views.Take(2).ToList();
        var preview = SmartDimensionService.RunBatch(batch, settings, sources, true, () => false, Complete, Failure);
        Log($"BATCH PREVIEW done={preview} actual={string.Join(",", batch.Select(v => Native(v).Count))}");
        var executed = SmartDimensionService.RunBatch(batch, settings, sources, false, () => false, Complete, Failure);
        Log($"BATCH CREATE done={executed} actual={string.Join(",", batch.Select(v => Native(v).Count))}");
        foreach (var view in batch) ExportPlanImage(doc, view, "batch-" + view.Scale);
        var cancelled = false;
        var partialBeforeCancel = 0;
        var cancelDone = SmartDimensionService.RunBatch(new[] { views.Last() }, settings, sources, false, () => cancelled, Complete, Failure, progressCount: (current, maximum) => { if (current >= 12) { partialBeforeCancel = Native(views.Last()).Count; cancelled = true; } });
        Log($"BATCH CANCEL requested={cancelled} done={cancelDone} partialBeforeCancel={partialBeforeCancel} actual={Native(views.Last()).Count}");
        // Prepare an unowned linear dimension from an existing native reference pair.
        ElementId manual = ElementId.InvalidElementId;
        var existingGrid = Native(gridView).FirstOrDefault(d => d.References.Size == 2);
        if (existingGrid != null && existingGrid.Curve is Line gridLine && existingGrid.Value is double distance)
        {
            using var tx = new Transaction(doc, "Manual native audit dimension");
            tx.Start();
            try
            {
                var refs = new ReferenceArray(); foreach (Reference reference in existingGrid.References) refs.Append(reference);
                var point = existingGrid.Origin - XYZ.BasisZ.CrossProduct(gridLine.Direction) * 2;
                var dimension = doc.Create.NewDimension(gridView, Line.CreateBound(point - gridLine.Direction * (distance / 2), point + gridLine.Direction * (distance / 2)), refs);
                manual = dimension.Id;
                if (tx.Commit() != TransactionStatus.Committed) manual = ElementId.InvalidElementId;
            }
            catch (Exception ex) { tx.RollBack(); Log("BATCH MANUAL ERROR " + ex.Message); }
        }
        string Signature(Dimension dimension) => string.Join("|", dimension.References.Cast<Reference>().Select(reference => reference.ConvertToStableRepresentation(doc)).OrderBy(value => value, StringComparer.Ordinal));
        var refresh = new[] { parallelView, gridView };
        // One existing mounting dimension and one chain emulate the earlier metadata format.
        var legacySchema = Autodesk.Revit.DB.ExtensibleStorage.Schema.Lookup(new Guid("416319e4-d562-4256-be40-610c1b6d07e6"));
        var legacy = Native(parallelView).Where(Owned).GroupBy(d => d.References.Size > 2).Select(group => group.First()).ToList();
        if (legacySchema != null && legacy.Count > 0)
        {
            using var tx = new Transaction(doc, "Audit earlier dimension reference metadata");
            tx.Start();
            foreach (var dimension in legacy)
            {
                var entity = dimension.GetEntity(legacySchema);
                entity.Set(legacySchema.GetField("References"), string.Join("|", dimension.References.Cast<Reference>().Select(r => r.ConvertToStableRepresentation(doc))));
                dimension.SetEntity(entity);
            }
            tx.Commit();
        }
        Log($"BATCH LEGACY count={legacy.Count}");
        var before = refresh.SelectMany(Native).Where(Owned).ToDictionary(d => d.Id, Signature);
        var beforeChains = refresh.SelectMany(Native).Count(d => Owned(d) && d.References.Size > 2);
        settings.Mode = DimensionRunMode.UpdateOwned;
        var updated = SmartDimensionService.RunBatch(refresh, settings, sources, false, () => false, Complete, Failure);
        var afterUpdate = refresh.SelectMany(Native).Where(Owned).ToDictionary(d => d.Id, Signature);
        Log($"BATCH UPDATE done={updated} before={before.Count} after={afterUpdate.Count} retained={afterUpdate.Count(pair => before.TryGetValue(pair.Key, out var signature) && signature == pair.Value)} chains={beforeChains} manualPreserved={manual != ElementId.InvalidElementId && doc.GetElement(manual) != null}");
        settings.Mode = DimensionRunMode.RecreateOwned;
        var recreated = SmartDimensionService.RunBatch(refresh, settings, sources, false, () => false, Complete, Failure);
        var afterRecreate = refresh.SelectMany(Native).Where(Owned).ToDictionary(d => d.Id, Signature);
        Log($"BATCH RECREATE done={recreated} before={afterUpdate.Count} after={afterRecreate.Count} newIds={afterRecreate.Keys.Count(id => !afterUpdate.ContainsKey(id))} sameReferences={afterRecreate.Values.OrderBy(x => x).SequenceEqual(afterUpdate.Values.OrderBy(x => x))} chains={refresh.SelectMany(Native).Count(d => Owned(d) && d.References.Size > 2)} manualPreserved={manual != ElementId.InvalidElementId && doc.GetElement(manual) != null}");
        ExportPlanImage(doc, parallelView, "recreated-parallel");
        ExportPlanImage(doc, gridView, "recreated-grids");
    }

    private static void TestEquipment(ViewPlan source)
    {
        var doc = source.Document;
        var crop = new PlanCropGeometry(source);
        IEnumerable<XYZ> PlanNormals(FamilyInstance family)
        {
            var t = family.GetTransform();
            return new[] { (FamilyInstanceReferenceType.CenterLeftRight, t.BasisX), (FamilyInstanceReferenceType.CenterFrontBack, t.BasisY), (FamilyInstanceReferenceType.CenterElevation, t.BasisZ) }
                .Where(pair => Math.Abs(pair.Item2.Z) < 0.01 && (family.GetReferences(pair.Item1)?.Count ?? 0) > 0).Select(pair => pair.Item2);
        }
        var families = new FilteredElementCollector(doc, source.Id).WherePasses(new ElementMulticategoryFilter(new[] { BuiltInCategory.OST_MechanicalEquipment, BuiltInCategory.OST_DuctTerminal })).WhereElementIsNotElementType().OfType<FamilyInstance>()
            .Where(f => f.Location is LocationPoint p && crop.AcceptsAnchor(p.Point)).ToList();
        var equipment = families.Where(f => PlanNormals(f).Count() >= 2).OrderByDescending(f => f.Category.Id.Value == (long)BuiltInCategory.OST_MechanicalEquipment).FirstOrDefault();
        Log($"DIM EQUIPMENT candidates={families.Count} twoPlanReferences={families.Count(f => PlanNormals(f).Count() >= 2)}");
        if (equipment == null) { Log("DIM EQUIPMENT no suitable real family with two native references"); return; }
        var point = ((LocationPoint)equipment.Location).Point;
        var transform = equipment.GetTransform();
        Log($"DIM EQUIPMENT BASIS {equipment.Id.Value} X={transform.BasisX} Y={transform.BasisY} Z={transform.BasisZ} refs={string.Join(",", new[] { FamilyInstanceReferenceType.CenterLeftRight, FamilyInstanceReferenceType.CenterFrontBack, FamilyInstanceReferenceType.CenterElevation }.Select(kind => kind + ":" + (equipment.GetReferences(kind)?.Count ?? 0)))}");
        var firstNormal = PlanNormals(equipment).First();
        var direction = new XYZ(firstNormal.X, firstNormal.Y, 0).Normalize();
        var normal = XYZ.BasisZ.CrossProduct(direction);
        ViewPlan view;
        using (var tx = new Transaction(doc, "Equipment native mounting references"))
        {
            tx.Start();
            view = (ViewPlan)doc.GetElement(source.Duplicate(ViewDuplicateOption.Duplicate));
            view.Name = "NPlugin equipment audit";
            view.ViewTemplateId = ElementId.InvalidElementId;
            view.Scale = 100;
            var z = view.GenLevel.ProjectElevation;
            var box = view.CropBox;
            var local = box.Transform.Inverse.OfPoint(point);
            box.Min = new XYZ(local.X - 15, local.Y - 15, box.Min.Z);
            box.Max = new XYZ(local.X + 15, local.Y + 15, box.Max.Z);
            view.CropBox = box;
            foreach (var axis in new[] { direction, normal })
            {
                var p = new XYZ(point.X, point.Y, z) + XYZ.BasisZ.CrossProduct(axis) * 5;
                Grid.Create(doc, Line.CreateBound(p - axis * 12, p + axis * 12));
            }
            tx.Commit();
        }
        var settings = SmartDimensionSettings.CreateDefault();
        settings.SearchRadiusMm = 10000;
        var category = equipment.Category.Id.Value == (long)BuiltInCategory.OST_DuctTerminal ? DimensionTargetKind.Terminal : DimensionTargetKind.Equipment;
        foreach (var rule in settings.Categories) { rule.Enabled = rule.Category == category; rule.ElementFilter = equipment.Name; rule.Support = DimensionSupport.Grid; }
        var host = new[] { new DimensionSource { Kind = DimensionSourceKind.Host } };
        var result = SmartDimensionEngine.Run(view, settings, host, false);
        int TargetCount() => new FilteredElementCollector(doc, view.Id).OfClass(typeof(Dimension)).Cast<Dimension>().Count(d => d.References.Cast<Reference>().Any(r => r.ElementId == equipment.Id));
        var firstCount = TargetCount();
        var repeat = SmartDimensionEngine.Run(view, settings, host, false);
        var native = new FilteredElementCollector(doc, view.Id).OfClass(typeof(Dimension)).Cast<Dimension>().Where(d => d.References.Cast<Reference>().Any(r => r.ElementId == equipment.Id)).ToList();
        var axes = native.Select(d => ((Line)d.Curve).Direction).ToList();
        var orthogonal = axes.Count == 2 && Math.Abs(axes[0].DotProduct(axes[1])) < 0.01;
        Log($"DIM EQUIPMENT id={equipment.Id.Value} type={equipment.Name} firstTargetNative={firstCount} targetNative={native.Count} orthogonal={orthogonal} created={result.Created} repeated={repeat.Created}");
        foreach (var dimension in native) Log($"DIM EQUIPMENT NATIVE {dimension.Id.Value} direction={((Line)dimension.Curve).Direction} value={dimension.Value} refs={string.Join("|", dimension.References.Cast<Reference>().Select(r => r.ConvertToStableRepresentation(doc)))}");
        foreach (var issue in result.Issues) Log("DIM EQUIPMENT ISSUE " + issue);
        ExportPlanImage(doc, view, "equipment-100");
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
