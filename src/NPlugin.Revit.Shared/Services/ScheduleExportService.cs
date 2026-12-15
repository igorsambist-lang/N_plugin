using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using ClosedXML.Excel;
using NPlugin.Core;
using NPlugin.Infrastructure;
using NPlugin.UI.ViewModels;

namespace NPlugin.Services;

public class ScheduleExportService
{
    private readonly RevitActionRunner _runner;

    public ScheduleExportService(RevitActionRunner runner)
    {
        _runner = runner;
    }

    public void Attach(ScheduleExportViewModel vm)
    {
        _runner.Run(ui => Load(ui, vm));
        vm.ExportRequested += settings => _runner.Run(ui => Export(ui, settings, vm));
    }

    private static void Load(UIApplication ui, ScheduleExportViewModel vm)
    {
        var doc = ui.ActiveUIDocument?.Document;
        if (doc == null) return;
        vm.SetSchedules(new FilteredElementCollector(doc).OfClass(typeof(ViewSchedule)).Cast<ViewSchedule>()
            .Where(s => !s.IsTemplate)
            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .Select(s => new SelectableViewItem { Id = Ids.GetValue(s.Id), Name = s.Name, IsSelected = false }));
        if (string.IsNullOrWhiteSpace(vm.OutputPath))
            vm.OutputPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "NPlugin_Tables.xlsx");
    }

    private static void Export(UIApplication ui, ScheduleExportSettings settings, ScheduleExportViewModel vm)
    {
        var doc = ui.ActiveUIDocument?.Document;
        if (doc == null) return;
        try
        {
            var schedules = settings.ScheduleIds.Select(id => doc.GetElement(Ids.Of(id)) as ViewSchedule)
                .Where(s => s != null).ToList();
            if (schedules.Count == 0)
                throw new InvalidOperationException("Спецификации не выбраны.");

            if (settings.Mode == "SeparateNew")
            {
                Directory.CreateDirectory(settings.OutputPath);
                foreach (var schedule in schedules)
                {
                    using var workbook = new XLWorkbook();
                    WriteSchedule(workbook, schedule, UniqueSheetName(workbook, schedule.Name));
                    workbook.SaveAs(Path.Combine(settings.OutputPath, FileNameTemplate.Sanitize(schedule.Name) + ".xlsx"));
                }
            }
            else
            {
                var existing = settings.Mode == "ExistingReplace" || settings.Mode == "ExistingAppend";
                using var workbook = existing && File.Exists(settings.OutputPath) ? new XLWorkbook(settings.OutputPath) : new XLWorkbook();
                foreach (var schedule in schedules)
                {
                    string name;
                    if (settings.Mode == "ExistingReplace")
                    {
                        name = BaseSheetName(schedule.Name);
                        if (workbook.Worksheets.Any(w => string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase)))
                            workbook.Worksheets.Delete(name);
                    }
                    else
                        name = UniqueSheetName(workbook, schedule.Name);
                    WriteSchedule(workbook, schedule, name);
                }
                Directory.CreateDirectory(Path.GetDirectoryName(settings.OutputPath) ?? ".");
                workbook.SaveAs(settings.OutputPath);
            }
            vm.Status = $"Экспортировано таблиц: {schedules.Count}. Путь: {settings.OutputPath}";
        }
        catch (Exception ex)
        {
            vm.Status = "Ошибка экспорта: " + ex.Message;
        }
    }

    private static void WriteSchedule(XLWorkbook workbook, ViewSchedule schedule, string sheetName)
    {
        try { schedule.Document.Regenerate(); } catch { }
        try { schedule.RefreshData(); } catch { }
        var worksheet = workbook.Worksheets.Add(sheetName);
        var table = schedule.GetTableData();
        var row = 1;
        var headerRows = 0;
        var maxColumns = 1;
        List<ScheduleField> visibleFields = null;
        List<Element> scheduledElements = null;
        foreach (var sectionType in new[] { SectionType.Header, SectionType.Body, SectionType.Summary, SectionType.Footer })
        {
            var section = table.GetSectionData(sectionType);
            if (section == null || section.NumberOfRows == 0 || section.NumberOfColumns == 0)
                continue;
            try { if (section.IsDataOutOfDate()) section.RefreshData(); } catch { }
            maxColumns = Math.Max(maxColumns, section.NumberOfColumns);
            var merged = new HashSet<string>();
            for (var r = 0; r < section.NumberOfRows; r++)
            {
                for (var c = 0; c < section.NumberOfColumns; c++)
                {
                    if (!section.IsValidRowNumber(r) || !section.IsValidColumnNumber(c))
                        continue;

                    TableMergedCell mergedCell = null;
                    try { mergedCell = section.GetMergedCell(r, c); } catch { }
                    var isNonTopLeftMerged = mergedCell != null &&
                        (mergedCell.Top != r || mergedCell.Left != c);

                    if (!isNonTopLeftMerged)
                    {
                        string text;
                        try { text = section.GetCellText(r, c) ?? ""; }
                        catch { text = ""; }

                        if (string.IsNullOrEmpty(text) && sectionType == SectionType.Body)
                        {
                            try
                            {
                                text = ReadBodyCellFromElements(schedule, section, r, c,
                                    ref visibleFields, ref scheduledElements) ?? "";
                            }
                            catch (Exception ex)
                            {
                                NPlugin.Core.Log.Warn($"Schedule export fallback ({schedule.Name}, r={r}, c={c}): {ex.Message}");
                            }
                        }

                        worksheet.Cell(row + r, c + 1).Value = text;
                    }

                    if (mergedCell != null && (mergedCell.Top != mergedCell.Bottom || mergedCell.Left != mergedCell.Right))
                    {
                        var key = $"{mergedCell.Top}:{mergedCell.Bottom}:{mergedCell.Left}:{mergedCell.Right}";
                        if (merged.Add(key))
                            worksheet.Range(row + mergedCell.Top, mergedCell.Left + 1, row + mergedCell.Bottom, mergedCell.Right + 1).Merge();
                    }
                }
            }
            if (sectionType == SectionType.Header)
            {
                headerRows = section.NumberOfRows;
                worksheet.Range(row, 1, row + section.NumberOfRows - 1, section.NumberOfColumns).Style.Font.Bold = true;
                worksheet.Range(row, 1, row + section.NumberOfRows - 1, section.NumberOfColumns).Style.Fill.BackgroundColor = XLColor.FromHtml("#EAF4FF");
            }
            row += section.NumberOfRows;
        }

        worksheet.Range(1, 1, Math.Max(1, row - 1), maxColumns).Style.Alignment.WrapText = true;
        worksheet.Range(1, 1, Math.Max(1, row - 1), maxColumns).Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        worksheet.Columns(1, maxColumns).AdjustToContents(1, Math.Max(1, row - 1), 10, 60);
        if (headerRows > 0)
            worksheet.SheetView.FreezeRows(headerRows);
    }

    private static string ReadBodyCellFromElements(
        ViewSchedule schedule,
        TableSectionData bodySection,
        int row,
        int column,
        ref List<ScheduleField> visibleFields,
        ref List<Element> scheduledElements)
    {
        var doc = schedule.Document;
        var definition = schedule.Definition;
        if (definition == null || definition.CategoryId == null || definition.CategoryId == ElementId.InvalidElementId)
            return "";

        visibleFields ??= definition.GetFieldOrder()
            .Select(definition.GetField)
            .Where(f => !f.IsHidden)
            .ToList();
        if (column < 0 || column >= visibleFields.Count)
            return "";

        scheduledElements ??= new FilteredElementCollector(doc)
            .OfCategoryId(definition.CategoryId)
            .WhereElementIsNotElementType()
            .ToList();

        var field = visibleFields[column];
        if (field.FieldType == ScheduleFieldType.Count)
            return scheduledElements.Count.ToString();

        if (definition.IsItemized)
        {
            if (row < 0 || row >= scheduledElements.Count)
                return "";
            return ReadElementFieldValue(doc, scheduledElements[row], field);
        }

        var distinct = scheduledElements
            .Select(e => ReadElementFieldValue(doc, e, field))
            .Where(v => !string.IsNullOrEmpty(v))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(2)
            .ToList();
        if (distinct.Count == 1)
            return distinct[0];
        return distinct.Count > 1 ? (field.MultipleValuesText ?? "<разные>") : "";
    }

    private static string ReadElementFieldValue(Document doc, Element element, ScheduleField field)
    {
        var target = field.FieldType == ScheduleFieldType.ElementType
            ? doc.GetElement(element.GetTypeId())
            : element;
        if (target == null)
            return "";

        var parameter = target.Parameters.Cast<Parameter>()
            .FirstOrDefault(p => p.Id == field.ParameterId);
        if (parameter == null || !parameter.HasValue)
            return "";

        var value = parameter.AsValueString();
        if (string.IsNullOrEmpty(value) && parameter.StorageType == StorageType.String)
            value = parameter.AsString();
        return value ?? "";
    }

    private static string BaseSheetName(string source)
    {
        var invalid = new[] { '[', ']', ':', '*', '?', '/', '\\' };
        var baseName = string.Join("_", (source ?? "Таблица").Split(invalid, StringSplitOptions.RemoveEmptyEntries)).Trim();
        if (baseName.Length == 0) baseName = "Таблица";
        return baseName.Substring(0, Math.Min(28, baseName.Length));
    }

    private static string UniqueSheetName(XLWorkbook workbook, string source)
    {
        var baseName = BaseSheetName(source);
        var name = baseName;
        var index = 1;
        while (workbook.Worksheets.Any(w => string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            var suffix = "_" + index++;
            name = baseName.Substring(0, Math.Min(baseName.Length, 31 - suffix.Length)) + suffix;
        }
        return name;
    }
}
