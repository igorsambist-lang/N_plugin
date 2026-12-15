using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using NPlugin.Core.Naming;
using NPlugin.Infrastructure;
using NPlugin.UI.ViewModels;

namespace NPlugin.Services;

public class SheetCopyService
{
    private readonly RevitActionRunner _runner;

    public SheetCopyService(RevitActionRunner runner)
    {
        _runner = runner;
    }

    public void Attach(SheetCopyViewModel vm)
    {
        _runner.Run(ui => Load(ui, vm));
        vm.CopyRequested += settings => _runner.Run(ui => Copy(ui, settings, vm));
    }

    private static void Load(UIApplication ui, SheetCopyViewModel vm)
    {
        var uidoc = ui.ActiveUIDocument;
        if (uidoc == null) return;
        var selected = new HashSet<long>(uidoc.Selection.GetElementIds().Select(Ids.GetValue));
        vm.SetSheets(new FilteredElementCollector(uidoc.Document).OfClass(typeof(ViewSheet)).Cast<ViewSheet>()
            .OrderBy(s => s.SheetNumber, StringComparer.OrdinalIgnoreCase)
            .Select(s => new SelectableViewItem
            {
                Id = Ids.GetValue(s.Id),
                Name = s.SheetNumber + " — " + s.Name,
                IsSelected = selected.Contains(Ids.GetValue(s.Id))
            }));
    }

    private static void Copy(UIApplication ui, SheetCopySettings settings, SheetCopyViewModel vm)
    {
        var doc = ui.ActiveUIDocument?.Document;
        if (doc == null) return;
        var createdSheets = new List<ElementId>();
        var errors = new List<string>();
        var viewNames = ViewUtils.GetViewNames(doc);

        EventHandler<DialogBoxShowingEventArgs> dialogGuard = (s, e) =>
        {
            if (e is TaskDialogShowingEventArgs taskDialog)
            {
                NPlugin.Core.Log.Warn("SheetCopy suppressed Revit dialog: " + taskDialog.Message);
                taskDialog.OverrideResult((int)TaskDialogResult.Cancel);
            }
            else
            {
                e.OverrideResult(0);
            }
        };

        ui.DialogBoxShowing += dialogGuard;
        try
        {
            using (var tx = new Transaction(doc, "N Plugin — копирование листов"))
            {
                tx.Start();
                foreach (var id in settings.SheetIds)
                {
                    var sheet = doc.GetElement(Ids.Of(id)) as ViewSheet;
                    if (sheet == null) continue;
                    for (var index = 1; index <= settings.Copies; index++)
                    {
                        using (var sub = new SubTransaction(doc))
                        {
                            sub.Start();
                            try
                            {
                                var newSheetId = CopySheet(doc, sheet, index, settings, viewNames);
                                if (sub.Commit() == TransactionStatus.Committed)
                                    createdSheets.Add(newSheetId);
                                else
                                    errors.Add(sheet.SheetNumber + ": подтранзакция копирования не зафиксирована.");
                            }
                            catch (Exception ex)
                            {
                                if (sub.HasStarted()) sub.RollBack();
                                errors.Add(sheet.SheetNumber + ": " + ex.Message);
                            }
                        }
                    }
                }

                var commitStatus = tx.Commit();
                if (commitStatus != TransactionStatus.Committed)
                {
                    errors.Add("Общая транзакция копирования листов отменена Revit (" + commitStatus + ").");
                    createdSheets.Clear();
                }
            }
        }
        finally
        {
            ui.DialogBoxShowing -= dialogGuard;
        }

        // Сверяем счётчик с реально существующими листами в модели после фиксации транзакции.
        var actualCreated = createdSheets.Count(sheetId => doc.GetElement(sheetId) is ViewSheet);
        if (createdSheets.Count > 0 && actualCreated == 0)
            errors.Add("Revit откатил создание листов при завершении операции.");

        vm.Status = $"Создано листов: {actualCreated}." + (errors.Count > 0 ? " " + string.Join("; ", errors.Take(4)) : "");
        Load(ui, vm);
    }

    private static ElementId CopySheet(Document doc, ViewSheet source, int index, SheetCopySettings settings, HashSet<string> viewNames)
    {
        var titleBlock = new FilteredElementCollector(doc, source.Id).OfCategory(BuiltInCategory.OST_TitleBlocks)
            .WhereElementIsNotElementType().FirstOrDefault()?.GetTypeId() ?? ElementId.InvalidElementId;
        if (titleBlock == ElementId.InvalidElementId)
            titleBlock = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_TitleBlocks)
                .WhereElementIsElementType().FirstElementId();
        var sheet = ViewSheet.Create(doc, titleBlock);
        CopyParameters(source, sheet);
        sheet.Name = Transform(source.Name, settings.NameFind, settings.NameReplacement, index, " - копия {n}");
        sheet.SheetNumber = Transform(source.SheetNumber, settings.NumberFind, settings.NumberReplacement, index, "-{n}");

        foreach (var viewportId in source.GetAllViewports())
        {
            var oldViewport = doc.GetElement(viewportId) as Viewport;
            var view = oldViewport == null ? null : doc.GetElement(oldViewport.ViewId) as View;
            if (view == null) continue;
            var isLegend = view.ViewType == ViewType.Legend;
            if (isLegend && !settings.CopyLegends) continue;
            if (!isLegend && !settings.CopyViews) continue;

            ElementId viewId;
            if (isLegend && !settings.DuplicateLegends)
            {
                viewId = view.Id;
            }
            else
            {
                var option = isLegend ? ViewDuplicateOption.Duplicate : ViewDuplicateOption.WithDetailing;
                if (!view.CanViewBeDuplicated(option))
                    option = ViewDuplicateOption.Duplicate;
                if (!view.CanViewBeDuplicated(option))
                    throw new InvalidOperationException($"Вид «{view.Name}» не поддерживает дублирование.");

                var copyId = view.Duplicate(option);
                var copy = copyId == null || copyId == ElementId.InvalidElementId ? null : doc.GetElement(copyId) as View;
                if (copy == null || copy.Id == view.Id)
                    throw new InvalidOperationException($"Не удалось создать копию вида «{view.Name}».");
                copy.Name = ViewUtils.UniqueViewName(viewNames, TextReplacer.NumberedCopy(view.Name, index));
                viewId = copy.Id;
            }

            if (!Viewport.CanAddViewToSheet(doc, sheet.Id, viewId))
                throw new InvalidOperationException($"Вид «{view.Name}» уже размещён на другом листе и не может быть добавлен повторно.");

            var viewport = Viewport.Create(doc, sheet.Id, viewId, oldViewport.GetBoxCenter());
            if (viewport == null)
                throw new InvalidOperationException($"Размещение вида «{view.Name}» на копии листа отменено.");
            try { viewport.Rotation = oldViewport.Rotation; } catch { }
            CopyParameters(oldViewport, viewport);
        }

        if (settings.CopySchedules)
        {
            var schedules = new FilteredElementCollector(doc).OfClass(typeof(ScheduleSheetInstance))
                .Cast<ScheduleSheetInstance>().Where(s => s.OwnerViewId == source.Id).ToList();
            foreach (var oldInstance in schedules)
            {
                var schedule = doc.GetElement(oldInstance.ScheduleId) as ViewSchedule;
                if (schedule == null) continue;

                var alreadyOnOtherSheet = new FilteredElementCollector(doc).OfClass(typeof(ScheduleSheetInstance))
                    .Cast<ScheduleSheetInstance>()
                    .Any(s => s.ScheduleId == schedule.Id && s.OwnerViewId != sheet.Id && s.Id != oldInstance.Id);

                ElementId scheduleId;
                if (!settings.DuplicateSchedules)
                {
                    if (alreadyOnOtherSheet && !CanPlaceScheduleOnMultipleSheets(schedule))
                        throw new InvalidOperationException(
                            $"Спецификация «{schedule.Name}» (ведомость листов/видов, ключевая или ревизионная) уже размещена на листе и не поддерживает повторное размещение. Включите «Дублировать спецификации».");
                    scheduleId = schedule.Id;
                }
                else
                {
                    if (!schedule.CanViewBeDuplicated(ViewDuplicateOption.Duplicate))
                        throw new InvalidOperationException(
                            $"Спецификация «{schedule.Name}» не поддерживает дублирование в Revit (ведомости листов/видов и ключевые спецификации дублируются только вручную).");

                    scheduleId = schedule.Duplicate(ViewDuplicateOption.Duplicate);
                    var copy = scheduleId == null || scheduleId == ElementId.InvalidElementId ? null : doc.GetElement(scheduleId) as ViewSchedule;
                    if (copy == null || copy.Id == schedule.Id)
                        throw new InvalidOperationException($"Не удалось создать копию спецификации «{schedule.Name}».");
                    copy.Name = ViewUtils.UniqueViewName(viewNames, TextReplacer.NumberedCopy(schedule.Name, index));
                }

                var instance = ScheduleSheetInstance.Create(doc, sheet.Id, scheduleId, oldInstance.Point);
                if (instance == null)
                    throw new InvalidOperationException($"Размещение спецификации «{schedule.Name}» на копии листа отменено.");
            }
        }

        if (settings.CopyText)
        {
            var notes = new FilteredElementCollector(doc, source.Id).OfClass(typeof(TextNote)).Select(n => n.Id).ToList();
            if (notes.Count > 0)
                ElementTransformUtils.CopyElements(source, notes, sheet, Autodesk.Revit.DB.Transform.CreateTranslation(XYZ.Zero), new CopyPasteOptions());
        }

        return sheet.Id;
    }

    private static bool CanPlaceScheduleOnMultipleSheets(ViewSchedule schedule)
    {
        if (schedule.IsTitleblockRevisionSchedule)
            return false;

        var definition = schedule.Definition;
        if (definition == null)
            return true;
        if (definition.IsKeySchedule)
            return false;

        // Ведомость листов не имеет категории модели; ведомость видов относится к OST_Views.
        if (definition.CategoryId == null || definition.CategoryId == ElementId.InvalidElementId)
            return false;
        if (Ids.GetValue(definition.CategoryId) == (long)BuiltInCategory.OST_Views)
            return false;

        return true;
    }

    private static string Transform(string source, string find, string replacement, int index, string defaultSuffix)
    {
        string result;
        if (string.IsNullOrEmpty(find))
            result = source + defaultSuffix.Replace("{n}", index.ToString());
        else
            result = TextReplacer.Replace(source, find, replacement);
        return result.Replace("{n}", index.ToString());
    }

    private static void CopyParameters(Element source, Element target)
    {
        foreach (Parameter sourceParameter in source.Parameters)
        {
            if (sourceParameter.IsReadOnly || !sourceParameter.HasValue) continue;
            try
            {
                var targetParameter = target.get_Parameter(sourceParameter.Definition);
                if (targetParameter == null || targetParameter.IsReadOnly) continue;
                switch (sourceParameter.StorageType)
                {
                    case StorageType.Double: targetParameter.Set(sourceParameter.AsDouble()); break;
                    case StorageType.Integer: targetParameter.Set(sourceParameter.AsInteger()); break;
                    case StorageType.String: targetParameter.Set(sourceParameter.AsString()); break;
                    case StorageType.ElementId: targetParameter.Set(sourceParameter.AsElementId()); break;
                }
            }
            catch { }
        }
    }
}
