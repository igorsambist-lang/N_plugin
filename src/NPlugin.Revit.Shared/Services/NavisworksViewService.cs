using System;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using NPlugin.Infrastructure;
using NPlugin.UI.ViewModels;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Services;

public class NavisworksViewService
{
    private const string DefaultTemplateName = "N Plugin — Navisworks";
    private readonly RevitActionRunner _runner;

    public NavisworksViewService(RevitActionRunner runner)
    {
        _runner = runner;
    }

    public void Attach(NavisworksViewModel vm)
    {
        vm.RefreshRequested += () => _runner.Run(ui => LoadViews(ui.ActiveUIDocument?.Document, vm));
        vm.CreateRequested += settings => _runner.Run(ui => Create(ui.ActiveUIDocument?.Document, settings, vm));
        vm.SaveTemplateRequested += settings => _runner.Run(ui => SaveTemplate(ui.ActiveUIDocument?.Document, settings, vm));
        vm.ManageTemplatesRequested += () => _runner.Run(ui =>
        {
            var command = RevitCommandId.LookupPostableCommandId(PostableCommand.ManageViewTemplates);
            if (ui.CanPostCommand(command))
            {
                var doc = ui.ActiveUIDocument?.Document;
                EventHandler<Autodesk.Revit.UI.Events.IdlingEventArgs> refresh = null;
                refresh = (sender, args) =>
                {
                    var application = (UIApplication)sender;
                    application.Idling -= refresh;
                    if (application.ActiveUIDocument?.Document?.Equals(doc) == true) LoadViews(doc, vm);
                };
                ui.PostCommand(command);
                ui.Idling += refresh;
            }
            else vm.Status = Loc.Get("Common_RefreshList");
        });
        vm.RefreshCommand.Execute(null);
    }

    private static void LoadViews(Document doc, NavisworksViewModel vm)
    {
        if (doc == null)
        {
            vm.Status = Loc.Get("Status_NoDocument");
            return;
        }

        vm.Busy = true;
        try
        {
            var templates = new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>()
                .Where(view => view.IsTemplate).ToList();
            var defaultTemplate = templates.FirstOrDefault(view => view.Name == DefaultTemplateName);
            if (defaultTemplate == null)
            {
                using var tx = new Transaction(doc, Loc.Get("Tx_NavisworksView"));
                tx.Start();
                var temporary = CreateView(doc, 0);
                temporary.ViewTemplateId = ElementId.InvalidElementId;
                temporary.IsSectionBoxActive = false;
                temporary.DetailLevel = ViewDetailLevel.Fine;
                temporary.AreModelCategoriesHidden = false;
                temporary.AreAnalyticalModelCategoriesHidden = true;
                HideCategories(temporary, true, true);
                SetLinksHidden(temporary, true);
                defaultTemplate = (View3D)temporary.CreateViewTemplate();
                defaultTemplate.Name = ViewUtils.UniqueViewName(ViewUtils.GetViewNames(doc), DefaultTemplateName);
                doc.Delete(temporary.Id);
                if (tx.Commit() != TransactionStatus.Committed) throw new InvalidOperationException(Loc.Get("Common_ErrorPrefix") + DefaultTemplateName);
                templates.Add(defaultTemplate);
            }
            vm.SetViews(templates.OrderBy(view => view.Name == DefaultTemplateName ? 0 : 1).ThenBy(view => view.Name, StringComparer.OrdinalIgnoreCase)
                .Select(view => DescribeTemplate(view)), Ids.GetValue(defaultTemplate.Id));
        }
        catch (Exception ex) { vm.Status = Loc.Get("Common_ErrorPrefix") + ex.Message; }
        finally { vm.Busy = false; }
    }

    private static ViewItem DescribeTemplate(View3D view)
    {
        return new ViewItem
        {
            Id = Ids.GetValue(view.Id), Name = view.Name,
            HideAnnotations = view.AreAnnotationCategoriesHidden,
            HideImports = view.AreImportCategoriesHidden,
            HideLinks = view.CanCategoryBeHidden(Ids.Of((long)BuiltInCategory.OST_RvtLinks)) ? view.GetCategoryHidden(Ids.Of((long)BuiltInCategory.OST_RvtLinks)) : (bool?)null,
            FineDetail = view.DetailLevel == ViewDetailLevel.Fine
        };
    }
    private static void SaveTemplate(Document doc, NavisworksSettings settings, NavisworksViewModel vm)
    {
        if (doc?.GetElement(Ids.Of(settings.SourceViewId)) is not View3D template || !template.IsTemplate)
        { vm.Status = Loc.Get("Common_RefreshList"); return; }
        vm.Busy = true;
        try
        {
            using var tx = new Transaction(doc, Loc.Get("Tx_NavisworksView"));
            tx.Start();
            ApplyOptions(template, settings);
            if (tx.Commit() != TransactionStatus.Committed) throw new InvalidOperationException(Loc.Get("Common_ErrorPrefix") + template.Name);
            vm.Status = Loc.Format("Navis_TemplateSaved", template.Name);
        }
        catch (Exception ex) { vm.Status = Loc.Get("Common_ErrorPrefix") + ex.Message; }
        finally { vm.Busy = false; }
    }

    private static void ApplyOptions(View3D view, NavisworksSettings settings)
    {
        if (settings.FineDetail) view.DetailLevel = ViewDetailLevel.Fine;
        else if (view.DetailLevel == ViewDetailLevel.Fine) view.DetailLevel = ViewDetailLevel.Medium;
        HideCategories(view, settings.HideAnnotations, settings.HideImports);
        SetLinksHidden(view, settings.HideLinks);
    }
    private static void Create(Document doc, NavisworksSettings settings, NavisworksViewModel vm)
    {
        if (doc == null)
        {
            vm.Status = Loc.Get("Status_NoDocument");
            return;
        }

        vm.Busy = true;
        View3D created;
        try
        {
            var existingNames = ViewUtils.GetViewNames(doc);
            var existing = settings.UpdateExisting ? new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>()
                .FirstOrDefault(v => !v.IsTemplate && !v.IsPerspective && string.Equals(v.Name, settings.NewName, StringComparison.OrdinalIgnoreCase)) : null;
            var viewName = existing?.Name ?? ViewUtils.UniqueViewName(existingNames, settings.NewName);

            using (var tx = new Transaction(doc, Loc.Get("Tx_NavisworksView")))
            {
                tx.Start();

                var view = existing ?? CreateView(doc, settings.SourceViewId);
                view.Name = viewName;
                var template = doc.GetElement(Ids.Of(settings.SourceViewId)) as View3D;
                if (existing != null)
                {
                    view.ViewTemplateId = ElementId.InvalidElementId;
                    if (template?.IsTemplate == true) view.ApplyViewTemplateParameters(template);
                }
                ApplyOptions(view, settings);
                if (settings.AttachTemplate && template?.IsTemplate == true) view.ViewTemplateId = template.Id;
                if (tx.Commit() != TransactionStatus.Committed) throw new InvalidOperationException(Loc.Get("PlanTag_TransactionFailed"));
                created = view;
            }

            if (settings.ExportNwc)
            {
                vm.Status = Loc.Get("Export_NwcInProgress");
                var options = new NavisworksExportOptions
                {
                    ExportScope = NavisworksExportScope.View,
                    ViewId = created.Id,
                    Coordinates = NavisworksCoordinates.Shared
                };
                var path = NPlugin.Core.Export.ExportFilePublisher.Publish(System.IO.Path.Combine(settings.NwcFolder, created.Name), staged =>
                {
                    doc.Export(System.IO.Path.GetDirectoryName(staged), System.IO.Path.GetFileName(staged), options);
                    return staged + ".nwc";
                });
                vm.Status = Loc.Format("Navis_ViewCreatedAndNwc", created.Name) + " — " + path;
                return;
            }

            vm.Status = settings.ExportNwc
                ? Loc.Format("Navis_ViewCreatedAndNwc", created.Name)
                : Loc.Format("Navis_ViewCreated", created.Name);
        }
        catch (Exception ex)
        {
            vm.Status = Loc.Get("Common_ErrorPrefix") + ex.Message;
        }
        finally
        {
            vm.Busy = false;
        }
    }

    private static View3D CreateView(Document doc, long sourceViewId)
    {
        var source = doc.GetElement(Ids.Of(sourceViewId)) as View3D;
        if (source != null && !source.IsTemplate)
        {
            var duplicateId = source.Duplicate(ViewDuplicateOption.Duplicate);
            return (View3D)doc.GetElement(duplicateId);
        }

        var familyType = ViewUtils.Get3dViewFamilyType(doc);
        if (familyType == null)
            throw new InvalidOperationException(Loc.Get("Systems3d_No3dViewType"));
        var view = View3D.CreateIsometric(doc, familyType.Id);
        view.ViewTemplateId = ElementId.InvalidElementId;
        view.IsSectionBoxActive = false;
        if (source != null && source.IsTemplate) view.ApplyViewTemplateParameters(source);
        return view;
    }

    private static void SetLinksHidden(View3D view, bool hidden)
    {
        var category = Ids.Of((long)BuiltInCategory.OST_RvtLinks);
        if (view.CanCategoryBeHidden(category)) { view.SetCategoryHidden(category, hidden); return; }
        if (view.IsTemplate) return;
        var links = new FilteredElementCollector(view.Document).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>()
            .Where(link => link.CanBeHidden(view) && link.IsHidden(view) != hidden).Select(link => link.Id).ToList();
        if (links.Count == 0) return;
        if (hidden) view.HideElements(links); else view.UnhideElements(links);
    }

    private static void HideCategories(View3D view, bool hideAnnotations, bool hideImports)
    {
        view.AreAnnotationCategoriesHidden = hideAnnotations;
        view.AreImportCategoriesHidden = hideImports;
        var cameras = Ids.Of((long)BuiltInCategory.OST_Cameras);
        if (view.CanCategoryBeHidden(cameras)) view.SetCategoryHidden(cameras, true);
    }
}