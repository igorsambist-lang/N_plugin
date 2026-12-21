using System.IO;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
using NPlugin.Core.Documentation;
using NPlugin.Services;
using NPlugin.Services.Documentation;
using NPlugin.Services.Documentation.Dimensions;

namespace NPlugin.Revit.DocumentationAudit;

internal static class WallRefreshAudit
{
    private sealed record Pair(long WallId, string WallUniqueId, ElementId TargetId, XYZ Point, XYZ WallNormal, double NearMm, double FarMm);
    private sealed record Snapshot(ElementId Id, long WallId, double ValueMm, bool Available);

    public static void Run(UIApplication ui, Document doc, ViewPlan source, XYZ center, string directory, string output, Action<string> log, Action<Document, ViewPlan, string> export)
    {
        var original = Path.Combine(directory, "Donskaya_PD_ST.rvt");
        if (!File.Exists(original)) throw new FileNotFoundException("Structural model copy missing", original);
        var baselinePath = Path.Combine(output, "Donskaya_PD_ST.rvt");
        var changedPath = Path.Combine(output, "Donskaya_PD_ST-moved.rvt");
        var removedPath = Path.Combine(output, "Donskaya_PD_ST-removed.rvt");
        File.Copy(original, baselinePath, true);
        var existing = new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>().FirstOrDefault(link => link.Name.Contains("Donskaya_PD_ST", StringComparison.OrdinalIgnoreCase));
        var transform = existing?.GetTotalTransform() ?? Transform.Identity;
        var working = ui.Application.OpenDocumentFile(ModelPathUtils.ConvertUserVisiblePathToModelPath(baselinePath), OpenOptionsFor(baselinePath));
        Pair pair;
        const double shiftMm = 120;
        try
        {
            pair = SelectPair(doc, source, center, working, transform, log);
            var wall = (Wall)working.GetElement(new ElementId(pair.WallId));
            var axis = (Line)((LocationCurve)wall.Location).Curve;
            var before = axis.Evaluate(0.5, true);
            using (var tx = new Transaction(working, "Move an actual structural wall in an audit copy"))
            {
                tx.Start();
                if (wall.Pinned) wall.Pinned = false;
                ElementTransformUtils.MoveElement(working, wall.Id, transform.Inverse.OfVector(pair.WallNormal) * (shiftMm / 304.8));
                tx.Commit();
            }
            var moved = ((LocationCurve)wall.Location).Curve.Evaluate(0.5, true);
            log($"WALL EDIT id={wall.Id.Value} sameUniqueId={wall.UniqueId == pair.WallUniqueId} actualShiftMm={Math.Abs((moved - before).DotProduct(transform.Inverse.OfVector(pair.WallNormal))) * 304.8:F3}");
            working.SaveAs(changedPath, new SaveAsOptions { OverwriteExistingFile = true });
            using (var tx = new Transaction(working, "Remove the referenced wall in another audit copy"))
            {
                tx.Start();
                working.Delete(wall.Id);
                tx.Commit();
            }
            working.SaveAs(removedPath, new SaveAsOptions { OverwriteExistingFile = true });
        }
        finally { working.Close(false); }

        var link = Load(doc, existing, baselinePath);
        var linkId = link.Id;
        var actualTransform = link.GetTotalTransform();
        log($"WALL LINK id={linkId.Value} origin={actualTransform.Origin} transformPreserved={actualTransform.Origin.IsAlmostEqualTo(transform.Origin) && actualTransform.BasisX.IsAlmostEqualTo(transform.BasisX) && actualTransform.BasisY.IsAlmostEqualTo(transform.BasisY)}");
        var target = (MEPCurve)doc.GetElement(pair.TargetId);
        var category = target is Pipe ? DimensionTargetKind.Pipe : DimensionTargetKind.Duct;
        var scenarios = new List<(ViewPlan View, SmartDimensionSettings Settings, Snapshot Before)>();
        foreach (var anchor in new[] { WallAnchor.NearFace, WallAnchor.FarFace })
        {
            var view = IsolateRoute(doc, source, target, pair.Point, anchor);
            var settings = SmartDimensionSettings.CreateDefault();
            settings.SearchRadiusMm = Math.Max(1000, pair.FarMm + 100);
            settings.WallAnchor = anchor;
            foreach (var rule in settings.Categories) { rule.Enabled = rule.Category == category; rule.Support = DimensionSupport.Wall; }
            var report = SmartDimensionEngine.Run(view, settings, Sources(link), false);
            var repeat = SmartDimensionEngine.Run(view, settings, Sources(link), false);
            var native = Native(view, linkId, target.Id).FirstOrDefault();
            var expected = anchor == WallAnchor.NearFace ? pair.NearMm : pair.FarMm;
            log($"WALL {anchor} created={report.Created} repeated={repeat.Created} expectedMm={expected:F3} actualMm={native?.ValueMm:F3} actualWall={native?.WallId} expectedWall={pair.WallId} pass={native != null && native.WallId == pair.WallId && Math.Abs(native.ValueMm - expected) <= 1}");
            foreach (var issue in report.Issues.Take(15)) log($"WALL {anchor} ISSUE {issue}");
            if (native != null) scenarios.Add((view, settings, native));
            export(doc, view, "wall-" + anchor);
        }
        if (scenarios.Count == 0) { log("WALL REFRESH SKIPPED no actual mounting dimension"); return; }

        link = Load(doc, link, changedPath);
        var changedWall = link.GetLinkDocument().GetElement(new ElementId(pair.WallId));
        log($"WALL RELOAD moved instanceSame={link.Id == linkId} wallUniqueIdSame={changedWall?.UniqueId == pair.WallUniqueId}");
        foreach (var scenario in scenarios)
        {
            var moved = Native(scenario.View, link.Id, target.Id).FirstOrDefault();
            var delta = moved == null ? double.NaN : Math.Abs(moved.ValueMm - scenario.Before.ValueMm);
            log($"WALL RELOAD {scenario.Settings.WallAnchor} originalId={scenario.Before.Id.Value} nativeId={moved?.Id.Value} beforeMm={scenario.Before.ValueMm:F3} afterMm={moved?.ValueMm:F3} deltaMm={delta:F3} availableAtReload={moved?.Available} geometryPass={moved != null && moved.Id == scenario.Before.Id && moved.WallId == scenario.Before.WallId && Math.Abs(delta - shiftMm) <= 1}");
            scenario.Settings.Mode = DimensionRunMode.UpdateOwned;
            var update = SmartDimensionEngine.Run(scenario.View, scenario.Settings, Sources(link), false);
            var updated = Native(scenario.View, link.Id, target.Id).FirstOrDefault();
            log($"WALL UPDATE {scenario.Settings.WallAnchor} operations={update.Created} sameId={moved != null && updated?.Id == moved.Id} valueMm={updated?.ValueMm:F3} sameWall={updated?.WallId == scenario.Before.WallId}");
            foreach (var issue in update.Issues) log("WALL UPDATE ISSUE " + issue);
            scenario.Settings.Mode = DimensionRunMode.RecreateOwned;
            var recreate = SmartDimensionEngine.Run(scenario.View, scenario.Settings, Sources(link), false);
            var recreated = Native(scenario.View, link.Id, target.Id).FirstOrDefault();
            log($"WALL RECREATE {scenario.Settings.WallAnchor} operations={recreate.Created} newId={updated != null && recreated != null && updated.Id != recreated.Id} valueMm={recreated?.ValueMm:F3} sameWall={recreated?.WallId == scenario.Before.WallId}");
            foreach (var issue in recreate.Issues) log("WALL RECREATE ISSUE " + issue);
            export(doc, scenario.View, "wall-reloaded-" + scenario.Settings.WallAnchor);
        }
        link = Load(doc, link, removedPath);
        log($"WALL RELOAD removed instanceSame={link.Id == linkId} wallMissing={link.GetLinkDocument().GetElement(new ElementId(pair.WallId)) == null}");
        foreach (var scenario in scenarios)
        {
            var after = Native(scenario.View, link.Id, target.Id);
            scenario.Settings.Mode = DimensionRunMode.UpdateOwned;
            var result = SmartDimensionEngine.Run(scenario.View, scenario.Settings, Sources(link), false);
            log($"WALL REMOVED {scenario.Settings.WallAnchor} surviving={after.Count} available={after.Count(d => d.Available)} updateOperations={result.Created} excluded={result.Excluded}");
            foreach (var issue in result.Issues) log("WALL REMOVED ISSUE " + issue);
        }
    }

    private static OpenOptions OpenOptionsFor(string path)
    {
        var options = new OpenOptions();
        if (BasicFileInfo.Extract(path).IsWorkshared) options.DetachFromCentralOption = DetachFromCentralOption.DetachAndDiscardWorksets;
        return options;
    }

    private static DimensionSource[] Sources(RevitLinkInstance link) => new[] { new DimensionSource { Link = link, Kind = DimensionSourceKind.Structure, Priority = 0 } };

    private static RevitLinkInstance Load(Document doc, RevitLinkInstance existing, string path)
    {
        var modelPath = ModelPathUtils.ConvertUserVisiblePathToModelPath(path);
        if (existing != null)
        {
            ((RevitLinkType)doc.GetElement(existing.GetTypeId())).LoadFrom(modelPath, new WorksetConfiguration(WorksetConfigurationOption.OpenAllWorksets));
            return (RevitLinkInstance)doc.GetElement(existing.Id);
        }
        using var tx = new Transaction(doc, "Load actual structural wall reference");
        tx.Start();
        var type = RevitLinkType.Create(doc, modelPath, new RevitLinkOptions(false));
        var result = RevitLinkInstance.Create(doc, type.ElementId);
        tx.Commit();
        return result;
    }

    private static Pair SelectPair(Document host, ViewPlan view, XYZ center, Document linked, Transform transform, Action<string> log)
    {
        using var range = view.GetViewRange();
        var level = host.GetElement(range.GetLevelId(PlanViewPlane.CutPlane)) as Level ?? view.GenLevel;
        var elevation = level.ProjectElevation + range.GetOffset(PlanViewPlane.CutPlane);
        var targets = new FilteredElementCollector(host, view.Id).OfClass(typeof(MEPCurve)).Cast<MEPCurve>().Where(curve => curve is Pipe || curve is Duct).Where(curve => curve.Location is LocationCurve lc && lc.Curve is Line line && Math.Abs(line.Direction.Z) < 0.01).ToList();
        var walls = new FilteredElementCollector(linked).OfClass(typeof(Wall)).Cast<Wall>().Where(wall => wall.Location is LocationCurve lc && lc.Curve is Line && wall.GroupId == ElementId.InvalidElementId).ToList();
        var inverse = transform.Inverse;
        var surfaces = new List<(Wall Wall, List<PlanarFace> Faces)>();
        foreach (var wall in walls)
        {
            try
            {
                var faces = new[] { ShellLayerType.Interior, ShellLayerType.Exterior }.SelectMany(side => HostObjectUtils.GetSideFaces(wall, side)).Select(reference => wall.GetGeometryObjectFromReference(reference)).OfType<PlanarFace>().Where(face => Math.Abs(transform.OfVector(face.FaceNormal).Z) < 0.01).ToList();
                if (faces.Count >= 2) surfaces.Add((wall, faces));
            }
            catch { }
        }
        var pairs = new List<Pair>();
        var crop = new PlanCropGeometry(view);
        foreach (var target in targets)
        {
            var line = (Line)((LocationCurve)target.Location).Curve;
            var point = line.Evaluate(0.5, true);
            if (!crop.AcceptsAnchor(point)) continue;
            var probe = inverse.OfPoint(new XYZ(point.X, point.Y, elevation));
            var localDirection = inverse.OfVector(line.Direction);
            var targetPairs = new List<Pair>();
            foreach (var surface in surfaces)
            {
                var distances = new List<(double Distance, XYZ Normal)>();
                foreach (var face in surface.Faces)
                {
                    if (Math.Abs(face.FaceNormal.DotProduct(localDirection)) > 0.001) continue;
                    var onPlane = probe - face.FaceNormal * ((probe - face.Origin).DotProduct(face.FaceNormal));
                    var projected = face.Project(onPlane);
                    if (projected == null || projected.XYZPoint.DistanceTo(onPlane) > 1.0 / 304.8 || !face.IsInside(projected.UVPoint)) continue;
                    distances.Add((Math.Abs((probe - face.Origin).DotProduct(face.FaceNormal)) * 304.8, transform.OfVector(face.FaceNormal).Normalize()));
                }
                if (distances.Count < 2) continue;
                var byDistance = distances.OrderBy(item => item.Distance).ToList();
                if (byDistance[0].Distance < 50 || byDistance.Last().Distance - byDistance[0].Distance < 60) continue;
                targetPairs.Add(new Pair(surface.Wall.Id.Value, surface.Wall.UniqueId, target.Id, point, byDistance[0].Normal, byDistance[0].Distance, byDistance.Last().Distance));
            }
            var closest = targetPairs.OrderBy(pair => pair.NearMm).FirstOrDefault();
            if (closest != null && closest.NearMm >= 250 && closest.FarMm <= 6000) pairs.Add(closest);
        }
        log($"WALL PAIR candidates={pairs.Count} horizontalTargets={targets.Count} actualWalls={walls.Count} wallsWithFaces={surfaces.Count} cutElevationMm={elevation * 304.8:F1}");
        var selected = pairs.OrderBy(pair => new XYZ(pair.Point.X - center.X, pair.Point.Y - center.Y, 0).GetLength()).FirstOrDefault() ?? throw new InvalidOperationException("No real MEP segment paired with two valid structural wall faces at the plan cut");
        log($"WALL PAIR chosen wall={selected.WallId} uid={selected.WallUniqueId} target={selected.TargetId.Value} nearMm={selected.NearMm:F3} farMm={selected.FarMm:F3}");
        return selected;
    }

    private static ViewPlan IsolateRoute(Document doc, ViewPlan source, MEPCurve target, XYZ point, WallAnchor anchor)
    {
        using var tx = new Transaction(doc, "Audit wall face mounting dimension");
        tx.Start();
        var view = (ViewPlan)doc.GetElement(source.Duplicate(ViewDuplicateOption.Duplicate));
        view.Name = "NPlugin structural wall " + anchor;
        view.ViewTemplateId = ElementId.InvalidElementId;
        view.Scale = 100;
        var crop = view.CropBox;
        var local = crop.Transform.Inverse.OfPoint(point);
        crop.Min = new XYZ(local.X - 18, local.Y - 18, crop.Min.Z);
        crop.Max = new XYZ(local.X + 18, local.Y + 18, crop.Max.Z);
        view.CropBox = crop;
        view.CropBoxActive = true;
        var hiddenLinks = new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>().Where(item => item.IsHidden(view) && item.CanBeHidden(view)).Select(item => item.Id).ToList();
        if (hiddenLinks.Count > 0) view.UnhideElements(hiddenLinks);
        var hidden = new FilteredElementCollector(doc, view.Id).OfClass(typeof(MEPCurve)).WhereElementIsNotElementType().Where(element => element.Id != target.Id && element.CanBeHidden(view)).Select(element => element.Id).ToList();
        if (hidden.Count > 0) view.HideElements(hidden);
        tx.Commit();
        return view;
    }

    private static List<Snapshot> Native(ViewPlan view, ElementId linkId, ElementId targetId)
    {
        var result = new List<Snapshot>();
        foreach (var dimension in new FilteredElementCollector(view.Document).OfClass(typeof(Dimension)).Cast<Dimension>().Where(dimension => dimension.OwnerViewId == view.Id && dimension is not SpotDimension))
        {
            try
            {
                var references = dimension.References.Cast<Reference>().ToList();
                if (!references.Any(reference => reference.ElementId == targetId && reference.LinkedElementId == ElementId.InvalidElementId)) continue;
                var linked = references.FirstOrDefault(reference => reference.ElementId == linkId);
                if (linked == null) continue;
                result.Add(new Snapshot(dimension.Id, linked.LinkedElementId.Value, (dimension.Value ?? double.NaN) * 304.8, dimension.AreReferencesAvailable));
            }
            catch { }
        }
        return result;
    }
}
