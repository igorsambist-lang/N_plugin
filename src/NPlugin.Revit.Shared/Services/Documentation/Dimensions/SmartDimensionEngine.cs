using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.DB.Electrical;
using NPlugin.Core;
using NPlugin.Core.Documentation;
using NPlugin.Infrastructure;
using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Services.Documentation.Dimensions;

public sealed class SmartDimensionReport
{
    public int Elements { get; internal set; }
    public int Runs { get; internal set; }
    public int Potential { get; internal set; }
    public int Created { get; internal set; }
    public int Duplicates { get; internal set; }
    public int Excluded { get; internal set; }
    public List<string> Issues { get; } = new List<string>();
}

public static class SmartDimensionEngine
{
    private static readonly DimensionSource Host = new DimensionSource { Kind = DimensionSourceKind.Host };

    public static SmartDimensionReport Run(ViewPlan view, SmartDimensionSettings settings, IReadOnlyList<DimensionSource> sources, bool analyzeOnly, Func<bool> shouldCancel = null, Action<string> progress = null, Action<int, int> progressCount = null)
    {
        settings.Validate();
        var document = view.Document;
        var report = new SmartDimensionReport();
        progress?.Invoke(view.Name + " — " + Loc.Get("Dimension_PreparingSupports"));
        var supportReferences = CollectSupports(view, sources, settings.WallAnchor, settings.ColumnCenter, report, shouldCancel, progress);
        if (shouldCancel?.Invoke() == true) return report;
        var existing = ExistingPairs(view);
        var runId = Guid.NewGuid();
        var pending = new List<PendingParallel>();
        var existingDimensions = DimensionsOfView(view).Where(d => !(d is SpotDimension)).ToList();
        var existingTargets = new HashSet<ElementId>(existingDimensions.SelectMany(LocalReferences));
        var dimensionsByTarget = existingDimensions.SelectMany(dimension => LocalReferences(dimension)
            .Select(id => new { Target = HostId(document.GetElement(id)), Dimension = dimension }))
            .Where(item => item.Target != null).ToLookup(item => item.Target, item => item.Dimension);
        var angle = Math.Cos(settings.AngularToleranceDegrees * Math.PI / 180);
        var planCutElevation = NativeDimensionReferences.PlanCutElevation(view);
        var crop = new PlanCropGeometry(view);
        var visible = new FilteredElementCollector(document, view.Id).WhereElementIsNotElementType().ToElements();
        var rules = settings.Categories.Where(r => r.Enabled).ToDictionary(r => r.Category);
        var targets = visible.Select(e => new { Element = e, Kind = Classify(e) }).Where(x => x.Kind.HasValue && rules.ContainsKey(x.Kind.Value))
            .Where(x => MatchesFilter(x.Element, rules[x.Kind.Value])).OrderBy(x => rules[x.Kind.Value].Priority).ThenBy(x => Ids.GetValue(x.Element.Id)).ToList();
        var largePlan = targets.Count >= 90 || existingDimensions.Count >= 60;
        var densePlan = view.Scale >= 100 && largePlan;
        progress?.Invoke(view.Name + " — " + Loc.Get("Dimension_PreparingPlacement"));
        var preparingPlacement = true;
        var placement = new DimensionPlacement(view, settings.AvoidModelText, settings.StrictDenseText, densePlan, shouldCancel, () => progress?.Invoke(view.Name + " — " + Loc.Get(preparingPlacement ? "Dimension_PreparingPlacement" : "Dimension_FindingPosition")));
        preparingPlacement = false;
        if (shouldCancel?.Invoke() == true) return report;
        if (settings.Mode == DimensionRunMode.UpdateOwned || settings.Mode == DimensionRunMode.RecreateOwned)
            return RefreshOwned(view, settings, existingDimensions, sources, analyzeOnly, shouldCancel, progress, progressCount, report, runId, placement);
        report.Elements = targets.Count;
        var runs = targets.Where(target => target.Element is MEPCurve).GroupBy(target => target.Kind.Value).SelectMany(group => MepRunPlanner.Build(view, group.Select(item => (MEPCurve)item.Element), settings, rules[group.Key].Anchor)).ToList();
        var runByMember = runs.SelectMany(run => run.Members.Select(member => new { member.Id, Run = run })).ToDictionary(item => item.Id, item => item.Run);
        report.Runs = runs.Count;
        var processed = 0;
        progressCount?.Invoke(0, targets.Count);
        foreach (var target in targets)
        {
            if (shouldCancel?.Invoke() == true) break;
            if (processed % 25 == 0) progress?.Invoke(view.Name + " — " + Loc.Format("Dimension_BatchProgress", processed / 25 + 1, (targets.Count + 24) / 25));
            progressCount?.Invoke(++processed, targets.Count);
            progress?.Invoke(view.Name + ": " + Ids.GetValue(target.Element.Id));
            var rule = rules[target.Kind.Value];
            if (settings.Mode == DimensionRunMode.SkipDimensioned && existingTargets.Contains(target.Element.Id)) { report.Duplicates++; continue; }
            if (target.Element is MEPCurve vertical && MepRunPlanner.IsVerticalProjection(vertical, settings.LinearToleranceMm / 304.8))
            { Exclude(report, target.Element, Loc.Get("Dimension_Vertical")); continue; }
            if (target.Element is MEPCurve && runByMember.TryGetValue(target.Element.Id, out var run))
            {
                if (run.Representative.Id != target.Element.Id) continue;
                if ((settings.Mode == DimensionRunMode.AddMissing || settings.Mode == DimensionRunMode.SkipDimensioned) && HasRunMountingDimension(run, run.Members.SelectMany(member => dimensionsByTarget[member.Id]).Distinct(), angle)) { report.Duplicates++; continue; }
            }
            var point = target.Element.GetVisibleLocationPoint(view);
            if (point == null || !crop.AcceptsAnchor(point)) continue;
            List<NativeDimensionReference> refs;
            try
            {
                var geometryElement = target.Element;
                if (rule.IncludeInsulation && rule.Anchor != DimensionAnchor.Center && target.Element is MEPCurve)
                {
                    var insulation = InsulationLiningBase.GetInsulationIds(document, target.Element.Id).Select(id => document.GetElement(id)).Where(element => element != null).ToList();
                    if (insulation.Count == 0) { Exclude(report, target.Element, Loc.Get("Dimension_NoInsulation")); continue; }
                    refs = insulation.SelectMany(element => NativeDimensionReferences.Sides(element, Host, DimensionSupport.Any)).ToList();
                }
                else refs = (rule.Anchor == DimensionAnchor.Center ? NativeDimensionReferences.Center(geometryElement, Host) : NativeDimensionReferences.Sides(geometryElement, Host, DimensionSupport.Any)).ToList();
            }
            catch (Exception ex) { Exclude(report, target.Element, ex.Message); continue; }
            if (refs.Count == 0) { Exclude(report, target.Element, Loc.Get("Dimension_NoReference")); continue; }
            if (target.Element is MEPCurve curve && curve.Location is LocationCurve location && location.Curve is Line axisLine)
            {
                var delta = axisLine.GetEndPoint(1) - axisLine.GetEndPoint(0);
                var horizontal = new XYZ(delta.X, delta.Y, 0);
                if (horizontal.GetLength() < 1e-7) { Exclude(report, target.Element, Loc.Get("Dimension_Vertical") ); continue; }
                refs = refs.Where(reference => Math.Abs(reference.Normal.DotProduct(horizontal.Normalize())) <= Math.Sin(settings.AngularToleranceDegrees * Math.PI / 180)).ToList();
            }
            else if (settings.EquipmentUsePlanDirections)
                refs = refs.Where(reference => Math.Abs(reference.Normal.DotProduct(view.RightDirection)) >= angle || Math.Abs(reference.Normal.DotProduct(view.UpDirection)) >= angle).ToList();
            if (rule.Anchor == DimensionAnchor.PositiveEdge || rule.Anchor == DimensionAnchor.NegativeEdge)
            {
                var positive = rule.Anchor == DimensionAnchor.PositiveEdge;
                refs = refs.Where(reference =>
                {
                    var direction = reference.Normal.DotProduct(view.RightDirection) >= 0 ? reference.Normal : -reference.Normal;
                    if (Math.Abs(reference.Normal.DotProduct(view.RightDirection)) < 0.001) direction = reference.Normal.DotProduct(view.UpDirection) >= 0 ? reference.Normal : -reference.Normal;
                    var side = (reference.Point - point).DotProduct(direction);
                    return positive ? side > 1e-6 : side < -1e-6;
                }).ToList();
            }
            var chosenNormals = new List<XYZ>();
            if (!(target.Element is MEPCurve) && settings.Mode == DimensionRunMode.AddMissing)
            {
                foreach (var dimension in dimensionsByTarget[target.Element.Id])
                {
                    try
                    {
                        if (!(dimension.Curve is Line dimensionAxis) || !dimension.References.Cast<Reference>().Any(reference => reference.LinkedElementId == ElementId.InvalidElementId && reference.ElementId == target.Element.Id) ||
                            !dimension.References.Cast<Reference>().Any(reference => IsMountingSupport(document, reference))) continue;
                        var normal = dimensionAxis.Direction;
                        if (!refs.Any(reference => Math.Abs(reference.Normal.DotProduct(normal)) >= angle) || chosenNormals.Any(existingNormal => Math.Abs(existingNormal.DotProduct(normal)) > Math.Sin(settings.AngularToleranceDegrees * Math.PI / 180))) continue;
                        chosenNormals.Add(normal);
                        report.Duplicates++;
                    }
                    catch { }
                }
                if (chosenNormals.Count >= rule.Directions) continue;
            }
            var candidates = refs.SelectMany(reference => supportReferences.Where(support => support.LinkId != null || support.ElementId != target.Element.Id)
                .Where(support => rule.Support == DimensionSupport.Any || support.Support == rule.Support)
                .Where(support => reference.IsParallel(support, angle))
                .Select(support => new { Target = reference, Support = support, Distance = reference.DistanceTo(support) }))
                .Where(candidate => settings.AcceptDistance(candidate.Distance.FeetToMillimeters(), rule))
                .Where(candidate => candidate.Support.Covers(point, settings.LinearToleranceMm / 304.8, candidate.Support.Support == DimensionSupport.Wall ? planCutElevation : null))
                .ToList();
            var ordered = candidates.GroupBy(candidate => new { candidate.Support.LinkId, candidate.Support.ElementId })
                .OrderBy(group => group.Min(candidate => candidate.Support.Priority)).ThenBy(group => group.Min(candidate => candidate.Support.Support))
                .ThenBy(group => group.Min(candidate => candidate.Distance)).ThenBy(group => group.Key.LinkId == null ? 0 : Ids.GetValue(group.Key.LinkId)).ThenBy(group => Ids.GetValue(group.Key.ElementId))
                .SelectMany(group => group.OrderBy(candidate => rule.Anchor == DimensionAnchor.FarEdge || settings.WallAnchor == WallAnchor.FarFace ? -candidate.Distance : candidate.Distance).ThenBy(candidate => Pair(document, candidate.Target.Reference, candidate.Support.Reference), StringComparer.Ordinal));
            var attempted = 0;
            var targetTimer = System.Diagnostics.Stopwatch.StartNew();
            bool StopTarget() => shouldCancel?.Invoke() == true || (largePlan && targetTimer.Elapsed.TotalSeconds >= 15);
            foreach (var candidate in ordered)
            {
                if (shouldCancel?.Invoke() == true) break;
                // Two independent mounting directions must be perpendicular within the configured angular tolerance.
                if (chosenNormals.Any(normal => Math.Abs(normal.DotProduct(candidate.Target.Normal)) > Math.Sin(settings.AngularToleranceDegrees * Math.PI / 180))) continue;
                if (++attempted % 8 == 0) progress?.Invoke(view.Name + ": " + Ids.GetValue(target.Element.Id) + " / " + attempted);
                if (largePlan && (attempted > 48 || targetTimer.Elapsed.TotalSeconds >= 15)) { report.Issues.Add($"{Ids.GetValue(target.Element.Id)}: {Loc.Get("Dimension_CandidateLimit")}"); break; }
                var key = Pair(document, candidate.Target.Reference, candidate.Support.Reference);
                if (key == null) continue;
                if (existing.ContainsKey(key))
                {
                    report.Duplicates++;
                    chosenNormals.Add(candidate.Target.Normal);
                }
                else
                {
                    var normal = candidate.Target.Normal;
                    var lines = placement.FindCandidates(point, normal, candidate.Target.Point, candidate.Support.Point, settings.PaperOffsetMm, shouldStop: StopTarget).Take(placement.IsDense ? 16 : 6).ToList();
                    if (lines.Count == 0) { report.Issues.Add($"{Ids.GetValue(target.Element.Id)}: {Loc.Get("Dimension_NoClearance")}"); continue; }
                    report.Potential++;
                    if (rule.CombineParallel && target.Element is MEPCurve && settings.Mode == DimensionRunMode.AddMissing)
                    {
                        // Validate the two native references before scheduling a multi-reference chain.
                        if (!TryPositions(lines.Take(placement.IsDense ? lines.Count : 1), line =>
                        {
                            var created = Create(view, line, new[] { candidate.Target.Reference, candidate.Support.Reference }, candidate.Distance, rule.DimensionTypeName, true, out var issue, settings, runId, rule.Anchor, candidate.Support.Support, placement: placement, reserveText: false);
                            return (created, issue);
                        }, out var validationFailure, StopTarget))
                        {
                            report.Issues.Add($"{Ids.GetValue(target.Element.Id)}: {validationFailure}");
                            continue;
                        }
                        pending.Add(new PendingParallel { Target = candidate.Target, Support = candidate.Support, Anchor = point, Distance = candidate.Distance, Rule = rule });
                        chosenNormals.Add(candidate.Target.Normal);
                        break;
                    }
                    if (!TryPositions(lines, line =>
                    {
                        var created = Create(view, line, new[] { candidate.Target.Reference, candidate.Support.Reference }, candidate.Distance, rule.DimensionTypeName, analyzeOnly, out var issue, settings, runId, rule.Anchor, candidate.Support.Support, placement: placement);
                        return (created, issue);
                    }, out var failure, StopTarget))
                    {
                        report.Issues.Add($"{Ids.GetValue(target.Element.Id)}: {failure}");
                        continue;
                    }
                    existing[key] = ElementId.InvalidElementId;
                    if (!analyzeOnly) report.Created++;
                    chosenNormals.Add(normal);
                }
                if (chosenNormals.Count == rule.Directions || target.Element is MEPCurve) break;
            }
            if (chosenNormals.Count < (target.Element is MEPCurve ? 1 : rule.Directions))
                Exclude(report, target.Element, Loc.Get("Dimension_Incomplete"));
        }
        if (pending.Count > 0 && shouldCancel?.Invoke() != true) progress?.Invoke(view.Name + " — " + Loc.Get("Dimension_PreparingChains"));
        if (pending.Count > 0 && shouldCancel?.Invoke() != true) CreateParallelChains(view, settings, pending, analyzeOnly, report, runId, placement, shouldCancel, progress);
        if (settings.IncludeGridDimensions && shouldCancel?.Invoke() != true) CreateGridChains(view, settings, supportReferences, analyzeOnly, report, runId, placement, shouldCancel, progress);
        return report;
    }

    private static SmartDimensionReport RefreshOwned(ViewPlan view, SmartDimensionSettings settings, List<Dimension> dimensions, IReadOnlyList<DimensionSource> sources, bool analysis, Func<bool> shouldCancel, Action<string> progress, Action<int, int> progressCount, SmartDimensionReport report, Guid runId, DimensionPlacement placement)
    {
        var doc = view.Document;
        var rules = settings.Categories.Where(rule => rule.Enabled).ToDictionary(rule => rule.Category);
        var owned = dimensions.Where(DimensionOwnership.IsOwned).OrderBy(dimension => Ids.GetValue(dimension.Id)).ToList();
        report.Elements = owned.Count;
        progressCount?.Invoke(0, owned.Count);
        var processed = 0;
        foreach (var previous in owned)
        {
            if (shouldCancel?.Invoke() == true) break;
            progressCount?.Invoke(++processed, owned.Count);
            progress?.Invoke(view.Name + ": " + Ids.GetValue(previous.Id));
            var oldId = previous.Id;
            try
            {
                if (previous.Pinned || previous.GroupId != ElementId.InvalidElementId || !(previous.Curve is Line oldLine) || !DimensionOwnership.TryRead(previous, out var anchor, out var support)) continue;
                if (!previous.AreReferencesAvailable)
                {
                    Exclude(report, previous, Loc.Get("Dimension_ReferenceUnavailable"));
                    continue;
                }
                var segments = previous.Segments.Cast<DimensionSegment>().ToList();
                if (segments.Count > 0 ? segments.Any(segment => segment.IsLocked) : previous.IsLocked) continue;
                var references = previous.References.Cast<Reference>().ToArray();
                if (references.Any(reference => doc.GetElement(reference.ElementId) == null || reference.LinkedElementId != ElementId.InvalidElementId &&
                    (!(doc.GetElement(reference.ElementId) is RevitLinkInstance link) || link.GetLinkDocument()?.GetElement(reference.LinkedElementId) == null)))
                {
                    Exclude(report, previous, Loc.Get("Dimension_ReferenceUnavailable"));
                    continue;
                }
                var targets = references.Where(reference => reference.LinkedElementId == ElementId.InvalidElementId).Select(reference => doc.GetElement(reference.ElementId)).Where(element => element != null && !IsMountingSupport(doc, new Reference(element))).Select(element => doc.GetElement(HostId(element))).Where(element => element != null).ToList();
                if (targets.Count == 0 && !settings.IncludeGridDimensions) continue;
                var targetRules = targets.Select(element => Classify(element) is DimensionTargetKind kind && rules.TryGetValue(kind, out var rule) && MatchesFilter(element, rule) ? rule : null).ToList();
                if (targetRules.Any(rule => rule == null)) continue;
                if (references.Any(reference => IsMountingSupport(doc, reference) && !sources.Any(source => source.Link == null ? reference.LinkedElementId == ElementId.InvalidElementId : reference.ElementId == source.Link.Id))) continue;
                var values = segments.Select(segment => segment.Value ?? double.NaN).ToArray();
                var total = segments.Count > 0 ? values.Sum() : previous.Value ?? double.NaN;
                if (double.IsNaN(total) || total <= doc.Application.ShortCurveTolerance) continue;
                var start = segments.Count > 0 ? segments[0].Origin : previous.Origin;
                var end = segments.Count > 0 ? segments.Last().Origin : previous.Origin;
                // Native segment origins are midpoints. Their order can be opposite to Curve.Direction.
                var midpoint = start;
                if (segments.Count > 0)
                {
                    var direction = (end - start).Normalize();
                    midpoint = (start - direction * (values[0] / 2) + end + direction * (values.Last() / 2)) / 2;
                }
                var a = midpoint - oldLine.Direction * (total / 2);
                var b = midpoint + oldLine.Direction * (total / 2);
                var typeName = targetRules.Select(rule => rule.DimensionTypeName).FirstOrDefault(name => !string.IsNullOrWhiteSpace(name)) ?? doc.GetElement(previous.GetTypeId())?.Name;
                placement.IgnoredDimension = oldId;
                var alternatives = placement.FindCandidates(midpoint, oldLine.Direction, a, b, settings.PaperOffsetMm).Take(placement.IsDense ? 16 : 8).ToList();
                report.Potential++;
                if (TryPositions(alternatives, line =>
                {
                    var created = Create(view, line, references, total, typeName, analysis, out var issue, settings, runId, anchor, support, oldId, placement, expectedSegments: values.Length > 1 ? values : null);
                    return (created, issue);
                }, out var reason))
                { if (!analysis) report.Created++; }
                else Exclude(report, previous, reason);
            }
            catch (Exception ex) { report.Excluded++; report.Issues.Add($"{Ids.GetValue(oldId)}: {ex.Message}"); }
            finally { placement.IgnoredDimension = null; }
        }
        return report;
    }

    private static bool TryPositions(IEnumerable<Line> lines, Func<Line, (bool Created, string Reason)> attempt, out string reason, Func<bool> shouldStop = null)
    {
        reason = Loc.Get("Dimension_NoClearance");
        foreach (var line in lines)
        {
            if (shouldStop?.Invoke() == true) { reason = Loc.Get("Dimension_CandidateLimit"); break; }
            var result = attempt(line);
            reason = result.Reason;
            if (result.Created) return true;
            // Invalid native references and incorrect values do not become valid by moving the dimension line.
            if (reason != Loc.Get("Dimension_NoClearance") && reason != Loc.Get("Dimension_NotVisible") && reason != Loc.Get("PlanTag_TransactionFailed")) break;
        }
        return false;
    }

    private sealed class PendingParallel
    {
        public NativeDimensionReference Target;
        public NativeDimensionReference Support;
        public XYZ Anchor;
        public double Distance;
        public DimensionCategoryRule Rule;
    }

    private static void CreateParallelChains(ViewPlan view, SmartDimensionSettings settings, List<PendingParallel> pending, bool analysis,
        SmartDimensionReport report, Guid runId, DimensionPlacement placement, Func<bool> shouldCancel, Action<string> progress)
    {
        var doc = view.Document;
        var groups = pending.GroupBy(item => new
        {
            Support = item.Support.Reference.ConvertToStableRepresentation(doc),
            Side = Math.Sign((item.Target.Point - item.Support.Point).DotProduct(item.Support.Normal)),
            item.Rule.DimensionTypeName,
            item.Rule.Category
        });
        foreach (var group in groups)
        {
            if (shouldCancel?.Invoke() == true) return;
            progress?.Invoke(view.Name + " — " + Loc.Get("Dimension_PreparingChains"));
            var candidates = group.OrderBy(item => item.Distance).ToList();
            var normal = candidates[0].Support.Normal;
            var direction = XYZ.BasisZ.CrossProduct(normal);
            double MinAlong(PendingParallel item) => Math.Max(item.Support.MinAlong, item.Target.Normal.DotProduct(normal) >= 0 ? item.Target.MinAlong : -item.Target.MaxAlong);
            double MaxAlong(PendingParallel item) => Math.Min(item.Support.MaxAlong, item.Target.Normal.DotProduct(normal) >= 0 ? item.Target.MaxAlong : -item.Target.MinAlong);
            double minGap = Math.Max(settings.LinearToleranceMm, settings.EnableMinimumDistance ? candidates[0].Rule.MinimumDistanceMm ?? settings.MinimumDistanceMm : 0) / 304.8;
            var remaining = new List<PendingParallel>(candidates);
            while (remaining.Count > 1)
            {
                if (shouldCancel?.Invoke() == true) return;
                progress?.Invoke(view.Name + " — " + Loc.Get("Dimension_PreparingChains") + " " + remaining.Count);
                // Sweep interval starts to find the largest compatible subset. An unrelated short run must not block an otherwise valid chain.
                var unique = remaining.Select(MinAlong).Distinct().Select(position =>
                {
                    var compatible = new List<PendingParallel>();
                    foreach (var candidate in remaining.Where(item => MinAlong(item) <= position && MaxAlong(item) >= position))
                        if (compatible.Count == 0 || candidate.Distance - compatible.Last().Distance >= minGap && candidate.Distance - compatible.Last().Distance > 1e-7) compatible.Add(candidate);
                    return compatible;
                }).OrderByDescending(items => items.Count).ThenByDescending(items => items.Count == 0 ? 0 : items.Min(MaxAlong) - items.Max(MinAlong)).First();
                if (unique.Count < 2) break;
                var subsets = new List<List<PendingParallel>> { unique };
                if (placement.IsDense && unique.Count > 2)
                    subsets.AddRange(unique.Zip(unique.Skip(1), (left, right) => new List<PendingParallel> { left, right }).OrderByDescending(pair => pair[1].Distance - pair[0].Distance).Take(4));
                List<PendingParallel> composed = null;
                foreach (var subset in subsets)
                {
                    var minAlong = subset.Max(MinAlong);
                    var maxAlong = subset.Min(MaxAlong);
                    var far = subset.Last();
                    var p = far.Anchor + direction * ((minAlong + maxAlong) / 2 - far.Anchor.DotProduct(direction));
                    var lines = placement.FindCandidates(p, normal, far.Target.Point, far.Support.Point, settings.PaperOffsetMm, minAlong, maxAlong).Take(placement.IsDense ? 16 : 6).ToList();
                    var refs = new[] { far.Support.Reference }.Concat(subset.Select(item => item.Target.Reference)).ToArray();
                    var expectedSegments = subset.Select((item, index) => index == 0 ? item.Distance : item.Distance - subset[index - 1].Distance).ToArray();
                    if (TryPositions(lines, line =>
                    {
                        var created = Create(view, line, refs, far.Distance, far.Rule.DimensionTypeName, analysis, out var issue, settings, runId, far.Rule.Anchor, far.Support.Support, placement: placement, expectedSegments: expectedSegments);
                        return (created, issue);
                    }, out var reason))
                    {
                        composed = subset;
                        if (!analysis) report.Created++;
                        break;
                    }
                    if (reason != null) report.Issues.Add(reason);
                }
                if (composed == null) break;
                foreach (var item in composed) remaining.Remove(item);
            }
            foreach (var item in remaining)
            {
                if (shouldCancel?.Invoke() == true) return;
                progress?.Invoke(view.Name + " — " + Loc.Get("Dimension_PreparingChains"));
                var lines = placement.FindCandidates(item.Anchor, item.Target.Normal, item.Target.Point, item.Support.Point, settings.PaperOffsetMm).Take(placement.IsDense ? 16 : 6).ToList();
                if (!TryPositions(lines, line =>
                {
                    var created = Create(view, line, new[] { item.Target.Reference, item.Support.Reference }, item.Distance, item.Rule.DimensionTypeName, analysis, out var issue, settings, runId, item.Rule.Anchor, item.Support.Support, placement: placement);
                    return (created, issue);
                }, out var reason)) { report.Excluded++; report.Issues.Add(reason); continue; }
                if (!analysis) report.Created++;
            }
        }
    }
    private static void CreateGridChains(ViewPlan view, SmartDimensionSettings settings, List<NativeDimensionReference> supports, bool analysis, SmartDimensionReport report, Guid runId, DimensionPlacement placement, Func<bool> shouldCancel, Action<string> progress)
    {
        var document = view.Document;
        var crop = new PlanCropGeometry(view);
        var grids = supports.Where(reference => reference.Support == DimensionSupport.Grid && GridIntersectsCrop(reference, crop)).OrderBy(reference => reference.Priority).ToList();
        var visited = new HashSet<NativeDimensionReference>();
        var signatures = new Dictionary<string, ElementId>(StringComparer.Ordinal);
        foreach (var dimension in DimensionsOfView(view))
        {
            try { var signature = Signature(dimension.References.Cast<Reference>()); if (!signatures.ContainsKey(signature)) signatures.Add(signature, dimension.Id); }
            catch { }
        }
        var cosine = Math.Cos(settings.AngularToleranceDegrees * Math.PI / 180);
        foreach (var first in grids)
        {
            if (shouldCancel?.Invoke() == true) return;
            progress?.Invoke(view.Name + " — " + Loc.Get("Dimension_PreparingChains"));
            if (!visited.Add(first)) continue;
            var parallel = grids.Where(item => item.IsParallel(first, cosine)).ToList();
            foreach (var item in parallel) visited.Add(item);
            var normal = first.Normal;
            var along = XYZ.BasisZ.CrossProduct(normal);
            var position = parallel.Max(item => item.Normal.DotProduct(normal) >= 0 ? item.MaxAlong : -item.MinAlong);
            if (view.CropBoxActive)
            {
                var box = view.CropBox;
                var corners = new[] { box.Min, box.Max, new XYZ(box.Min.X, box.Max.Y, box.Min.Z), new XYZ(box.Max.X, box.Min.Y, box.Min.Z) };
                var cropLimit = corners.Max(point => box.Transform.OfPoint(point).DotProduct(along));
                position = Math.Min(position, cropLimit - settings.PaperOffsetMm * 3 * view.Scale / 304.8);
            }
            var distinct = parallel.OrderBy(item => item.Priority).GroupBy(item => Math.Round(item.Point.DotProduct(normal) * 304.8)).Select(group => group.First()).OrderBy(item => item.Point.DotProduct(normal)).ToList();
            if (distinct.Count < 2) continue;
            CreateChain(distinct, settings.PaperOffsetMm);
            if (settings.GridOverallDimension && distinct.Count > 2) CreateChain(new List<NativeDimensionReference> { distinct.First(), distinct.Last() }, settings.PaperOffsetMm * 2);
            void CreateChain(List<NativeDimensionReference> items, double offset)
            {
                var refs = items.Select(item => item.Reference).ToArray();
                var signature = Signature(refs);
                if (signatures.ContainsKey(signature)) { report.Duplicates++; return; }
                var a = normal * items[0].Point.DotProduct(normal) + along * (position + offset / 304.8 * view.Scale);
                var b = normal * items.Last().Point.DotProduct(normal) + along * (position + offset / 304.8 * view.Scale);
                var z = view.GenLevel?.ProjectElevation ?? first.Point.Z;
                a = new XYZ(a.X, a.Y, z);
                b = new XYZ(b.X, b.Y, z);
                var expected = a.DistanceTo(b);
                if (expected <= document.Application.ShortCurveTolerance) return;
                report.Potential++;
                var line = Line.CreateBound(a, b);
                if (!placement.Accepts(line))
                {
                    line = Enumerable.Range(1, 20).SelectMany(step => new[] { -1.0, 1.0 }.Select(sign =>
                        Line.CreateBound(a + along * (step * sign * view.Scale / 304.8 * offset), b + along * (step * sign * view.Scale / 304.8 * offset))))
                        .FirstOrDefault(candidate => placement.Accepts(candidate));
                    if (line == null) { report.Issues.Add(Loc.Get("Dimension_NoClearance")); return; }
                }
                var expectedSegments = items.Skip(1).Select((item, index) => Math.Abs((item.Point - items[index].Point).DotProduct(normal))).ToArray();
                if (!Create(view, line, refs, expected, null, analysis, out var reason, settings, runId, DimensionAnchor.Center, DimensionSupport.Grid, placement: placement, expectedSegments: expectedSegments.Length > 1 ? expectedSegments : null)) { report.Issues.Add("Grid: " + reason); return; }
                signatures[signature] = ElementId.InvalidElementId;
                if (!analysis) report.Created++;
            }
        }
        string Signature(IEnumerable<Reference> references) => string.Join("|", references.Select(r => r.ConvertToStableRepresentation(document)).OrderBy(x => x, StringComparer.Ordinal));
    }
    private static bool GridIntersectsCrop(NativeDimensionReference reference, PlanCropGeometry crop)
    {
        var axis = XYZ.BasisZ.CrossProduct(reference.Normal);
        var start = reference.Point + axis * (reference.MinAlong - reference.Point.DotProduct(axis));
        var end = reference.Point + axis * (reference.MaxAlong - reference.Point.DotProduct(axis));
        return crop.ClipAxis(ref start, ref end);
    }
    private static bool MatchesFilter(Element element, DimensionCategoryRule rule)
    {
        if (!string.IsNullOrWhiteSpace(rule.ElementFilter) && (element.Name + " " + element.get_Parameter(BuiltInParameter.RBS_SYSTEM_NAME_PARAM)?.AsString()).IndexOf(rule.ElementFilter, StringComparison.OrdinalIgnoreCase) < 0) return false;
        if (string.IsNullOrWhiteSpace(rule.ParameterName)) return true;
        var parameter = element.LookupParameter(rule.ParameterName) ?? element.Document.GetElement(element.GetTypeId())?.LookupParameter(rule.ParameterName);
        var value = parameter?.AsString() ?? parameter?.AsValueString();
        return value != null && value.IndexOf(rule.ParameterValue ?? string.Empty, StringComparison.OrdinalIgnoreCase) >= 0;
    }
    private static DimensionTargetKind? Classify(Element element)
    {
        if (element is Pipe) return DimensionTargetKind.Pipe;
        if (element is Duct) return DimensionTargetKind.Duct;
        if (element is CableTray) return DimensionTargetKind.CableTray;
        if (element is Conduit) return DimensionTargetKind.Conduit;
        if (element.Category == null) return null;
        switch ((BuiltInCategory)(int)Ids.GetValue(element.Category.Id))
        {
            case BuiltInCategory.OST_MechanicalEquipment:
            case BuiltInCategory.OST_ElectricalEquipment:
            case BuiltInCategory.OST_PlumbingFixtures:
            case BuiltInCategory.OST_LightingFixtures: return DimensionTargetKind.Equipment;
            case BuiltInCategory.OST_DuctTerminal: return DimensionTargetKind.Terminal;
            case BuiltInCategory.OST_PipeAccessory:
            case BuiltInCategory.OST_DuctAccessory: return DimensionTargetKind.Accessory;
            case BuiltInCategory.OST_PipeFitting:
            case BuiltInCategory.OST_DuctFitting:
            case BuiltInCategory.OST_CableTrayFitting:
            case BuiltInCategory.OST_ConduitFitting: return DimensionTargetKind.Fitting;
            default: return null;
        }
    }

    private static List<NativeDimensionReference> CollectSupports(ViewPlan view, IReadOnlyList<DimensionSource> sources, WallAnchor wallAnchor, bool columnCenter, SmartDimensionReport report, Func<bool> shouldCancel, Action<string> progress)
    {
        var result = new List<NativeDimensionReference>();
        foreach (var source in sources)
        {
            if (shouldCancel?.Invoke() == true) break;
            progress?.Invoke(view.Name + " — " + (source.Link?.Name ?? Loc.Get("DimensionSource_Host")));
            var document = source.Document(view.Document);
            if (document == null) { report.Issues.Add(Loc.Get("Dimension_UnloadedLink") + ": " + source.Link?.Name); continue; }
            FilteredElementCollector Collector() => source.Link == null ? new FilteredElementCollector(document, view.Id) : new FilteredElementCollector(document);
            var count = 0;
            foreach (var wall in Collector().OfClass(typeof(Wall)).Cast<Wall>())
            {
                if (shouldCancel?.Invoke() == true) return result;
                if (++count % 25 == 0) progress?.Invoke(view.Name + " — " + Loc.Get("Dimension_PreparingSupports") + " " + count);
                try { result.AddRange(NativeDimensionReferences.Wall(wall, source, wallAnchor)); }
                catch (Exception ex) { report.Issues.Add($"Wall {Ids.GetValue(wall.Id)}: {ex.Message}"); }
            }
            var columns = new ElementMulticategoryFilter(new[] { BuiltInCategory.OST_Columns, BuiltInCategory.OST_StructuralColumns });
            foreach (var column in Collector().WherePasses(columns).WhereElementIsNotElementType())
                try { result.AddRange(columnCenter ? NativeDimensionReferences.Center(column, source).Select(reference => { reference.Support = DimensionSupport.Column; return reference; }) : NativeDimensionReferences.Sides(column, source, DimensionSupport.Column)); }
                catch (Exception ex) { report.Issues.Add($"Column {Ids.GetValue(column.Id)}: {ex.Message}"); }
            foreach (var grid in Collector().OfClass(typeof(Grid)).Cast<Grid>().Where(g => g.Curve is Line))
                try
                {
                    var reference = NativeDimensionReferences.FromLine(grid, (Line)grid.Curve, (source.Link != null ? grid.Curve.Reference ?? new Reference(grid) : new Reference(grid)), source, DimensionSupport.Grid);
                    if (reference != null) result.Add(reference);
                }
                catch (Exception ex) { report.Issues.Add($"Grid {Ids.GetValue(grid.Id)}: {ex.Message}"); }
        }
        return result;
    }

    private static string Pair(Document document, Reference a, Reference b)
    {
        try { return string.Join("|", new[] { a.ConvertToStableRepresentation(document), b.ConvertToStableRepresentation(document) }.OrderBy(x => x, StringComparer.Ordinal)); }
        catch { return null; }
    }

    private static bool HasRunMountingDimension(MepRun run, IEnumerable<Dimension> dimensions, double cosine)
    {
        var members = new HashSet<ElementId>(run.Members.Select(element => element.Id));
        if (!(run.Representative.Location is LocationCurve location) || !(location.Curve is Line axis)) return false;
        var horizontal = new XYZ(axis.Direction.X, axis.Direction.Y, 0);
        if (horizontal.GetLength() < 1e-7) return false;
        var normal = XYZ.BasisZ.CrossProduct(horizontal.Normalize());
        foreach (var dimension in dimensions)
        {
            try
            {
                if (!(dimension.Curve is Line line) || Math.Abs(line.Direction.DotProduct(normal)) < cosine) continue;
                var references = dimension.References.Cast<Reference>().ToList();
                if (!references.Any(reference => reference.LinkedElementId == ElementId.InvalidElementId && members.Contains(HostId(dimension.Document.GetElement(reference.ElementId))))) continue;
                if (references.Any(reference => IsMountingSupport(dimension.Document, reference))) return true;
            }
            catch { }
        }
        return false;
    }

    private static ElementId HostId(Element element) => element is InsulationLiningBase insulation ? insulation.HostElementId : element?.Id;

    private static bool IsMountingSupport(Document document, Reference reference)
    {
        var element = document.GetElement(reference.ElementId);
        if (reference.LinkedElementId != ElementId.InvalidElementId && element is RevitLinkInstance link)
            element = link.GetLinkDocument()?.GetElement(reference.LinkedElementId);
        if (element is Wall || element is Grid) return true;
        if (element?.Category == null) return false;
        var category = (BuiltInCategory)(int)Ids.GetValue(element.Category.Id);
        return category == BuiltInCategory.OST_Columns || category == BuiltInCategory.OST_StructuralColumns;
    }
    private static IEnumerable<ElementId> LocalReferences(Dimension dimension)
    {
        try { return dimension.References.Cast<Reference>().Where(reference => reference.LinkedElementId == ElementId.InvalidElementId).Select(reference => reference.ElementId).ToList(); }
        catch { return Array.Empty<ElementId>(); }
    }
    private static IEnumerable<Dimension> DimensionsOfView(ViewPlan view)
    {
        // A dimension belonging to the view can be cropped or hidden; it still provides a persistent duplicate key.
        var owned = new FilteredElementCollector(view.Document).OfClass(typeof(Dimension)).WherePasses(new ElementOwnerViewFilter(view.Id)).Cast<Dimension>();
        var visible = new FilteredElementCollector(view.Document, view.Id).OfClass(typeof(Dimension)).Cast<Dimension>();
        return owned.Concat(visible).GroupBy(dimension => dimension.Id).Select(group => group.First());
    }
    private static Dictionary<string, ElementId> ExistingPairs(ViewPlan view)
    {
        var result = new Dictionary<string, ElementId>(StringComparer.Ordinal);
        foreach (var dimension in DimensionsOfView(view))
        {
            if (dimension is SpotDimension) continue;
            try
            {
                var refs = dimension.References.Cast<Reference>().ToList();
                for (var i = 0; i < refs.Count; i++) for (var j = i + 1; j < refs.Count; j++)
                {
                    var key = Pair(view.Document, refs[i], refs[j]);
                    if (key != null && !result.ContainsKey(key)) result.Add(key, dimension.Id);
                }
            }
            catch (Exception ex) { Log.Warn("SmartDimension: " + ex.Message); }
        }
        return result;
    }

    private static bool Create(ViewPlan view, Line line, Reference[] references, double expected, string typeName, bool analysis, out string reason, SmartDimensionSettings settings, Guid runId, DimensionAnchor anchor, DimensionSupport support, ElementId replaceId = null, DimensionPlacement placement = null, bool reserveText = true, double[] expectedSegments = null)
    {
        var document = view.Document;
        using (var group = new TransactionGroup(document, "N Plugin Smart Dimension"))
        using (var tx = new Transaction(document, "N Plugin Smart Dimension"))
        {
            group.Start();
            tx.Start();
            try
            {
                var type = string.IsNullOrWhiteSpace(typeName) ? null : new FilteredElementCollector(document).OfClass(typeof(DimensionType)).Cast<DimensionType>().FirstOrDefault(t => t.Name == typeName && t.StyleType == DimensionStyleType.Linear);
                if (!string.IsNullOrWhiteSpace(typeName) && type == null) throw new InvalidOperationException(Loc.Get("Dimension_MissingType") + ": " + typeName);
                Dimension dimension;
                Reference[] creationReferences = null;
                var referenceSignature = replaceId != null ? references.Select(reference => reference.ConvertToStableRepresentation(document)).OrderBy(value => value, StringComparer.Ordinal).ToArray() : null;
                if (replaceId != null && settings.Mode == DimensionRunMode.UpdateOwned && document.GetElement(replaceId) is Dimension previous && previous.Curve is Line previousLine)
                {
                    dimension = previous;
                    if (type != null && dimension.GetTypeId() != type.Id) dimension.ChangeTypeId(type.Id);
                    var normal = XYZ.BasisZ.CrossProduct(line.Direction).Normalize();
                    var offset = (line.Origin - previousLine.Origin).DotProduct(normal);
                    if (Math.Abs(offset) > 1e-7) ElementTransformUtils.MoveElement(document, dimension.Id, normal * offset);
                }
                else
                {
                    var old = replaceId != null ? document.GetElement(replaceId) as Dimension : null;
                    dimension = old != null ? TryCopyNativeDimension(view, old, line, referenceSignature) : null;
                    if (dimension != null)
                    {
                        document.Delete(replaceId);
                        if (type != null && dimension.GetTypeId() != type.Id) dimension.ChangeTypeId(type.Id);
                    }
                    else
                    {
                        creationReferences = old == null ? references : DimensionOwnership.ReadCreationReferences(old) ?? references.Select(reference => NativeDimensionReferences.RecreateReference(document, reference)).ToArray();
                        var array = new ReferenceArray();
                        foreach (var reference in creationReferences) array.Append(reference);
                        if (replaceId != null) document.Delete(replaceId);
                        dimension = type == null ? document.Create.NewDimension(view, line, array) : document.Create.NewDimension(view, line, array, type);
                    }
                }
                document.Regenerate();
                if (referenceSignature != null && !dimension.References.Cast<Reference>().Select(reference => reference.ConvertToStableRepresentation(document)).OrderBy(value => value, StringComparer.Ordinal).SequenceEqual(referenceSignature))
                    throw new InvalidOperationException(Loc.Get("Dimension_ValueMismatch"));
                if (!(dimension?.Curve is Line actualLine) || Math.Abs(actualLine.Direction.DotProduct(line.Direction)) < 0.9999)
                    throw new InvalidOperationException(Loc.Get("Dimension_ValueMismatch"));
                var value = dimension?.Value ?? (dimension != null && dimension.Segments.Size > 0 ? dimension.Segments.Cast<DimensionSegment>().Sum(segment => segment.Value ?? 0) : double.NaN);
                if (dimension == null || double.IsNaN(value) || Math.Abs(value - expected) > 1.0 / 304.8)
                    throw new InvalidOperationException(Loc.Get("Dimension_ValueMismatch"));
                if (expectedSegments != null)
                {
                    var actualSegments = dimension.Segments.Cast<DimensionSegment>().Select(segment => segment.Value ?? double.NaN).ToArray();
                    bool Matches(double[] expectedOrder) => actualSegments.Length == expectedOrder.Length && actualSegments.Zip(expectedOrder, (actual, planned) => !double.IsNaN(actual) && Math.Abs(actual - planned) <= 1.0 / 304.8).All(match => match);
                    if (!Matches(expectedSegments) && !Matches(expectedSegments.Reverse().ToArray())) throw new InvalidOperationException(Loc.Get("Dimension_ValueMismatch"));
                }
                DimensionFootprint nativeBounds = null;
                if (placement != null)
                {
                    for (var attempt = 0; attempt < (placement.IsDense ? 2 : 1); attempt++)
                    {
                        if (!placement.TryArrangeText(dimension, out _)) continue;
                        document.Regenerate();
                        var footprint = placement.DimensionBoxes(dimension);
                        if (!placement.AcceptsNative(footprint)) continue;
                        nativeBounds = footprint;
                        break;
                    }
                    if (nativeBounds == null) throw new InvalidOperationException(Loc.Get("Dimension_NoClearance"));
                }
                DimensionOwnership.Write(dimension, runId, settings, anchor, support, creationReferences);
                var options = tx.GetFailureHandlingOptions();
                options.SetFailuresPreprocessor(new DimensionFailures());
                options.SetClearAfterRollback(true);
                tx.SetFailureHandlingOptions(options);
                var newId = dimension.Id;
                if (analysis)
                {
                    var rollback = tx.RollBack();
                    group.RollBack();
                    reason = rollback == TransactionStatus.RolledBack ? null : Loc.Get("PlanTag_TransactionFailed");
                    if (reason == null && reserveText) placement?.ReserveDimension(newId, nativeBounds, true);
                    return reason == null;
                }
                if (tx.Commit() != TransactionStatus.Committed)
                {
                    group.RollBack();
                    reason = Loc.Get("PlanTag_TransactionFailed");
                    return false;
                }
                if (document.GetElement(newId) == null || new FilteredElementCollector(document, view.Id).WherePasses(new ElementIdSetFilter(new[] { newId })).FirstElementId() != newId)
                {
                    group.RollBack();
                    reason = Loc.Get("Dimension_NotVisible");
                    return false;
                }
                reason = group.Assimilate() == TransactionStatus.Committed ? null : Loc.Get("PlanTag_TransactionFailed");
                if (reason == null && reserveText) placement?.ReserveDimension(newId, nativeBounds, false);
                return reason == null;
            }
            catch (Exception ex)
            {
                if (tx.GetStatus() == TransactionStatus.Started) tx.RollBack();
                if (group.GetStatus() == TransactionStatus.Started) group.RollBack();
                reason = ex.Message;
                return false;
            }
        }
    }

    private static Dimension TryCopyNativeDimension(ViewPlan view, Dimension previous, Line line, string[] expectedReferences)
    {
        var doc = view.Document;
        if (!(previous.Curve is Line previousLine)) return null;
        var normal = XYZ.BasisZ.CrossProduct(line.Direction).Normalize();
        var offset = normal * ((line.Origin - previousLine.Origin).DotProduct(normal));
        foreach (var viewCopy in new[] { false, true })
        {
            using (var attempt = new SubTransaction(doc))
            {
                attempt.Start();
                try
                {
                    var ids = viewCopy ? ElementTransformUtils.CopyElements(view, new[] { previous.Id }, view, Transform.CreateTranslation(offset), new CopyPasteOptions()) : ElementTransformUtils.CopyElement(doc, previous.Id, offset);
                    doc.Regenerate();
                    if (ids.Count == 1 && doc.GetElement(ids.Single()) is Dimension copy && copy.OwnerViewId == view.Id &&
                        copy.References.Cast<Reference>().Select(reference => reference.ConvertToStableRepresentation(doc)).OrderBy(value => value, StringComparer.Ordinal).SequenceEqual(expectedReferences))
                    {
                        if (attempt.Commit() == TransactionStatus.Committed) return copy;
                    }
                }
                catch (Exception ex) { Log.Warn("SmartDimension native copy: " + ex.Message); }
                if (attempt.GetStatus() == TransactionStatus.Started) attempt.RollBack();
            }
        }
        return null;
    }

    private static void Exclude(SmartDimensionReport report, Element element, string reason)
    {
        report.Excluded++;
        report.Issues.Add($"{Ids.GetValue(element.Id)}: {reason}");
    }

    private sealed class DimensionFailures : IFailuresPreprocessor
    {
        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor) => accessor.GetFailureMessages().Any(f => f.GetSeverity() >= FailureSeverity.Error)
            ? FailureProcessingResult.ProceedWithRollBack : FailureProcessingResult.Continue;
    }
}
