using System;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using ClosedXML.Excel;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Services;

public static class ModelExportReport
{
    public static void Write(Document doc, string sourcePath, string reportPath)
    {
        using var workbook = new XLWorkbook();
        var summary = workbook.Worksheets.Add(Loc.Get("Common_Model"));
        summary.Cell(1, 1).Value = Loc.Get("Calcs_Metric");
        summary.Cell(1, 2).Value = Loc.Get("Common_Value");
        summary.Row(1).Style.Font.Bold = true;
        summary.Cell(2, 1).Value = Loc.Get("Common_Model");
        summary.Cell(2, 2).Value = doc.Title;
        summary.Cell(3, 1).Value = Loc.Get("Excel_SourceFile");
        summary.Cell(3, 2).Value = sourcePath;
        summary.Cell(4, 1).Value = Loc.Get("Excel_CheckDate");
        summary.Cell(4, 2).Value = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        summary.Cell(5, 1).Value = Loc.Get("Excel_SourceSizeMb");
        summary.Cell(5, 2).Value = File.Exists(sourcePath) ? Math.Round(new FileInfo(sourcePath).Length / 1048576.0, 2) : 0;
        summary.Cell(6, 1).Value = Loc.Get("Excel_InstanceElements");
        summary.Cell(6, 2).Value = new FilteredElementCollector(doc).WhereElementIsNotElementType().GetElementCount();
        summary.Cell(7, 1).Value = Loc.Get("Common_Views");
        summary.Cell(7, 2).Value = new FilteredElementCollector(doc).OfClass(typeof(View)).GetElementCount();
        summary.Cell(8, 1).Value = Loc.Get("Common_Sheets");
        summary.Cell(8, 2).Value = new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).GetElementCount();
        summary.Cell(9, 1).Value = Loc.Get("Common_FamiliesCount");
        summary.Cell(9, 2).Value = new FilteredElementCollector(doc).OfClass(typeof(Family)).GetElementCount();
        summary.Cell(10, 1).Value = Loc.Get("Common_WarningsCount");
        summary.Cell(10, 2).Value = doc.GetWarnings().Count;
        summary.Cell(11, 1).Value = Loc.Get("Export_WorksharedModel");
        summary.Cell(11, 2).Value = doc.IsWorkshared ? Loc.Get("Common_Yes") : Loc.Get("Common_No");
        summary.Cell(12, 1).Value = Loc.Get("Export_DetachedCopy");
        summary.Cell(12, 2).Value = doc.IsDetached ? Loc.Get("Common_Yes") : Loc.Get("Common_No");
        summary.Columns().AdjustToContents();

        var coordinates = workbook.Worksheets.Add(Loc.Get("Common_Coordinates"));
        coordinates.Cell(1, 1).Value = Loc.Get("Heat_Landing");
        coordinates.Cell(1, 2).Value = Loc.Get("Excel_NorthSouthFeet");
        coordinates.Cell(1, 3).Value = Loc.Get("Excel_EastWestFeet");
        coordinates.Cell(1, 4).Value = Loc.Get("Excel_HeightFeet");
        coordinates.Cell(1, 5).Value = Loc.Get("Excel_RotationRadians");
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

        var warnings = workbook.Worksheets.Add(Loc.Get("Common_Warnings"));
        warnings.Cell(1, 1).Value = Loc.Get("Common_Description");
        warnings.Row(1).Style.Font.Bold = true;
        row = 2;
        foreach (var warning in doc.GetWarnings())
        {
            warnings.Cell(row++, 1).Value = warning.GetDescriptionText();
        }
        warnings.Columns().AdjustToContents();

        var links = workbook.Worksheets.Add(Loc.Get("Common_Links"));
        links.Cell(1, 1).Value = Loc.Get("ModelSelection_Link");
        links.Cell(1, 2).Value = Loc.Get("Common_File");
        links.Cell(1, 3).Value = Loc.Get("Common_State");
        links.Row(1).Style.Font.Bold = true;
        row = 2;
        foreach (var link in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
        {
            var linkedDoc = link.GetLinkDocument();
            links.Cell(row, 1).Value = link.Name;
            links.Cell(row, 2).Value = linkedDoc?.PathName ?? "";
            links.Cell(row, 3).Value = linkedDoc == null ? Loc.Get("Common_NotLoaded") : Loc.Get("Common_LoadedFem");
            row++;
        }
        links.Columns().AdjustToContents();

        var families = workbook.Worksheets.Add(Loc.Get("Common_Families"));
        families.Cell(1, 1).Value = Loc.Get("Common_Family");
        families.Cell(1, 2).Value = Loc.Get("Common_Category");
        families.Cell(1, 3).Value = Loc.Get("Common_TypesCount");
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
