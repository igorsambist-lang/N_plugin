using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using NPlugin.Core.Worksharing;
using NPlugin.Infrastructure;
using NPlugin.UI.ViewModels;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Services;

/// <summary>
/// Анализ и освобождение рабочих наборов (пользовательских, стандартов, семейств, видов)
/// и заимствованных элементов в модели без сохранения локальной копии.
/// Поддерживает локальные пути, сетевые папки, Revit Server и уже открытые документы.
/// </summary>
public class RelinquishService
{
    private readonly RevitActionRunner _runner;

    public RelinquishService(RevitActionRunner runner)
    {
        _runner = runner;
    }

    public void Attach(RelinquishViewModel vm)
    {
        vm.AnalyzeRequested += path => _runner.Run(ui => Analyze(ui, path, vm));
        vm.UseActiveRequested += () => _runner.Run(ui => FillActivePath(ui, vm));
        vm.ReleaseRequested += (path, owner, kind) => _runner.Run(ui => Release(ui, path, owner, kind, vm));
    }

    private static void FillActivePath(UIApplication ui, RelinquishViewModel vm)
    {
        var doc = ui.ActiveUIDocument?.Document;
        if (doc == null)
        {
            vm.Status = Loc.Get("Status_NoDocument");
            return;
        }

        var path = GetDocumentPath(doc);
        if (string.IsNullOrEmpty(path))
        {
            vm.Status = Loc.Get("Relinquish_UnsavedDocument");
            return;
        }

        vm.ModelPathText = path;
        vm.Status = Loc.Get("Relinquish_ActiveModelSet");
    }

    private static void Analyze(UIApplication ui, string userPath, RelinquishViewModel vm)
    {
        vm.Busy = true;
        vm.SetProgress(Loc.Get("Status_OpeningModel"), 0, indeterminate: true);
        PumpUi();

        Document doc = null;
        var openedHere = false;
        try
        {
            var currentUser = ui.Application.Username ?? "";
            vm.SetCurrentUser(currentUser);

            doc = OpenOrGetDocument(ui, userPath, out openedHere);
            if (!doc.IsWorkshared)
            {
                vm.FinishProgress(Loc.Get("Relinquish_NotWorkshared"));
                return;
            }

            var items = CollectOwnership(doc, vm);
            vm.SetAnalysis(items, currentUser, userPath);
            vm.FinishProgress(Loc.Format("Relinquish_AnalysisSummary", vm.Owners.Count, items.Count));
        }
        catch (Exception ex)
        {
            vm.FinishProgress(Loc.Get("Common_ErrorPrefix") + ex.Message);
            NPlugin.Core.Log.Error($"Relinquish analyze '{userPath}': {ex}");
        }
        finally
        {
            CloseIfNeeded(doc, openedHere);
            vm.Busy = false;
        }
    }

    private static void Release(UIApplication ui, string userPath, string targetOwner, WorksharingItemKind? kindFilter, RelinquishViewModel vm)
    {
        var currentUser = ui.Application.Username ?? "";
        vm.SetCurrentUser(currentUser);

        if (string.IsNullOrEmpty(targetOwner) ||
            !string.Equals(targetOwner, currentUser, StringComparison.OrdinalIgnoreCase))
        {
            vm.Status = Loc.Format("Relinquish_OtherUserHint", currentUser);
            return;
        }

        vm.Busy = true;
        vm.SetProgress(Loc.Get("Status_OpeningModel"), 0, indeterminate: true);
        PumpUi();

        Document doc = null;
        var openedHere = false;
        try
        {
            doc = OpenOrGetDocument(ui, userPath, out openedHere);
            if (!doc.IsWorkshared)
            {
                vm.FinishProgress(Loc.Get("Relinquish_NotWorkshared"));
                return;
            }

            var steps = BuildReleaseSteps(kindFilter);
            var releasedWorksets = 0;
            var releasedElements = 0;
            var transactOptions = new TransactWithCentralOptions();

            for (var i = 0; i < steps.Count; i++)
            {
                var step = steps[i];
                var percent = 10.0 + 85.0 * i / Math.Max(1, steps.Count);
                vm.SetProgress(Loc.Get(step.TitleKey), percent);
                PumpUi();

                var options = new RelinquishOptions(false)
                {
                    UserWorksets = step.Kind == WorksharingItemKind.UserWorkset,
                    StandardWorksets = step.Kind == WorksharingItemKind.StandardWorkset,
                    FamilyWorksets = step.Kind == WorksharingItemKind.FamilyWorkset,
                    ViewWorksets = step.Kind == WorksharingItemKind.ViewWorkset,
                    CheckedOutElements = step.Kind == WorksharingItemKind.BorrowedElement,
                };

                using (var relinquished = WorksharingUtils.RelinquishOwnership(doc, options, transactOptions))
                {
                    releasedWorksets += relinquished.GetRelinquishedWorksets()?.Count ?? 0;
                    releasedElements += relinquished.GetRelinquishedElements()?.Count ?? 0;
                }
            }

            vm.SetProgress(Loc.Get("Relinquish_Refreshing"), 97);
            PumpUi();

            var items = CollectOwnership(doc, vm, 97, 3);
            vm.SetAnalysis(items, currentUser, userPath);
            var summary = Loc.Format("Relinquish_ReleasedSummary", releasedWorksets, releasedElements);
            vm.FinishProgress(summary);
            NPlugin.Core.Log.Info($"Relinquish '{userPath}' ({currentUser}, filter={kindFilter}): worksets={releasedWorksets}, elements={releasedElements}");
        }
        catch (Exception ex)
        {
            vm.FinishProgress(Loc.Get("Common_ErrorPrefix") + ex.Message);
            NPlugin.Core.Log.Error($"Relinquish release '{userPath}': {ex}");
        }
        finally
        {
            CloseIfNeeded(doc, openedHere);
            vm.Busy = false;
        }
    }

    private static List<WorksharingItemInfo> CollectOwnership(Document doc, RelinquishViewModel vm, double startPercent = 5, double spanPercent = 90)
    {
        var items = new List<WorksharingItemInfo>();
        vm.SetProgress(Loc.Get("Relinquish_ReadingWorksets"), startPercent + spanPercent * 0.05);
        PumpUi();

        var worksetNames = new Dictionary<int, string>();
        foreach (Workset ws in new FilteredWorksetCollector(doc).ToWorksets())
        {
            worksetNames[ws.Id.IntegerValue] = ws.Name;
            if (!string.IsNullOrWhiteSpace(ws.Owner))
            {
                items.Add(new WorksharingItemInfo
                {
                    Kind = MapWorksetKind(ws.Kind),
                    WorksetName = ws.Name,
                    Owner = ws.Owner.Trim(),
                });
            }
        }

        var worksetTable = doc.GetWorksetTable();
        var types = new FilteredElementCollector(doc).WhereElementIsElementType();
        var instances = new FilteredElementCollector(doc).WhereElementIsNotElementType();
        var total = Math.Max(1, types.GetElementCount() + instances.GetElementCount());
        var processed = 0;

        ScanElements(doc, types, worksetTable, worksetNames, items, ref processed, total, vm, startPercent, spanPercent);
        ScanElements(doc, instances, worksetTable, worksetNames, items, ref processed, total, vm, startPercent, spanPercent);
        return items;
    }

    private static void ScanElements(
        Document doc,
        FilteredElementCollector collector,
        WorksetTable worksetTable,
        Dictionary<int, string> worksetNames,
        List<WorksharingItemInfo> items,
        ref int processed,
        int total,
        RelinquishViewModel vm,
        double startPercent,
        double spanPercent)
    {
        foreach (var elem in collector)
        {
            processed++;
            var status = WorksharingUtils.GetCheckoutStatus(doc, elem.Id, out var owner);
            if (status != CheckoutStatus.NotOwned && !string.IsNullOrWhiteSpace(owner))
            {
                var wsId = doc.GetWorksetId(elem.Id);
                if (!worksetNames.TryGetValue(wsId.IntegerValue, out var wsName))
                {
                    var ws = worksetTable.GetWorkset(wsId);
                    wsName = ws?.Name ?? "";
                    worksetNames[wsId.IntegerValue] = wsName;
                }

                items.Add(new WorksharingItemInfo
                {
                    Kind = WorksharingItemKind.BorrowedElement,
                    WorksetName = wsName,
                    ElementName = DescribeElement(elem),
                    Owner = owner.Trim(),
                });
            }

            if (processed % 250 == 0 || processed == total)
            {
                var percent = startPercent + spanPercent * (0.10 + 0.90 * processed / (double)total);
                vm.SetProgress(Loc.Format("Relinquish_AnalyzingElements", processed, total), percent);
                PumpUi();
            }
        }
    }

    private static Document OpenOrGetDocument(UIApplication ui, string userPath, out bool openedHere)
    {
        if (string.IsNullOrWhiteSpace(userPath))
            throw new ArgumentException(Loc.Get("Relinquish_EnterPath"));

        var existing = FindOpenDocument(ui, userPath);
        if (existing != null)
        {
            openedHere = false;
            return existing;
        }

        var modelPath = ModelPathUtils.ConvertUserVisiblePathToModelPath(userPath.Trim());
        var openOptions = new OpenOptions
        {
            Audit = false,
            AllowOpeningLocalByWrongUser = true,
        };
        openOptions.SetOpenWorksetsConfiguration(new WorksetConfiguration(WorksetConfigurationOption.OpenAllWorksets));

        openedHere = true;
        return ui.Application.OpenDocumentFile(modelPath, openOptions);
    }

    private static Document FindOpenDocument(UIApplication ui, string userPath)
    {
        var target = NormalizePath(userPath);
        foreach (Document doc in ui.Application.Documents)
        {
            if (doc.IsLinked)
                continue;

            var docPath = GetDocumentPath(doc);
            if (!string.IsNullOrEmpty(docPath) &&
                string.Equals(NormalizePath(docPath), target, StringComparison.OrdinalIgnoreCase))
                return doc;
        }

        return null;
    }

    private static string GetDocumentPath(Document doc)
    {
        try
        {
            if (doc.IsWorkshared)
            {
                var central = doc.GetWorksharingCentralModelPath();
                if (central != null)
                    return ModelPathUtils.ConvertModelPathToUserVisiblePath(central);
            }
        }
        catch
        {
            // fallback на PathName
        }

        return doc.PathName ?? "";
    }

    private static string NormalizePath(string path)
    {
        var p = (path ?? "").Trim().Replace('/', '\\');
        while (p.Length > 3 && p.EndsWith("\\", StringComparison.Ordinal))
            p = p.Substring(0, p.Length - 1);
        return p;
    }

    private static void CloseIfNeeded(Document doc, bool openedHere)
    {
        if (!openedHere || doc == null)
            return;

        try { doc.Close(false); }
        catch (Exception ex) { NPlugin.Core.Log.Warn("Relinquish close doc: " + ex.Message); }
    }

    private static WorksharingItemKind MapWorksetKind(WorksetKind kind)
    {
        switch (kind)
        {
            case WorksetKind.UserWorkset: return WorksharingItemKind.UserWorkset;
            case WorksetKind.StandardWorkset: return WorksharingItemKind.StandardWorkset;
            case WorksetKind.FamilyWorkset: return WorksharingItemKind.FamilyWorkset;
            case WorksetKind.ViewWorkset: return WorksharingItemKind.ViewWorkset;
            default: return WorksharingItemKind.OtherWorkset;
        }
    }

    private static string DescribeElement(Element elem)
    {
        if (elem is ElementType elementType)
        {
            var family = string.IsNullOrEmpty(elementType.FamilyName) ? elementType.Name : elementType.FamilyName;
            return Loc.Format("Relinquish_ItemType", family);
        }

        if (elem is View view)
            return Loc.Format("Relinquish_ItemView", view.Name);

        if (elem is FamilyInstance instance)
            return Loc.Format("Relinquish_ItemFamily", instance.Symbol?.FamilyName ?? instance.Name);

        var category = elem.Category?.Name;
        return string.IsNullOrEmpty(category) ? elem.Name : $"{category}: {elem.Name}";
    }

    private static List<(WorksharingItemKind Kind, string TitleKey)> BuildReleaseSteps(WorksharingItemKind? filter)
    {
        var all = new List<(WorksharingItemKind, string)>
        {
            (WorksharingItemKind.UserWorkset, "Relinquish_StepUser"),
            (WorksharingItemKind.StandardWorkset, "Relinquish_StepStandard"),
            (WorksharingItemKind.FamilyWorkset, "Relinquish_StepFamily"),
            (WorksharingItemKind.ViewWorkset, "Relinquish_StepView"),
            (WorksharingItemKind.BorrowedElement, "Relinquish_StepElements"),
        };

        return filter.HasValue ? all.Where(s => s.Item1 == filter.Value).ToList() : all;
    }

    private static void PumpUi()
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        dispatcher?.Invoke(() => { }, DispatcherPriority.Render);
    }
}
