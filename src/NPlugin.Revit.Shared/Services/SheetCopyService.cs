using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using NPlugin.Core.Naming;
using NPlugin.Infrastructure;
using NPlugin.UI.ViewModels;

namespace NPlugin.Services;

public class SheetCopyService
{
    private readonly RevitActionRunner _runner;
    private Document _loadedDocument;

    public SheetCopyService(RevitActionRunner runner)
    {
        _runner = runner;
    }

    public void Attach(SheetCopyViewModel vm)
    {
        _runner.Run(ui => { _loadedDocument = ui.ActiveUIDocument?.Document; Load(ui, vm); });
        vm.CopyRequested += settings => _runner.RunForDocument(_loadedDocument, ui => Copy(ui, settings, vm),
            () => vm.Status = NPlugin.Core.Localization.Loc.Get("Common_RefreshList"));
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
        var sheetNumbers = new HashSet<string>(new FilteredElementCollector(doc)
            .OfClass(typeof(ViewSheet)).Cast<ViewSheet>().Select(sheet => sheet.SheetNumber),
            StringComparer.OrdinalIgnoreCase);

        using (var group = new TransactionGroup(doc, "N Plugin — копирование листов"))
        {
            group.Start();
            foreach (var id in settings.SheetIds)
            {
                var source = doc.GetElement(Ids.Of(id)) as ViewSheet;
                if (source == null) continue;
                for (var index = 1; index <= settings.Copies; index++)
                {
                    var number = Transform(source.SheetNumber, settings.NumberFind, settings.NumberReplacement, index, "-{n}");
                    if (sheetNumbers.Contains(number))
                    {
                        errors.Add(source.SheetNumber + ": номер листа «" + number + "» уже используется.");
                        continue;
                    }

                    using var tx = new Transaction(doc, "N Plugin — копирование листа");
                    try
                    {
                        tx.Start();
                        var handling = tx.GetFailureHandlingOptions();
                        handling.SetFailuresPreprocessor(new SheetCopyFailures(source.SheetNumber, errors));
                        handling.SetClearAfterRollback(true);
                        handling.SetForcedModalHandling(true);
                        tx.SetFailureHandlingOptions(handling);
                        var newSheetId = CopySheet(doc, source, index, number, settings, ViewUtils.GetViewNames(doc), errors);
                        if (tx.Commit() == TransactionStatus.Committed)
                        {
                            sheetNumbers.Add(number);
                            createdSheets.Add(newSheetId);
                        }
                    }
                    catch (Exception ex)
                    {
                        if (tx.HasStarted()) tx.RollBack();
                        errors.Add(source.SheetNumber + ": " + ex.Message);
                    }
                }
            }
            if (group.Assimilate() != TransactionStatus.Committed)
                errors.Add("Не удалось завершить копирование листов.");
        }

        var actualCreated = createdSheets.Count(sheetId => doc.GetElement(sheetId) is ViewSheet);
        foreach (var error in errors) NPlugin.Core.Log.Warn("Копирование листов: " + error);
        vm.Status = $"Создано листов: {actualCreated}." + (errors.Count > 0 ? $" Замечаний: {errors.Count}. " + string.Join("; ", errors.Take(4)) + " Полный список в журнале плагина." : "");
        Load(ui, vm);
    }

    private sealed class SheetCopyFailures : IFailuresPreprocessor
    {
        private readonly string _sheetNumber;
        private readonly List<string> _errors;

        public SheetCopyFailures(string sheetNumber, List<string> errors)
        {
            _sheetNumber = sheetNumber;
            _errors = errors;
        }

        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            var failures = accessor.GetFailureMessages().Where(failure => failure.GetSeverity() >= FailureSeverity.Error).ToList();
            if (failures.Count == 0)
                return FailureProcessingResult.Continue;

            _errors.AddRange(failures.Select(failure => _sheetNumber + ": " + failure.GetDescriptionText()));
            return FailureProcessingResult.ProceedWithRollBack;
        }
    }

    private static ElementId CopySheet(Document doc, ViewSheet source, int index, string number, SheetCopySettings settings, HashSet<string> viewNames, List<string> errors)
    {
        var titleBlock = new FilteredElementCollector(doc, source.Id).OfCategory(BuiltInCategory.OST_TitleBlocks)
            .WhereElementIsNotElementType().FirstOrDefault()?.GetTypeId() ?? ElementId.InvalidElementId;
        var sheet = ViewSheet.Create(doc, titleBlock);
        CopySheetParameters(source, sheet, errors);
        sheet.Name = Transform(source.Name, settings.NameFind, settings.NameReplacement, index, " - копия {n}");
        sheet.SheetNumber = number;
        doc.Regenerate();

        foreach (var viewportId in source.GetAllViewports())
        {
            var oldViewport = doc.GetElement(viewportId) as Viewport;
            var view = oldViewport == null ? null : doc.GetElement(oldViewport.ViewId) as View;
            if (view == null) continue;
            var isLegend = view.ViewType == ViewType.Legend;
            if (isLegend && !settings.CopyLegends) continue;
            if (!isLegend && !settings.CopyViews) continue;

            try
            {
                CopyViewport(doc, sheet, oldViewport, view, index, viewNames, isLegend && !settings.DuplicateLegends);
            }
            catch (Exception ex)
            {
                var message = ex.Message;
                if (isLegend && settings.DuplicateLegends)
                {
                    try
                    {
                        CopyViewport(doc, sheet, oldViewport, view, index, viewNames, true);
                        errors.Add(source.SheetNumber + ": легенда «" + view.Name + "» размещена без дублирования; Revit отклонил отдельную копию.");
                        continue;
                    }
                    catch (Exception fallback) { message = fallback.Message; }
                }
                errors.Add(source.SheetNumber + ": вид «" + view.Name + "»: " + message);
            }
        }

        if (settings.CopySchedules)
        {
            var schedules = new FilteredElementCollector(doc).OfClass(typeof(ScheduleSheetInstance))
                .Cast<ScheduleSheetInstance>().Where(s => s.OwnerViewId == source.Id && !s.IsTitleblockRevisionSchedule).ToList();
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

    private static void CopyViewport(Document doc, ViewSheet sheet, Viewport original, View view, int index, HashSet<string> viewNames, bool reuse)
    {
        using var sub = new SubTransaction(doc);
        sub.Start();
        try
        {
            var viewId = view.Id;
            if (!reuse)
            {
                var option = view.ViewType == ViewType.Legend ? ViewDuplicateOption.Duplicate : ViewDuplicateOption.WithDetailing;
                if (!view.CanViewBeDuplicated(option)) option = ViewDuplicateOption.Duplicate;
                if (!view.CanViewBeDuplicated(option)) throw new InvalidOperationException("Режим дублирования недоступен.");
                var copyId = view.Duplicate(option);
                var copy = doc.GetElement(copyId) as View;
                if (copy == null || copy.Id == view.Id) throw new InvalidOperationException("Revit не создал копию вида.");
                copy.Name = ViewUtils.UniqueViewName(viewNames, TextReplacer.NumberedCopy(view.Name, index));
                viewId = copy.Id;
            }
            doc.Regenerate();
            if (!Viewport.CanAddViewToSheet(doc, sheet.Id, viewId)) throw new InvalidOperationException("Вид не допускает размещение на листе.");
            var viewport = Viewport.Create(doc, sheet.Id, viewId, original.GetBoxCenter());
            if (viewport == null) throw new InvalidOperationException("Revit не разместил вид на листе.");
            var viewportType = original.GetTypeId();
            if (viewport.GetTypeId() != viewportType && viewport.IsValidType(viewportType)) viewport.ChangeTypeId(viewportType);
            viewport.Rotation = original.Rotation;
            viewport.LabelOffset = original.LabelOffset;
            viewport.LabelLineLength = original.LabelLineLength;
            if (sub.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Размещение вида отменено.");
        }
        catch
        {
            if (sub.GetStatus() == TransactionStatus.Started) sub.RollBack();
            throw;
        }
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

    private static void CopySheetParameters(ViewSheet source, ViewSheet target, List<string> errors)
    {
        foreach (Parameter sourceParameter in source.Parameters)
        {
            if (sourceParameter.IsReadOnly || !sourceParameter.HasValue) continue;
            var parameterId = Ids.GetValue(sourceParameter.Id);
            // Assign each sheet identity once. Even a temporary duplicate can enqueue a Revit failure.
            if (parameterId == (long)BuiltInParameter.SHEET_NUMBER ||
                parameterId == (long)BuiltInParameter.SHEET_NAME ||
                parameterId == (long)BuiltInParameter.VIEW_NAME)
                continue;
            try
            {
                var targetParameter = target.get_Parameter(sourceParameter.Definition);
                if (targetParameter == null || targetParameter.IsReadOnly)
                {
                    errors.Add(source.SheetNumber + ": параметр «" + sourceParameter.Definition.Name + "» недоступен на копии.");
                    continue;
                }
                bool copied;
                switch (sourceParameter.StorageType)
                {
                    case StorageType.Double: copied = targetParameter.Set(sourceParameter.AsDouble()); break;
                    case StorageType.Integer: copied = targetParameter.Set(sourceParameter.AsInteger()); break;
                    case StorageType.String: copied = targetParameter.Set(sourceParameter.AsString()); break;
                    case StorageType.ElementId: copied = targetParameter.Set(sourceParameter.AsElementId()); break;
                    default: copied = false; break;
                }
                if (!copied) errors.Add(source.SheetNumber + ": не перенесён параметр «" + sourceParameter.Definition.Name + "».");
            }
            catch (Exception ex) { errors.Add(source.SheetNumber + ": параметр «" + sourceParameter.Definition.Name + "»: " + ex.Message); }
        }
    }
}
