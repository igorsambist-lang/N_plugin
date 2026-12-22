using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using NPlugin.Core;
using NPlugin.Infrastructure;
using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Services.Documentation;

public sealed class PlanTaggingResult
{
    public int Created { get; internal set; }
    public int AlreadyTagged { get; internal set; }
    public int Moved { get; internal set; }
    public int Failed { get; internal set; }
    public int OverlapPairs { get; internal set; }
    public List<string> Issues { get; } = new List<string>();
}

/// <summary>Runs within the caller's transaction. Only tags owned by this feature may be updated or removed.</summary>
public static class PlanTaggingEngine
{
    private static readonly Guid OwnershipId = new Guid("46764fcd-9114-4dfd-84ea-cf2a41be1e8a");
    private const string OwnerField = "Tool";
    private const string ToolName = "NPlugin.PlanTagging";

    private static Schema OwnershipSchema()
    {
        var existing = Schema.Lookup(OwnershipId);
        if (existing != null) return existing;
        var builder = new SchemaBuilder(OwnershipId);
        builder.SetSchemaName("NPluginPlanTaggingOwnership");
        builder.SetReadAccessLevel(AccessLevel.Public);
        builder.SetWriteAccessLevel(AccessLevel.Public);
        builder.AddSimpleField(OwnerField, typeof(string));
        return builder.Finish();
    }

    public static bool IsOwned(IndependentTag tag)
    {
        var schema = Schema.Lookup(OwnershipId);
        if (schema == null) return false;
        var entity = tag.GetEntity(schema);
        return entity.IsValid() && entity.Get<string>(schema.GetField(OwnerField)) == ToolName;
    }

    private static void MarkOwned(IndependentTag tag)
    {
        var schema = OwnershipSchema();
        var entity = new Entity(schema);
        entity.Set(schema.GetField(OwnerField), ToolName);
        tag.SetEntity(entity);
    }

    private static List<IndependentTag> Tags(View view) => new FilteredElementCollector(view.Document, view.Id)
        .OfClass(typeof(IndependentTag)).Cast<IndependentTag>().ToList();

    private static IEnumerable<ElementId> LocalTargets(IndependentTag tag)
    {
        try { return tag.GetTaggedReferences().Where(reference => reference.LinkedElementId == ElementId.InvalidElementId).Select(reference => reference.ElementId).ToList(); }
        catch { return Array.Empty<ElementId>(); }
    }

    public static PlanTaggingResult Apply(ViewPlan view, List<TagGroup> groups, PipeTaggingOptions options,
        PlanTaggingMode mode, bool createTags, bool solveCollisions, bool allowCrowded, Action<string> progress = null, Func<bool> shouldCancel = null, bool autoSelectValidTagType = true)
    {
        if (view.IsTemplate || (view.ViewType != ViewType.FloorPlan && view.ViewType != ViewType.CeilingPlan && view.ViewType != ViewType.EngineeringPlan))
            throw new ArgumentException("Unsupported plan type", nameof(view));
        var doc = view.Document;
        var result = new PlanTaggingResult();
        var crop = new PlanCropGeometry(view);
        var targetGroups = groups.SelectMany(g => g.Elements.Select(e => new { e.Id, Group = g })).GroupBy(item => item.Id)
            .ToDictionary(g => g.Key, g => g.First().Group);
        var existing = Tags(view);
        if (mode == PlanTaggingMode.SkipTaggedViews && existing.Any(tag => LocalTargets(tag).Any(targetGroups.ContainsKey)))
        {
            result.AlreadyTagged = existing.Count;
            return result;
        }
        var owned = existing.Where(tag => tag.OwnerViewId == view.Id && !tag.Pinned && tag.GroupId.Equals(ElementId.InvalidElementId) && IsOwned(tag)
            && LocalTargets(tag).Any(targetGroups.ContainsKey)).ToList();
        var fixedIds = new HashSet<ElementId>(existing.Select(tag => tag.Id)
            .Concat(new FilteredElementCollector(doc, view.Id).OfClass(typeof(SpotDimension)).ToElementIds()));
        var updates = new Dictionary<ElementId, (ElementId Type, XYZ Head)>();
        var replacements = new Dictionary<ElementId, ElementId>();
        var before = new HashSet<ElementId>(existing.Select(tag => tag.Id));
        if (mode == PlanTaggingMode.UpdateOwned)
        {
            foreach (var tag in owned)
            {
                var target = LocalTargets(tag).FirstOrDefault(targetGroups.ContainsKey);
                var group = targetGroups[target];
                var type = group.ResolveSymbol(group.SelectedTagTypeId);
                updates.Add(tag.Id, (tag.GetTypeId(), tag.TagHeadPosition));
                if (type != null && tag.GetTypeId() != type) tag.ChangeTypeId(type);
            }
        }
        else if (mode == PlanTaggingMode.RecreateOwned && createTags)
        {
            foreach (var tag in owned)
            {
                var targets = LocalTargets(tag).ToList();
                if (targets.Count != 1) continue;
                var target = doc.GetElement(targets[0]);
                var group = targetGroups[targets[0]];
                var anchor = target.GetVisibleLocationPoint(view);
                if (anchor == null) throw new InvalidOperationException(Loc.Get("PlanTag_NoPlacement"));
                var head = tag.TagHeadPosition;
                var hadLeader = tag.HasLeader;
                if (hadLeader)
                {
                    try { anchor = tag.GetLeaderEnd(tag.GetTaggedReferences().First()); }
                    catch { }
                }

                var replacement = target.PlaceTagType(view, group.ResolveSymbol(group.SelectedTagTypeId), anchor, hadLeader);
                if (replacement == null) throw new InvalidOperationException(Loc.Get("PlanTag_TransactionFailed"));
                replacement.TagHeadPosition = head;
                replacements.Add(replacement.Id, tag.Id);
            }
        }
        else if (createTags)
        {
            var placement = TagSolverEngine.TagAllElements(view, groups, options, solveCollisions, false, progress, shouldCancel);
            result.AlreadyTagged = placement.AlreadyTagged;
            result.Failed = placement.Failed;
        }
        doc.Regenerate();
        var newTags = Tags(view).Where(tag => !before.Contains(tag.Id) && tag.OwnerViewId == view.Id).ToList();
        var validTypes = new Dictionary<(string Group, ElementId Type), ElementId>();
        foreach (var tag in newTags.ToList())
        {
            var text = tag.TagText;
            if ((string.IsNullOrWhiteSpace(text) || text.Contains("?")) && autoSelectValidTagType && !replacements.ContainsKey(tag.Id))
            {
                var targets = LocalTargets(tag).ToList();
                if (targets.Count == 1 && targetGroups.TryGetValue(targets[0], out var group))
                {
                    var element = doc.GetElement(targets[0]);
                    var key = (group.Key, element.GetTypeId());
                    validTypes.TryGetValue(key, out var preferred);
                    var replacement = TryValidTagType(doc, tag, group, preferred, shouldCancel, progress);
                    if (replacement != null)
                    {
                        validTypes[key] = replacement.Id;
                        text = tag.TagText;
                        result.Issues.Add($"{view.Name}: {Ids.GetValue(element.Id)} — {Loc.Format("PlanTag_AlternativeType", replacement.FamilyName, replacement.Name)}");
                    }
                }
            }
            if (string.IsNullOrWhiteSpace(text) || text.Contains("?"))
            {
                result.Issues.Add($"{view.Name}: {string.Join(",", LocalTargets(tag).Select(Ids.GetValue))} — {Loc.Get("PlanTag_InvalidText")}");
                replacements.Remove(tag.Id);
                newTags.Remove(tag);
                doc.Delete(tag.Id);
                result.Failed++;
                continue;
            }
            MarkOwned(tag);
        }
        fixedIds.ExceptWith(updates.Keys);
        if (newTags.Count == 0 && updates.Count == 0) return result;
        var ignored = new HashSet<ElementId>(replacements.Values);
        var rejected = new HashSet<ElementId>();
        result.Moved = TagSolverEngine.SolveTagOverlaps(doc, view, progress, options.LayoutMode, fixedIds,
            pairs => result.OverlapPairs = pairs, crop.AcceptsAnnotation, rejected, allowCrowded, solveCollisions, ignored, shouldCancel);
        foreach (var tag in newTags)
        {
            if (rejected.Contains(tag.Id))
            {
                result.Issues.Add($"{view.Name}: {string.Join(",", LocalTargets(tag).Select(Ids.GetValue))} — {Loc.Get("PlanTag_NoPlacement")}");
                doc.Delete(tag.Id);
                result.Failed++;
            }
            else
            {
                if (replacements.TryGetValue(tag.Id, out var previous)) doc.Delete(previous);
                result.Created++;
            }
        }
        foreach (var id in rejected.Where(updates.ContainsKey))
        {
            var ownTag = doc.GetElement(id) as IndependentTag;
            var original = updates[id];
            if (ownTag != null)
            {
                if (ownTag.GetTypeId() != original.Type) ownTag.ChangeTypeId(original.Type);
                ownTag.TagHeadPosition = original.Head;
                fixedIds.Add(id);
            }
            result.Failed++;
            result.Issues.Add($"{view.Name}: {Ids.GetValue(id)} — {Loc.Get("PlanTag_NoPlacement")}");
        }
        doc.Regenerate();
        if (solveCollisions) TagSolverEngine.EnableLeaderLines(doc, view, progress, fixedIds, preserveHeadPosition: true, shouldCancel: shouldCancel);
        if (shouldCancel?.Invoke() == true) throw new OperationCanceledException();
        foreach (var issue in result.Issues) Log.Warn(issue);
        return result;
    }
    private static FamilySymbol TryValidTagType(Document doc, IndependentTag tag, TagGroup group, ElementId preferred,
        Func<bool> shouldCancel, Action<string> progress)
    {
        var current = tag.GetTypeId();
        var currentSymbol = doc.GetElement(current) as FamilySymbol;
        var candidates = group.TagSymbols.Where(symbol => symbol.Id != current)
            .OrderBy(symbol => preferred != null && symbol.Id == preferred ? 0 : 1)
            .ThenBy(symbol => currentSymbol != null && symbol.Family.Id == currentSymbol.Family.Id ? 0 : 1)
            .ThenBy(symbol => symbol.FamilyName.IndexOf("позици", StringComparison.OrdinalIgnoreCase) >= 0 || symbol.Name.IndexOf("позици", StringComparison.OrdinalIgnoreCase) >= 0 ? 0 : 1)
            .ThenBy(symbol => symbol.FamilyName, StringComparer.OrdinalIgnoreCase).ThenBy(symbol => symbol.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var symbol in candidates)
        {
            if (shouldCancel?.Invoke() == true) throw new OperationCanceledException();
            progress?.Invoke(Loc.Get("PlanTag_TryingType") + " " + symbol.FamilyName + " — " + symbol.Name);
            using (var attempt = new SubTransaction(doc))
            {
                attempt.Start();
                try
                {
                    tag.ChangeTypeId(symbol.Id);
                    doc.Regenerate();
                    if (!string.IsNullOrWhiteSpace(tag.TagText) && !tag.TagText.Contains("?") && attempt.Commit() == TransactionStatus.Committed)
                        return symbol;
                }
                catch (Exception ex) { Log.Warn("PlanTag alternative type " + ex.Message); }
                if (attempt.GetStatus() == TransactionStatus.Started) attempt.RollBack();
            }
        }
        return null;
    }
}
