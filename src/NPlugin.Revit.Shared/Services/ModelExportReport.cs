using System;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using ClosedXML.Excel;

namespace NPlugin.Services;

public static class ModelExportReport
{
    public static void Write(Document doc, string sourcePath, string reportPath)
    {
        using var workbook = new XLWorkbook();
        var summary = workbook.Worksheets.Add("Модель");
        summary.Cell(1, 1).Value = "Показатель";
        summary.Cell(1, 2).Value = "Значение";
        summary.Row(1).Style.Font.Bold = true;
        summary.Cell(2, 1).Value = "Модель";
        summary.Cell(2, 2).Value = doc.Title;
        summary.Cell(3, 1).Value = "Исходный файл";
        summary.Cell(3, 2).Value = sourcePath;
        summary.Cell(4, 1).Value = "Дата проверки";
        summary.Cell(4, 2).Value = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        summary.Cell(5, 1).Value = "Размер исходного файла, МБ";
        summary.Cell(5, 2).Value = File.Exists(sourcePath) ? Math.Round(new FileInfo(sourcePath).Length / 1048576.0, 2) : 0;
        summary.Cell(6, 1).Value = "Элементов экземпляров";
        summary.Cell(6, 2).Value = new FilteredElementCollector(doc).WhereElementIsNotElementType().GetElementCount();
        summary.Cell(7, 1).Value = "Видов";
        summary.Cell(7, 2).Value = new FilteredElementCollector(doc).OfClass(typeof(View)).GetElementCount();
        summary.Cell(8, 1).Value = "Листов";
        summary.Cell(8, 2).Value = new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).GetElementCount();
        summary.Cell(9, 1).Value = "Семейств";
        summary.Cell(9, 2).Value = new FilteredElementCollector(doc).OfClass(typeof(Family)).GetElementCount();
        summary.Cell(10, 1).Value = "Предупреждений";
        summary.Cell(10, 2).Value = doc.GetWarnings().Count;
        summary.Cell(11, 1).Value = "Модель с совместной работой";
        summary.Cell(11, 2).Value = doc.IsWorkshared ? "Да" : "Нет";
        summary.Cell(12, 1).Value = "Отсоединённая копия";
        summary.Cell(12, 2).Value = doc.IsDetached ? "Да" : "Нет";
        summary.Columns().AdjustToContents();

        var coordinates = workbook.Worksheets.Add("Координаты");
        coordinates.Cell(1, 1).Value = "Площадка";
        coordinates.Cell(1, 2).Value = "Север-юг, футы";
        coordinates.Cell(1, 3).Value = "Восток-запад, футы";
        coordinates.Cell(1, 4).Value = "Высота, футы";
        coordinates.Cell(1, 5).Value = "Поворот, радианы";
        coordinates.Row(1).Style.Font.Bold = true;
        var row = 2;
        foreach (ProjectLocation location in doc.ProjectLocations)
        {
            var position = location.GetProjectPosition(XYZ.Zero);
            coordinates.Cell(row, 1).Value = location.Name;
            coordinates.Cell(row, 2).Value = position.NorthSouth;
            coordinates.Cell(row, 3).Value = position.EastWest;
            coordinates.Cell(row, 4).Value = position.Elevation;
            coordinates.Cell(row, 5).Value = position.Angle;
            row++;
        }
        coordinates.Columns().AdjustToContents();

        var warnings = workbook.Worksheets.Add("Предупреждения");
        warnings.Cell(1, 1).Value = "Описание";
        warnings.Row(1).Style.Font.Bold = true;
        row = 2;
        foreach (var warning in doc.GetWarnings())
        {
            warnings.Cell(row++, 1).Value = warning.GetDescriptionText();
        }
        warnings.Columns().AdjustToContents();

        var links = workbook.Worksheets.Add("Связи");
        links.Cell(1, 1).Value = "Связь";
        links.Cell(1, 2).Value = "Файл";
        links.Cell(1, 3).Value = "Состояние";
        links.Row(1).Style.Font.Bold = true;
        row = 2;
        foreach (var link in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
        {
            var linkedDoc = link.GetLinkDocument();
            links.Cell(row, 1).Value = link.Name;
            links.Cell(row, 2).Value = linkedDoc?.PathName ?? "";
            links.Cell(row, 3).Value = linkedDoc == null ? "Не загружена" : "Загружена";
            row++;
        }
        links.Columns().AdjustToContents();

        var families = workbook.Worksheets.Add("Семейства");
        families.Cell(1, 1).Value = "Семейство";
        families.Cell(1, 2).Value = "Категория";
        families.Cell(1, 3).Value = "Типов";
        families.Row(1).Style.Font.Bold = true;
        row = 2;
        foreach (var family in new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>())
        {
            families.Cell(row, 1).Value = family.Name;
            families.Cell(row, 2).Value = family.FamilyCategory?.Name ?? "";
            families.Cell(row, 3).Value = family.GetFamilySymbolIds().Count;
            row++;
        }
        families.Columns().AdjustToContents();

        Directory.CreateDirectory(Path.GetDirectoryName(reportPath));
        workbook.SaveAs(reportPath);
    }
}
