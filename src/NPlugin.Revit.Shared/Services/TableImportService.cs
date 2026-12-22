using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using Autodesk.Revit.UI;
using ClosedXML.Excel;
using NPlugin.Core;
using NPlugin.Infrastructure;
using NPlugin.UI.ViewModels;

namespace NPlugin.Services;

public class TableImportService
{
    private static readonly Guid SchemaGuid = new Guid("A7504718-46C3-4C3A-9D51-1CD2829898F5");
    private static readonly Guid ElementTagSchemaGuid = new Guid("B8615829-57D4-5D4B-AE62-2DE3939898F6");
    private const string StorageName = "NPlugin.ImportedTables";
    private readonly RevitActionRunner _runner;
    private Document _loadedDocument;

    public TableImportService(RevitActionRunner runner)
    {
        _runner = runner;
    }

    public void Attach(TableImportViewModel vm)
    {
        _runner.Run(ui => { _loadedDocument = ui.ActiveUIDocument?.Document; Load(ui, vm); });
        vm.SourceBrowseRequested += path => LoadWorksheets(path, vm);
        vm.ImportRequested += settings => _runner.RunForDocument(_loadedDocument, ui => Import(ui, settings, vm),
            () => vm.Status = NPlugin.Core.Localization.Loc.Get("Common_RefreshList"));
        vm.UpdateRequested += ids => _runner.RunForDocument(_loadedDocument, ui => Update(ui, ids, vm),
            () => vm.Status = NPlugin.Core.Localization.Loc.Get("Common_RefreshList"));
        vm.DeleteRequested += ids => _runner.RunForDocument(_loadedDocument, ui => Delete(ui, ids, vm),
            () => vm.Status = NPlugin.Core.Localization.Loc.Get("Common_RefreshList"));
        vm.OpenViewRequested += id => _runner.RunForDocument(_loadedDocument, ui => OpenView(ui, id),
            () => vm.Status = NPlugin.Core.Localization.Loc.Get("Common_RefreshList"));
        vm.OpenSourceRequested += OpenSource;
    }

    private static void Load(UIApplication ui, TableImportViewModel vm)
    {
        var doc = ui.ActiveUIDocument?.Document;
        if (doc == null) return;
        var records = ReadRecords(doc);
        vm.SetTables(records.Select(record =>
        {
            var view = doc.GetElement(Ids.Of(record.ViewId));
            return new ImportedTableRow
            {
                ViewId = record.ViewId,
                ViewName = view?.Name ?? record.ViewName,
                SourcePath = record.SourcePath,
                WorksheetName = record.WorksheetName,
                CreatedAt = record.CreatedAt,
                Status = view == null ? "Вид удалён" : File.Exists(record.SourcePath) ? "Готово" : "Файл не найден"
            };
        }));
        vm.SetDraftingViews(new FilteredElementCollector(doc).OfClass(typeof(ViewDrafting)).Cast<ViewDrafting>()
            .OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase)
            .Select(v => new SelectableViewItem { Id = Ids.GetValue(v.Id), Name = v.Name }));
    }

    private static void LoadWorksheets(string path, TableImportViewModel vm)
    {
        try
        {
            using var workbook = new XLWorkbook(path);
            vm.SetWorksheets(workbook.Worksheets.Select(s => s.Name));
            vm.Status = "";
        }
        catch (Exception ex)
        {
            vm.SetWorksheets(Array.Empty<string>());
            vm.Status = "Ошибка чтения Excel: " + ex.Message;
        }
    }

    private static void Import(UIApplication ui, TableImportSettings settings, TableImportViewModel vm)
    {
        var doc = ui.ActiveUIDocument?.Document;
        if (doc == null) return;
        try
        {
            using (var tx = new Transaction(doc, "N Plugin — импорт таблицы"))
            {
                tx.Start();
                ViewDrafting view;
                if (settings.CreateNewView)
                {
                    var type = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                        .FirstOrDefault(t => t.ViewFamily == ViewFamily.Drafting);
                    if (type == null) throw new InvalidOperationException("Не найден тип чертёжного вида.");
                    view = ViewDrafting.Create(doc, type.Id);
                    view.Name = ViewUtils.UniqueViewName(ViewUtils.GetViewNames(doc), settings.ViewName);
                }
                else
                {
                    view = doc.GetElement(Ids.Of(settings.ExistingViewId)) as ViewDrafting;
                    if (view == null) throw new InvalidOperationException("Выберите существующий чертёжный вид.");
                    ClearView(doc, view);
                }

                DrawTable(doc, view, settings.SourcePath, settings.WorksheetName, settings.LineStyle);
                var records = ReadRecords(doc);
                records.RemoveAll(r => r.ViewId == Ids.GetValue(view.Id));
                records.Add(new ImportedTableRecord
                {
                    ViewId = Ids.GetValue(view.Id),
                    ViewName = view.Name,
                    SourcePath = settings.SourcePath,
                    WorksheetName = settings.WorksheetName,
                    LineStyle = settings.LineStyle,
                    CreatedAt = DateTime.Now.ToString("dd.MM.yyyy HH:mm"),
                    CreatedView = settings.CreateNewView,
                });
                WriteRecords(doc, records);
                tx.Commit();
            }
            vm.Status = "Таблица импортирована.";
            Load(ui, vm);
        }
        catch (Exception ex)
        {
            vm.Status = "Ошибка импорта: " + ex.Message;
        }
    }

    private static void Update(UIApplication ui, IEnumerable<long> ids, TableImportViewModel vm)
    {
        var doc = ui.ActiveUIDocument?.Document;
        if (doc == null) return;
        var records = ReadRecords(doc);
        var updated = 0;
        try
        {
            using (var tx = new Transaction(doc, "N Plugin — обновить таблицы"))
            {
                tx.Start();
                foreach (var id in ids)
                {
                    var record = records.FirstOrDefault(r => r.ViewId == id);
                    var view = record == null ? null : doc.GetElement(Ids.Of(id)) as ViewDrafting;
                    if (record == null || view == null) continue;
                    ClearView(doc, view);
                    DrawTable(doc, view, record.SourcePath, record.WorksheetName, record.LineStyle);
                    record.CreatedAt = DateTime.Now.ToString("dd.MM.yyyy HH:mm");
                    updated++;
                }
                WriteRecords(doc, records);
                tx.Commit();
            }
            vm.Status = $"Обновлено таблиц: {updated}.";
            Load(ui, vm);
        }
        catch (Exception ex)
        {
            vm.Status = "Ошибка обновления: " + ex.Message;
        }
    }

    private static void Delete(UIApplication ui, IEnumerable<long> ids, TableImportViewModel vm)
    {
        var doc = ui.ActiveUIDocument?.Document;
        if (doc == null) return;
        var idList = ids.ToList();
        var records = ReadRecords(doc);
        using (var tx = new Transaction(doc, "N Plugin — удалить импортированные таблицы"))
        {
            tx.Start();
            foreach (var id in idList)
            {
                var record = records.FirstOrDefault(r => r.ViewId == id);
                if (record != null && doc.GetElement(Ids.Of(id)) is ViewDrafting view)
                    ClearView(doc, view);
                records.RemoveAll(r => r.ViewId == id);
            }
            WriteRecords(doc, records);
            tx.Commit();
        }
        vm.Status = "Таблицы удалены.";
        Load(ui, vm);
    }

    private static void OpenView(UIApplication ui, long id)
    {
        if (ui.ActiveUIDocument?.Document.GetElement(Ids.Of(id)) is View view)
            ui.ActiveUIDocument.ActiveView = view;
    }

    private static void OpenSource(string path)
    {
        if (File.Exists(path))
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private static void DrawTable(Document doc, ViewDrafting view, string path, string worksheetName, string lineStyleName)
    {
        using var workbook = new XLWorkbook(path);
        if (!workbook.Worksheets.TryGetWorksheet(worksheetName, out var worksheet))
            throw new InvalidOperationException("Лист Excel не найден: " + worksheetName);
        var range = worksheet.RangeUsed();
        if (range == null)
            throw new InvalidOperationException("Лист Excel пуст.");
        var firstRow = range.RangeAddress.FirstAddress.RowNumber;
        var lastRow = range.RangeAddress.LastAddress.RowNumber;
        var firstColumn = range.RangeAddress.FirstAddress.ColumnNumber;
        var lastColumn = range.RangeAddress.LastAddress.ColumnNumber;
        if (lastRow - firstRow > 500 || lastColumn - firstColumn > 200)
            throw new InvalidOperationException("Диапазон слишком большой: не более 501 строки и 201 столбца.");

        var widths = new Dictionary<int, double>();
        var heights = new Dictionary<int, double>();
        for (var column = firstColumn; column <= lastColumn; column++)
        {
            var width = worksheet.Column(column).Width;
            widths[column] = Math.Max(0.025, (width > 0 ? width : 8.43) * 7.0 / 1152.0);
        }
        for (var row = firstRow; row <= lastRow; row++)
        {
            var height = worksheet.Row(row).Height;
            heights[row] = Math.Max(0.06, (height > 0 ? height : 15.0) / 72.0);
        }

        var lefts = new Dictionary<int, double>();
        var tops = new Dictionary<int, double>();
        var x = 0.0;
        for (var column = firstColumn; column <= lastColumn; column++)
        {
            lefts[column] = x;
            x += widths[column];
        }
        var y = 0.0;
        for (var row = firstRow; row <= lastRow; row++)
        {
            tops[row] = y;
            y -= heights[row];
        }

        var lineStyle = GetLineStyle(doc, lineStyleName);
        var textType = new FilteredElementCollector(doc).OfClass(typeof(TextNoteType)).FirstElementId();
        if (textType == ElementId.InvalidElementId)
            throw new InvalidOperationException("Не найден тип текстового примечания.");
        var drawnLines = new HashSet<string>();
        var coveredCells = new HashSet<string>();

        foreach (var merged in worksheet.MergedRanges)
        {
            var r1 = merged.RangeAddress.FirstAddress.RowNumber;
            var r2 = merged.RangeAddress.LastAddress.RowNumber;
            var c1 = merged.RangeAddress.FirstAddress.ColumnNumber;
            var c2 = merged.RangeAddress.LastAddress.ColumnNumber;
            if (r2 < firstRow || r1 > lastRow || c2 < firstColumn || c1 > lastColumn) continue;
            r1 = Math.Max(r1, firstRow); r2 = Math.Min(r2, lastRow);
            c1 = Math.Max(c1, firstColumn); c2 = Math.Min(c2, lastColumn);
            for (var row = r1; row <= r2; row++)
                for (var column = c1; column <= lastColumn && column <= c2; column++)
                    if (row != merged.RangeAddress.FirstAddress.RowNumber || column != merged.RangeAddress.FirstAddress.ColumnNumber)
                        coveredCells.Add(CellKey(row, column));
            DrawRectangle(doc, view, lefts[c1], tops[r1], lefts[c2] + widths[c2], tops[r2] - heights[r2], lineStyle, drawnLines);
        }

        for (var row = firstRow; row <= lastRow; row++)
        {
            for (var column = firstColumn; column <= lastColumn; column++)
            {
                if (coveredCells.Contains(CellKey(row, column))) continue;
                var cell = worksheet.Cell(row, column);
                var inMergedRange = worksheet.MergedRanges.Any(r => r.Contains(cell));
                if (!inMergedRange)
                    DrawRectangle(doc, view, lefts[column], tops[row], lefts[column] + widths[column], tops[row] - heights[row], lineStyle, drawnLines);
                var text = GetCellDisplayText(cell);
                if (string.IsNullOrWhiteSpace(text)) continue;
                CreateText(doc, view, cell, text, lefts[column], tops[row], widths[column], heights[row], textType);
            }
        }
    }

    private static void CreateText(Document doc, ViewDrafting view, IXLCell cell, string text,
        double left, double top, double width, double height, ElementId textType)
    {
        var alignment = cell.Style.Alignment.Horizontal;
        var center = alignment == XLAlignmentHorizontalValues.Center || alignment == XLAlignmentHorizontalValues.CenterContinuous;
        var right = alignment == XLAlignmentHorizontalValues.Right;
        var x = center ? left + width * 0.5 : right ? left + width - 0.012 : left + 0.012;
        var horizontal = center ? HorizontalTextAlignment.Center : right ? HorizontalTextAlignment.Right : HorizontalTextAlignment.Left;
        var options = new TextNoteOptions { TypeId = textType, HorizontalAlignment = horizontal };
        var note = TextNote.Create(doc, view.Id, new XYZ(x, top - height * 0.38, 0), text, options);
        TagOwnedElement(note);
    }

    private static string GetCellDisplayText(IXLCell cell)
    {
        if (cell == null || cell.IsEmpty())
            return "";

        // GetString() и Value.ToString() имеют одинаковую сигнатуру в ClosedXML 0.102.x и 0.104.x,
        // в отличие от GetFormattedString(), сигнатура которого менялась между версиями.
        switch (cell.DataType)
        {
            case XLDataType.Number:
                return cell.GetDouble().ToString("0.########", CultureInfo.CurrentCulture);
            case XLDataType.DateTime:
                var dt = cell.GetDateTime();
                return dt.TimeOfDay == TimeSpan.Zero
                    ? dt.ToString("dd.MM.yyyy", CultureInfo.CurrentCulture)
                    : dt.ToString("dd.MM.yyyy HH:mm", CultureInfo.CurrentCulture);
            case XLDataType.Boolean:
                return cell.GetBoolean() ? "TRUE" : "FALSE";
            default:
                return cell.GetString() ?? cell.Value.ToString() ?? "";
        }
    }

    private static void TagOwnedElement(Element element)
    {
        try
        {
            var schema = GetOrCreateTagSchema();
            var entity = new Entity(schema);
            entity.Set("Owner", "NPlugin.TableImport");
            element.SetEntity(entity);
        }
        catch (Exception ex)
        {
            NPlugin.Core.Log.Warn("TableImport tag element: " + ex.Message);
        }
    }

    private static Schema GetOrCreateTagSchema()
    {
        var schema = Schema.Lookup(ElementTagSchemaGuid);
        if (schema != null)
            return schema;

        var builder = new SchemaBuilder(ElementTagSchemaGuid);
        builder.SetSchemaName("NPluginImportedTableElement");
        builder.SetReadAccessLevel(AccessLevel.Public);
        builder.SetWriteAccessLevel(AccessLevel.Public);
        builder.AddSimpleField("Owner", typeof(string));
        return builder.Finish();
    }

    private static bool IsOwnedElement(Element element)
    {
        if (element == null)
            return false;
        try
        {
            var schema = Schema.Lookup(ElementTagSchemaGuid);
            if (schema == null)
                return false;
            var entity = element.GetEntity(schema);
            return entity.IsValid() && entity.Get<string>("Owner") == "NPlugin.TableImport";
        }
        catch
        {
            return false;
        }
    }

    private static void DrawRectangle(Document doc, ViewDrafting view, double left, double top, double right, double bottom,
        GraphicsStyle lineStyle, ISet<string> drawnLines)
    {
        AddLine(doc, view, new XYZ(left, top, 0), new XYZ(right, top, 0), lineStyle, drawnLines);
        AddLine(doc, view, new XYZ(right, top, 0), new XYZ(right, bottom, 0), lineStyle, drawnLines);
        AddLine(doc, view, new XYZ(right, bottom, 0), new XYZ(left, bottom, 0), lineStyle, drawnLines);
        AddLine(doc, view, new XYZ(left, bottom, 0), new XYZ(left, top, 0), lineStyle, drawnLines);
    }

    private static void AddLine(Document doc, ViewDrafting view, XYZ start, XYZ end, GraphicsStyle lineStyle, ISet<string> drawnLines)
    {
        if (start.DistanceTo(end) < 0.0001) return;
        var a = PointKey(start);
        var b = PointKey(end);
        var key = string.CompareOrdinal(a, b) < 0 ? a + "|" + b : b + "|" + a;
        if (!drawnLines.Add(key)) return;
        var line = doc.Create.NewDetailCurve(view, Line.CreateBound(start, end));
        if (lineStyle != null) line.LineStyle = lineStyle;
        TagOwnedElement(line);
    }

    private static GraphicsStyle GetLineStyle(Document doc, string name)
    {
        var lines = doc.Settings.Categories.get_Item(BuiltInCategory.OST_Lines);
        foreach (Category subcategory in lines.SubCategories)
        {
            if (string.Equals(subcategory.Name, name, StringComparison.OrdinalIgnoreCase))
                return doc.GetElement(subcategory.Id) as GraphicsStyle;
        }
        foreach (Category subcategory in lines.SubCategories)
        {
            if (subcategory.Name.IndexOf("thin", StringComparison.OrdinalIgnoreCase) >= 0
                || subcategory.Name.IndexOf("тонк", StringComparison.OrdinalIgnoreCase) >= 0)
                return doc.GetElement(subcategory.Id) as GraphicsStyle;
        }
        return null;
    }

    private static void ClearView(Document doc, ViewDrafting view)
    {
        var ids = new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType()
            .Where(e => (e is DetailCurve || e is TextNote) && IsOwnedElement(e))
            .Select(e => e.Id).ToList();
        if (ids.Count > 0) doc.Delete(ids);
    }

    private static string CellKey(int row, int column) => row + ":" + column;
    private static string PointKey(XYZ point) => Math.Round(point.X, 6).ToString(CultureInfo.InvariantCulture)
        + "," + Math.Round(point.Y, 6).ToString(CultureInfo.InvariantCulture);

    private static List<ImportedTableRecord> ReadRecords(Document doc)
    {
        var storage = new FilteredElementCollector(doc).OfClass(typeof(DataStorage)).Cast<DataStorage>()
            .FirstOrDefault(s => s.Name == StorageName);
        var schema = Schema.Lookup(SchemaGuid);
        if (storage == null || schema == null) return new List<ImportedTableRecord>();
        try
        {
            var entity = storage.GetEntity(schema);
            var json = entity.IsValid() ? entity.Get<string>("Json") : "";
            return string.IsNullOrWhiteSpace(json) ? new List<ImportedTableRecord>()
                : Json.Deserialize<List<ImportedTableRecord>>(json) ?? new List<ImportedTableRecord>();
        }
        catch
        {
            return new List<ImportedTableRecord>();
        }
    }

    private static void WriteRecords(Document doc, List<ImportedTableRecord> records)
    {
        var schema = Schema.Lookup(SchemaGuid);
        if (schema == null)
        {
            var builder = new SchemaBuilder(SchemaGuid);
            builder.SetSchemaName("NPluginImportedTables");
            builder.SetReadAccessLevel(AccessLevel.Public);
            builder.SetWriteAccessLevel(AccessLevel.Public);
            builder.AddSimpleField("Json", typeof(string));
            schema = builder.Finish();
        }
        var storage = new FilteredElementCollector(doc).OfClass(typeof(DataStorage)).Cast<DataStorage>()
            .FirstOrDefault(s => s.Name == StorageName) ?? DataStorage.Create(doc);
        storage.Name = StorageName;
        storage.SetEntity(new Entity(schema));
        var entity = storage.GetEntity(schema);
        entity.Set("Json", Json.Serialize(records));
        storage.SetEntity(entity);
    }

    private sealed class ImportedTableRecord
    {
        public long ViewId { get; set; }
        public string ViewName { get; set; }
        public string SourcePath { get; set; }
        public string WorksheetName { get; set; }
        public string LineStyle { get; set; } = "Thin Lines";
        public string CreatedAt { get; set; }
        public bool CreatedView { get; set; }
    }
}
