using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using NPlugin.Core.Naming;
using NPlugin.Infrastructure;
using NPlugin.UI.ViewModels;

namespace NPlugin.Services;

public class ViewCopyService
{
    private readonly RevitActionRunner _runner;
    private Document _loadedDocument;

    public ViewCopyService(RevitActionRunner runner)
    {
        _runner = runner;
    }

    public void Attach(ViewCopyViewModel vm)
    {
        _runner.Run(ui => { _loadedDocument = ui.ActiveUIDocument?.Document; Load(ui, vm); });
        vm.CopyRequested += settings => _runner.RunForDocument(_loadedDocument, ui => Copy(ui, settings, vm),
            () => vm.Status = NPlugin.Core.Localization.Loc.Get("Common_RefreshList"));
    }

    private static void Load(UIApplication ui, ViewCopyViewModel vm)
    {
        var uidoc = ui.ActiveUIDocument;
        if (uidoc == null)
            return;
        var selected = new HashSet<long>(uidoc.Selection.GetElementIds().Select(Ids.GetValue));
        var views = new FilteredElementCollector(uidoc.Document).OfClass(typeof(View)).Cast<View>()
            .Where(CanDuplicate)
            .OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase)
            .Select(v => new SelectableViewItem { Id = Ids.GetValue(v.Id), Name = v.Name, IsSelected = selected.Contains(Ids.GetValue(v.Id)) });
        vm.SetViews(views);
    }

    private static void Copy(UIApplication ui, ViewCopySettings settings, ViewCopyViewModel vm)
    {
        var doc = ui.ActiveUIDocument?.Document;
        if (doc == null)
            return;
        var created = 0;
        var errors = new List<string>();
        var existingNames = ViewUtils.GetViewNames(doc);
        using (var tx = new Transaction(doc, "N Plugin — копировать виды"))
        {
            tx.Start();
            foreach (var id in settings.ViewIds)
            {
                var view = doc.GetElement(Ids.Of(id)) as View;
                if (view == null)
                {
                    errors.Add("Вид не найден: " + id);
                    continue;
                }
                for (var i = 1; i <= settings.Copies; i++)
                {
                    using (var sub = new SubTransaction(doc))
                    {
                        sub.Start();
                        try
                        {
                            var option = settings.Mode == "WithDetailing" ? ViewDuplicateOption.WithDetailing
                                : settings.Mode == "Dependent" ? ViewDuplicateOption.AsDependent
                                : ViewDuplicateOption.Duplicate;
                            if (!view.CanViewBeDuplicated(option))
                                throw new InvalidOperationException("Выбранный режим копирования недоступен для этого вида.");
                            var copy = doc.GetElement(view.Duplicate(option)) as View;
                            if (copy == null)
                                throw new InvalidOperationException("Revit не создал копию вида.");
                            copy.Name = ViewUtils.UniqueViewName(existingNames, TextReplacer.NumberedCopy(view.Name, i));
                            if (sub.Commit() != TransactionStatus.Committed)
                                throw new InvalidOperationException("Revit отменил копирование вида.");
                            created++;
                        }
                        catch (Exception ex)
                        {
                            if (sub.HasStarted()) sub.RollBack();
                            errors.Add(view.Name + ": " + ex.Message);
                        }
                    }
                }
            }
            if (tx.Commit() != TransactionStatus.Committed)
            {
                created = 0;
                errors.Add("Revit отменил транзакцию копирования видов.");
            }
        }
        foreach (var error in errors) NPlugin.Core.Log.Warn("Копирование видов: " + error);
        vm.Status = $"Создано видов: {created}." + (errors.Count > 0 ? " Ошибки: " + string.Join("; ", errors.Take(5)) : "");
        Load(ui, vm);
    }

    private static bool CanDuplicate(View view) =>
        !(view is ViewSheet) && !(view is ViewSchedule) && view.ViewType != ViewType.ProjectBrowser
        && view.ViewType != ViewType.SystemBrowser && view.ViewType != ViewType.Undefined;
}
