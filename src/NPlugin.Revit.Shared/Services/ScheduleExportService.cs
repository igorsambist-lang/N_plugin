using System;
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
    private Document _loadedDocument;

    public ScheduleExportService(RevitActionRunner runner)
    {
        _runner = runner;
    }

    public void Attach(ScheduleExportViewModel vm)
    {
        _runner.Run(ui => { _loadedDocument = ui.ActiveUIDocument?.Document; Load(ui, vm); });
        vm.ExportRequested += settings => _runner.RunForDocument(_loadedDocument, ui => Export(ui, settings, vm),
            () => vm.Status = NPlugin.Core.Localization.Loc.Get("Common_RefreshList"));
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
                    NPlugin.Core.Export.ExportFilePublisher.Publish(Path.Combine(settings.OutputPath, FileNameTemplate.Sanitize(schedule.Name)), staged =>
                    {
                        workbook.SaveAs(staged + ".xlsx");
                        return staged + ".xlsx";
                    });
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
                var output = Path.GetFullPath(settings.OutputPath);
                var directory = Path.GetDirectoryName(output);
                Directory.CreateDirectory(directory);
                var temporary = Path.Combine(directory, ".npl_" + Guid.NewGuid().ToString("N") + ".xlsx");
                try
                {
                    workbook.SaveAs(temporary);
                    if (new FileInfo(temporary).Length == 0) throw new IOException("Не создан файл Excel.");
                    if (File.Exists(output))
                    {
                        if (!existing) throw new IOException("Файл уже существует. Выберите другое имя или режим обновления: " + output);
                        File.Replace(temporary, output, null);
                    }
                    else File.Move(temporary, output);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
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
        schedule.RefreshData();
        var worksheet = workbook.Worksheets.Add(sheetName);
        var table = schedule.GetTableData();
        var row = 1;
        var headerRows = 0;
        var maxColumns = 1;
        foreach (var sectionType in new[] { SectionType.Header, SectionType.Body, SectionType.Summary, SectionType.Footer })
        {
            var section = table.GetSectionData(sectionType);
            if (section == null || section.NumberOfRows == 0 || section.NumberOfColumns == 0)
                continue;
            if (section.IsDataOutOfDate()) section.RefreshData();
            if (section.IsDataOutOfDate()) throw new InvalidOperationException("Данные спецификации не обновились: " + schedule.Name);
            maxColumns = Math.Max(maxColumns, section.NumberOfColumns);
            var firstRow = section.FirstRowNumber;
            var firstColumn = section.FirstColumnNumber;
            for (var r = firstRow; r <= section.LastRowNumber; r++)
            {
                for (var c = firstColumn; c <= section.LastColumnNumber; c++)
                {
                    var mergedCell = section.GetMergedCell(r, c);
                    if (mergedCell != null && (mergedCell.Top != r || mergedCell.Left != c))
                        continue;

                    // ViewSchedule resolves the displayed value, including parameter-backed body cells.
                    var text = schedule.GetCellText(sectionType, r, c);
                    var excelRow = row + r - firstRow;
                    var excelColumn = 1 + c - firstColumn;
                    worksheet.Cell(excelRow, excelColumn).Value = text ?? "";
                    if (mergedCell != null && (mergedCell.Bottom != r || mergedCell.Right != c))
                    {
                        worksheet.Range(excelRow, excelColumn, row + mergedCell.Bottom - firstRow,
                            1 + mergedCell.Right - firstColumn).Merge();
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
