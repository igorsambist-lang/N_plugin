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

    private static IEnumerable<ElementId> LocalTargets(IndependentTag tag) => tag.GetTaggedReferences()
        .Where(reference => reference.LinkedElementId == ElementId.InvalidElementId).Select(reference => reference.ElementId);

    public static PlanTaggingResult Apply(ViewPlan view, List<TagGroup> groups, PipeTaggingOptions options,
        PlanTaggingMode mode, bool createTags, bool solveCollisions, bool allowCrowded, Action<string> progress = null)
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
        var updates = new HashSet<ElementId>();
        var before = new HashSet<ElementId>(existing.Select(tag => tag.Id));
        if (mode == PlanTaggingMode.UpdateOwned)
        {
            foreach (var tag in owned)
            {
                var target = LocalTargets(tag).FirstOrDefault(targetGroups.ContainsKey);
                var group = targetGroups[target];
                var type = group.ResolveSymbol(group.SelectedTagTypeId);
                if (type != null && tag.GetTypeId() != type) tag.ChangeTypeId(type);
                updates.Add(tag.Id);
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
                doc.Delete(tag.Id);
                var replacement = target.PlaceTagType(view, group.ResolveSymbol(group.SelectedTagTypeId), anchor, hadLeader);
                if (replacement == null) throw new InvalidOperationException(Loc.Get("PlanTag_TransactionFailed"));
                replacement.TagHeadPosition = head;
            }
        }
        else if (createTags)
        {
            var placement = TagSolverEngine.TagAllElements(view, groups, options, solveCollisions, false, progress);
            result.AlreadyTagged = placement.AlreadyTagged;
            result.Failed = placement.Failed;
        }
        doc.Regenerate();
        var newTags = Tags(view).Where(tag => !before.Contains(tag.Id) && tag.OwnerViewId == view.Id).ToList();
        foreach (var tag in newTags) MarkOwned(tag);
        fixedIds.ExceptWith(updates);
        var rejected = new HashSet<ElementId>();
        // Even with leaders disabled, verify that all new labels remain readable and within annotation crop.
        result.Moved = TagSolverEngine.SolveTagOverlaps(doc, view, progress, options.LayoutMode, fixedIds,
            pairs => result.OverlapPairs = pairs, crop.AcceptsAnnotation, rejected, allowCrowded, solveCollisions);
        if (solveCollisions) TagSolverEngine.EnableLeaderLines(doc, view, progress, new HashSet<ElementId>(fixedIds.Concat(rejected)));
        foreach (var tag in newTags)
        {
            if (rejected.Contains(tag.Id))
            {
                result.Issues.Add($"{view.Name}: {string.Join(",", LocalTargets(tag).Select(Ids.GetValue))} — {Loc.Get("PlanTag_NoPlacement")}");
                doc.Delete(tag.Id);
                result.Failed++;
            }
            else result.Created++;
        }
        foreach (var id in rejected.Where(updates.Contains))
            result.Issues.Add($"{view.Name}: tag {Ids.GetValue(id)} — {Loc.Get("PlanTag_NoPlacement")}");
        // If a recreated tag cannot be recovered, preserve the complete previous view state.
        if ((mode == PlanTaggingMode.RecreateOwned && result.Failed > 0 && owned.Count > 0) || rejected.Any(updates.Contains))
            throw new InvalidOperationException(string.Join(Environment.NewLine, result.Issues.DefaultIfEmpty(Loc.Get("PlanTag_TransactionFailed"))));
        foreach (var issue in result.Issues) Log.Warn(issue);
        return result;
    }
}
