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
                        var newSheetId = CopySheet(doc, source, index, number, settings, ViewUtils.GetViewNames(doc));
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
        vm.Status = $"Создано листов: {actualCreated}." + (errors.Count > 0 ? " " + string.Join("; ", errors.Take(4)) : "");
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

    private static ElementId CopySheet(Document doc, ViewSheet source, int index, string number, SheetCopySettings settings, HashSet<string> viewNames)
    {
        var titleBlock = new FilteredElementCollector(doc, source.Id).OfCategory(BuiltInCategory.OST_TitleBlocks)
            .WhereElementIsNotElementType().FirstOrDefault()?.GetTypeId() ?? ElementId.InvalidElementId;
        var sheet = ViewSheet.Create(doc, titleBlock);
        CopySheetParameters(source, sheet);
        sheet.Name = Transform(source.Name, settings.NameFind, settings.NameReplacement, index, " - копия {n}");
        sheet.SheetNumber = number;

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
            var viewportType = oldViewport.GetTypeId();
            if (viewport.GetTypeId() != viewportType && viewport.IsValidType(viewportType))
                viewport.ChangeTypeId(viewportType);
            viewport.Rotation = oldViewport.Rotation;
            viewport.LabelOffset = oldViewport.LabelOffset;
            viewport.LabelLineLength = oldViewport.LabelLineLength;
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

    private static void CopySheetParameters(ViewSheet source, ViewSheet target)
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
