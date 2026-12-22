using System;
using System.Collections.Generic;
using System.IO;
using Autodesk.Revit.UI;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using ClosedXML.Excel;
using NPlugin.Core;
using NPlugin.Infrastructure;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Services.Aerodynamics;

/// <summary>Запись результатов расчёта на активный вид (текстовые заметки).</summary>
public class AeroWriterRevit
{
    private static string ErrorHeader => Loc.Get("Aero_CannotCreateNotes");
    private static string ErrorFooter => Loc.Get("Tag_BecauseNotOnView");

    private readonly Document _doc;
    private readonly List<AeroSystem> _systems;
    private readonly Dictionary<int, TextNoteType> _styles;

    public AeroWriterRevit(Document doc, List<AeroSystem> systems, Dictionary<int, TextNoteType> styles)
    {
        _doc = doc;
        _systems = systems;
        _styles = styles;
    }

    public bool Write()
    {
        var skipped = "";
        var systemsOnView = new FilteredElementCollector(_doc, _doc.ActiveView.Id)
            .OfClass(typeof(MechanicalSystem))
            .ToElementIds();

        foreach (var system in _systems)
        {
            View view = null;
            if (systemsOnView.Contains(system.MechanicalSystem.Id))
                view = _doc.ActiveView;
            if (view == null)
            {
                skipped = skipped.Length == 0 ? system.Name : skipped + ", \n" + system.Name;
                continue;
            }

            var number = 1;
            foreach (var section in system.MaxLossPath)
            {
                if (section is FrictionLoss friction)
                    WriteFriction(friction, view, number);
                else if (section is BlowerFi)
                    WriteBlower(section, view, number);

                foreach (var attached in section.Sections)
                {
                    if (attached is LocalLoss local)
                        WriteLocalLoss(local, view, number);
                    else if (attached is BlowerFi)
                        WriteBlower(attached, view, number);
                }
                number++;
            }
        }

        if (skipped.Length > 0)
            TaskDialog.Show("N Plugin", $"{ErrorHeader} \n{skipped}. {ErrorFooter}");
        return true;
    }

    private void WriteFriction(FrictionLoss section, View view, int number)
    {
        var text = Loc.Format("Aero_AnnotFriction", number, Ids.GetValue(section.Element.Id)) +
                   Loc.Format("Aero_AnnotLength", Math.Round(section.Lenght * 1000.0)) +
                   Loc.Format("Aero_LengthFlow", Math.Round(section.Expense * 3600.0));
        AeroAnnotationOwnership.Mark(TextNote.Create(_doc, view.Id, section.MiddlePoint, text, _styles[2].Id));
    }

    private void WriteLocalLoss(LocalLoss section, View view, int number)
    {
        var box = section.Element.get_BoundingBox(view);
        if (box == null)
            return;
        var point = (box.Max + box.Min) / 2.0;
        var text = Loc.Format("Aero_AnnotLocalLoss", number, Ids.GetValue(section.Element.Id)) +
                   $"ξ = {section.KMS} \n\n {section.ShortName} \n {section.Description}";
        AeroAnnotationOwnership.Mark(TextNote.Create(_doc, view.Id, point, text, _styles[3].Id));
    }

    private void WriteBlower(AeroSection section, View view, int number)
    {
        var box = section.Element.get_BoundingBox(view);
        if (box == null)
            return;
        var point = (box.Max + box.Min) / 2.0;
        var text = Loc.Format("Aero_AnnotFan", number, Ids.GetValue(section.Element.Id));
        AeroAnnotationOwnership.Mark(TextNote.Create(_doc, view.Id, point, text, _styles[4].Id));
    }
}

/// <summary>Текстовый отчёт с ошибками и предупреждениями.</summary>
public class AeroWriterTxt
{
    private readonly string _reportPath;
    private readonly List<AeroSystem> _systems;

    public AeroWriterTxt(string reportPath, List<AeroSystem> systems)
    {
        _reportPath = reportPath;
        _systems = systems;
    }

    public bool WriteErrorReport()
    {
        var fileName = Path.Combine(_reportPath, "Аэродинамика_отчёт.txt");
        try
        {
            using (var writer = new StreamWriter(fileName, false, System.Text.Encoding.UTF8))
            {
                foreach (var system in _systems)
                {
                    writer.WriteLine(Loc.Format("Aero_SystemPrefix", system.Name));
                    if (system.Error)
                    {
                        writer.WriteLine(Loc.Get("Heat_ErrorPrefix") + system.ErrorText);
                        continue;
                    }
                    writer.WriteLine(Loc.Format("Aero_LossesNorm", system.LossTotal, system.LossNormTotal) +
                                     (system.SystemType == AeroSystemType.Fire ? Loc.Format("Aero_PressurizationSuffix", system.LossFire) : ""));
                    foreach (var path in system.CalculationTree)
                    {
                        foreach (var section in path)
                        {
                            if (!string.IsNullOrEmpty(section.WarningMessage))
                                writer.WriteLine($"  {section.Name} (id {Ids.GetValue(section.Element.Id)}):{section.WarningMessage}");
                        }
                    }
                }
            }
            System.Diagnostics.Process.Start("notepad.exe", fileName);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Aero: ошибка записи TXT-отчёта: " + ex.Message);
            return false;
        }
    }
}

/// <summary>Сводный и детальный Excel-отчёты (ClosedXML).</summary>
public class AeroWriterXlsx
{
    private readonly string _reportPath;
    private readonly List<AeroSystem> _systems;
    private readonly bool _detail;
    private readonly bool _withFormulas;

    public AeroWriterXlsx(string reportPath, List<AeroSystem> systems, bool detail, bool withFormulas)
    {
        _reportPath = reportPath;
        _systems = systems;
        _detail = detail;
        _withFormulas = withFormulas;
    }

    public bool CreateSummary()
    {
        try
        {
            var fileName = Path.Combine(_reportPath, "Аэродинамика_сводная.xlsx");
            using (var workbook = new XLWorkbook())
            {
                var sheet = workbook.Worksheets.Add(Loc.Get("Common_Summary"));
                var row = 1;
                sheet.Cell(row, 1).Value = Loc.Get("Common_System");
                sheet.Cell(row, 2).Value = Loc.Get("Common_Type");
                sheet.Cell(row, 3).Value = Loc.Get("Aero_LongestPathLossPa");
                sheet.Cell(row, 4).Value = Loc.Get("Aero_NormLossesPa");
                sheet.Cell(row, 5).Value = Loc.Get("Aero_PressurizationLossPa");
                sheet.Cell(row, 6).Value = Loc.Get("Excel_TemperatureC");
                row++;
                foreach (var system in _systems)
                {
                    sheet.Cell(row, 1).Value = system.Name;
                    sheet.Cell(row, 2).Value = system.Type;
                    sheet.Cell(row, 3).Value = Math.Round(system.LossTotal, 2);
                    sheet.Cell(row, 4).Value = Math.Round(system.LossNormTotal, 2);
                    sheet.Cell(row, 5).Value = Math.Round(system.LossFire, 2);
                    sheet.Cell(row, 6).Value = system.Temperature;
                    row++;
                }
                sheet.Columns().AdjustToContents();
                workbook.SaveAs(fileName);
            }
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Aero: ошибка записи сводного XLSX: " + ex.Message);
            return false;
        }
    }

    public bool CreateDetail()
    {
        try
        {
            var fileName = Path.Combine(_reportPath, "Аэродинамика_детальная.xlsx");
            using (var workbook = new XLWorkbook())
            {
                foreach (var system in _systems)
                {
                    var sheet = workbook.Worksheets.Add(system.Name.Length > 31 ? system.Name.Substring(0, 31) : system.Name);
                    var row = 1;
                    WriteHeader(sheet, row);
                    row++;
                    var number = 1;
                    foreach (var section in system.MaxLossPath)
                    {
                        row = WriteSection(sheet, row, section, number);
                        foreach (var attached in section.Sections)
                            row = WriteSection(sheet, row, attached, number);
                        if (section is FrictionLoss or BlowerFi)
                            number++;
                    }
                    sheet.Columns().AdjustToContents();
                }
                workbook.SaveAs(fileName);
            }
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Aero: ошибка записи детального XLSX: " + ex.Message);
            return false;
        }
    }

    private static void WriteHeader(IXLWorksheet sheet, int row)
    {
        var col = 1;
        foreach (var header in new[]
                 {
                     "№", Loc.Get("Common_TitleName"), "id", Loc.Get("Excel_LengthMm"), Loc.Get("Excel_FlowM3h"), Loc.Get("Excel_VelocityMs"),
                     Loc.Get("Common_Zeta"), Loc.Get("Aero_FrictionLossesPa"), Loc.Get("Aero_LocalLossesPa"), Loc.Get("Excel_SumPa"), Loc.Get("Common_Note")
                 })
        {
            sheet.Cell(row, col++).Value = header;
        }
    }

    private int WriteSection(IXLWorksheet sheet, int row, AeroSection section, int number)
    {
        sheet.Cell(row, 1).Value = number;
        sheet.Cell(row, 2).Value = section.Name;
        sheet.Cell(row, 3).Value = section.Element != null ? Ids.GetValue(section.Element.Id) : 0;
        sheet.Cell(row, 4).Value = Math.Round(section.Lenght * 1000.0);
        sheet.Cell(row, 5).Value = Math.Round(section.Expense * 3600.0);
        sheet.Cell(row, 6).Value = Math.Round(section.Speed, 2);
        sheet.Cell(row, 7).Value = Math.Round(section.TotalKMS > 0 ? section.TotalKMS : (section as LocalLoss)?.KMS ?? 0.0, 2);
        sheet.Cell(row, 8).Value = Math.Round(section.LossFriction, 2);
        sheet.Cell(row, 9).Value = Math.Round(section.LossLocal, 2);
        sheet.Cell(row, 10).Value = Math.Round(section.LossTotal > 0 ? section.LossTotal : section.LossFriction + section.LossLocal, 2);
        sheet.Cell(row, 11).Value = (section as LocalLoss)?.Description ?? "";
        return row + 1;
    }
}

/// <summary>Легенда отметок начала/конца/исключения на активном виде.</summary>
public static class AeroTextNoteUtils
{
    public static void CreateTextNotes(Document doc)
    {
        var styles = AeroUtils.CreateAnnotationStyles(doc);
        var elements = new HashSet<Element>();
        var systemsOnView = new FilteredElementCollector(doc, doc.ActiveView.Id).OfClass(typeof(MechanicalSystem));
        foreach (MechanicalSystem system in systemsOnView)
        {
            foreach (Element element in system.Elements)
                elements.Add(element);
        }

        var view = doc.ActiveView;
        foreach (var element in elements)
        {
            WriteMark(doc, view, element, AeroConst.ParamStart, AeroConst.TextStart, styles.TryGetValue(0, out var s0) ? s0 : null);
            WriteMark(doc, view, element, AeroConst.ParamFinish, AeroConst.TextFinish, styles.TryGetValue(1, out var s1) ? s1 : null);
            WriteMark(doc, view, element, AeroConst.ParamExclude, AeroConst.TextExclude, styles.TryGetValue(6, out var s6) ? s6 : null);
        }
    }

    private static void WriteMark(Document doc, View view, Element element, string paramName, string text, TextNoteType style)
    {
        var param = element.LookupParameter(paramName);
        if (param == null || param.AsInteger() != 1 || style == null)
            return;
        var box = element.get_BoundingBox(view);
        if (box == null)
            return;
        var point = (box.Max + box.Min) / 2.0;
        AeroAnnotationOwnership.Mark(TextNote.Create(doc, view.Id, point, $"{text} \n id={Ids.GetValue(element.Id)}", style.Id));
    }
}
