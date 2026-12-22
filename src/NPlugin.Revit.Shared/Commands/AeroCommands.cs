using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.UI;
using NPlugin.Application;
using NPlugin.Core;
using NPlugin.Infrastructure;
using NPlugin.Services.Aerodynamics;
using NPlugin.UI.ViewModels;
using NPlugin.UI.Views;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Commands;

/// <summary>
/// Создание общих параметров аэродинамики (Начало/Конец расчёта,
/// Исключить элемент, КМС) и привязка их к инженерным категориям.
/// </summary>
public static class AeroParameterService
{
    private const string GroupName = "NPlugin Аэродинамика";

    private static readonly (string Name, Guid Guid, string Type)[] Parameters =
    {
        (AeroConst.ParamStart, new Guid("3f9c1e52-b7a4-4d2e-9a6c-1e8f3d5b7a21"), "YESNO"),
        (AeroConst.ParamFinish, new Guid("3f9c1e52-b7a4-4d2e-9a6c-1e8f3d5b7a22"), "YESNO"),
        (AeroConst.ParamExclude, new Guid("3f9c1e52-b7a4-4d2e-9a6c-1e8f3d5b7a23"), "YESNO"),
        (AeroConst.ParamKms, new Guid("3f9c1e52-b7a4-4d2e-9a6c-1e8f3d5b7a24"), "NUMBER"),
    };

    private static readonly BuiltInCategory[] Categories =
    {
        BuiltInCategory.OST_DuctCurves,
        BuiltInCategory.OST_DuctTerminal,
        BuiltInCategory.OST_MechanicalEquipment,
        BuiltInCategory.OST_DuctAccessory,
        BuiltInCategory.OST_FlexDuctCurves,
        BuiltInCategory.OST_DuctFitting,
    };

    public static void EnsureParameters(UIApplication uiApp)
    {
        var app = uiApp.Application;
        var doc = uiApp.ActiveUIDocument.Document;
        var originalFile = app.SharedParametersFilename;
        var tempFile = Path.Combine(Path.GetTempPath(), "NPlugin_AeroParams.txt");
        try
        {
            if (!File.Exists(tempFile))
                File.WriteAllText(tempFile, BuildParameterFileContent(), System.Text.Encoding.UTF8);

            app.SharedParametersFilename = tempFile;
            var definitionFile = app.OpenSharedParameterFile();
            if (definitionFile == null)
                throw new InvalidOperationException(Loc.Get("Error_CannotOpenSharedParamFile"));

            var group = definitionFile.Groups.get_Item(GroupName)
                ?? definitionFile.Groups.Create(GroupName);

            foreach (var (name, guid, _) in Parameters)
            {
                if (group.Definitions.get_Item(name) != null)
                    continue;
                var options = new ExternalDefinitionCreationOptions(name, SpecTypeId.Number)
                {
                    GUID = guid
                };
                if (name != AeroConst.ParamKms)
                    options = new ExternalDefinitionCreationOptions(name, SpecTypeId.Boolean.YesNo) { GUID = guid };
                group.Definitions.Create(options);
            }

            var categorySet = new CategorySet();
            foreach (var bic in Categories)
            {
                var category = doc.Settings.Categories.get_Item(bic);
                if (category != null && !categorySet.Contains(category))
                    categorySet.Insert(category);
            }

            foreach (var (name, _, _) in Parameters)
            {
                var definition = group.Definitions.get_Item(name) as ExternalDefinition;
                if (definition == null)
                    continue;
                if (doc.ParameterBindings.Contains(definition))
                    continue;
                var binding = app.Create.NewInstanceBinding(categorySet);
                doc.ParameterBindings.Insert(definition, binding, SpecTypeId.Number);
            }
        }
        finally
        {
            app.SharedParametersFilename = originalFile;
        }
    }

    private static string BuildParameterFileContent()
    {
        var lines = new List<string> { "#1" };
        foreach (var (name, guid, type) in Parameters)
            lines.Add($"PARAM,{guid},{name},{type},,{GroupName},1");
        return string.Join("\n", lines) + "\n";
    }
}

/// <summary>Аэродинамика — Создать параметры.</summary>
[Transaction(TransactionMode.Manual)]
[Regeneration(RegenerationOption.Manual)]
public class AeroAddParametersCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var uiApp = commandData.Application;
        var doc = uiApp.ActiveUIDocument.Document;

        var vm = new AeroAddParamsViewModel();
        var systems = AeroUiHelper.CollectSystems(doc);
        vm.Systems = new System.Collections.ObjectModel.ObservableCollection<AeroSystemRow>(systems);

        var window = new AeroAddParamsWindow(vm);
        if (window.ShowDialog() != true)
            return Result.Cancelled;

        try
        {
            using (var tx = new Transaction(doc, Loc.Get("Tx_AeroParams")))
            {
                tx.Start();
                AeroParameterService.EnsureParameters(uiApp);
                WritedownStartFinish(doc, vm);
                AeroTextNoteUtils.CreateTextNotes(doc);
                tx.Commit();
            }
            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            Log.Error("AeroAddParameters: " + ex);
            TaskDialog.Show("N Plugin", Loc.Get("Aero_ErrorCreatingParams") + ex.Message);
            return Result.Failed;
        }
    }

    private static void WritedownStartFinish(Document doc, AeroAddParamsViewModel vm)
    {
        var terminalCategory = doc.Settings.Categories.get_Item(BuiltInCategory.OST_DuctTerminal);
        foreach (var row in vm.Systems.Where(r => r.IsSelected && r.Element != null))
        {
            var system = (MechanicalSystem)row.Element;
            var endIds = new List<long>();
            foreach (Element element in system.Elements)
            {
                var isTerminal = element.Category != null && terminalCategory != null &&
                                 Ids.GetValue(element.Category.Id) == Ids.GetValue(terminalCategory.Id);
                var isDuct = element is Duct or FlexDuct;

                if (vm.InsideTerminals && isTerminal &&
                    (element.Name ?? "").ToLowerInvariant().Contains(AeroConst.Inside))
                    SetStartFinish(element, start: true, finish: false);

                if (vm.OutsideTerminals && isTerminal &&
                    (element.Name ?? "").ToLowerInvariant().Contains(AeroConst.Outside))
                {
                    SetStartFinish(element, start: false, finish: true);
                    endIds.Add(Ids.GetValue(element.Id));
                }

                if (vm.OutsideDucts && isDuct && IsDuctConnectedToSystem(element, system))
                {
                    SetStartFinish(element, start: false, finish: true);
                    endIds.Add(Ids.GetValue(element.Id));
                }
            }
        }
    }

    private static bool IsDuctConnectedToSystem(Element duct, MechanicalSystem system)
    {
        if (duct is not MEPCurve mep)
            return false;
        foreach (Connector c in mep.ConnectorManager.Connectors)
        {
            foreach (Connector r in c.AllRefs)
            {
                if (Ids.GetValue(r.Owner.Id) == Ids.GetValue(system.Id))
                    return true;
            }
        }
        return false;
    }

    private static void SetStartFinish(Element element, bool start, bool finish)
    {
        var startParam = element.LookupParameter(AeroConst.ParamStart);
        if (startParam != null)
            startParam.Set(start ? 1 : 0);
        var finishParam = element.LookupParameter(AeroConst.ParamFinish);
        if (finishParam != null)
            finishParam.Set(finish ? 1 : 0);
    }
}

/// <summary>Аэродинамика — Проверить параметры запуска (легенда на виде).</summary>
[Transaction(TransactionMode.Manual)]
[Regeneration(RegenerationOption.Manual)]
public class AeroCheckParametersCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var doc = commandData.Application.ActiveUIDocument.Document;
        try
        {
            using (var tx = new Transaction(doc, Loc.Get("Tx_AeroCheck")))
            {
                tx.Start();
                AeroParameterService.EnsureParameters(commandData.Application);
                AeroTextNoteUtils.CreateTextNotes(doc);
                tx.Commit();
            }
            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            Log.Error("AeroCheckParameters: " + ex);
            TaskDialog.Show("N Plugin", Loc.Get("Common_ErrorPrefixNl") + ex.Message);
            return Result.Failed;
        }
    }
}

/// <summary>Аэродинамика — Выполнить расчёт.</summary>
[Transaction(TransactionMode.Manual)]
[Regeneration(RegenerationOption.Manual)]
public class AeroCalculateCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var uiApp = commandData.Application;
        var doc = uiApp.ActiveUIDocument.Document;
        var systems = AeroUiHelper.CollectSystems(doc);

        var vm = new AeroCalculateViewModel();
        vm.Systems = new System.Collections.ObjectModel.ObservableCollection<AeroSystemRow>(systems);

        var window = new AeroCalculateWindow(vm);
        if (window.ShowDialog() != true)
            return Result.Cancelled;

        var selected = vm.Systems.Where(s => s.IsSelected && s.Element != null).ToList();
        var aeroSystems = selected
            .Select(s => new AeroSystem((MechanicalSystem)s.Element, s.Temperature, doc))
            .ToList();

        foreach (var system in aeroSystems.Where(s => s.Error))
            TaskDialog.Show("N Plugin", system.Name + ": " + system.ErrorText);

        var validSystems = aeroSystems.Where(s => !s.Error).ToList();
        if (validSystems.Count == 0)
        {
            if (vm.TextReport) new AeroWriterTxt(vm.ReportPath, aeroSystems).WriteErrorReport();
            TaskDialog.Show("N Plugin", "Нет систем с полным расчётным путём.");
            return Result.Cancelled;
        }
        var calculator = new AeroCalculator(validSystems, vm.OutsideTemperature, vm.WindSpeed);
        calculator.Run();

        var ok = true;
        if (vm.WriteToRevit)
        {
            using var results = new Transaction(doc, Loc.Get("Tx_AeroResults"));
            results.Start();
            var styles = AeroUtils.CreateAnnotationStyles(doc);
            ok = new AeroWriterRevit(doc, validSystems, styles).Write();
            if (ok) ok = results.Commit() == TransactionStatus.Committed;
            else results.RollBack();
        }

        if (vm.DetailExcel && ok)
            ok = new AeroWriterXlsx(vm.ReportPath, aeroSystems.Where(s => !s.Error).ToList(), detail: true, vm.FormulaResult).CreateDetail();

        if (vm.ExcelResult && ok)
            ok = new AeroWriterXlsx(vm.ReportPath, validSystems, detail: false, vm.FormulaResult).CreateSummary();

        if (vm.TextReport)
            new AeroWriterTxt(vm.ReportPath, aeroSystems).WriteErrorReport();

        try
        {
            using (var tx = new Transaction(doc, Loc.Get("Tx_AeroResults")))
            {
                tx.Start();
                AeroParameterService.EnsureParameters(uiApp);
                tx.Commit();
            }
        }
        catch (Exception ex)
        {
            Log.Error("AeroCalculate: " + ex);
        }

        return ok ? Result.Succeeded : Result.Failed;
    }
}

/// <summary>Аэродинамика — Очистить вид (удаление текстовых заметок аэродинамики).</summary>
[Transaction(TransactionMode.Manual)]
[Regeneration(RegenerationOption.Manual)]
public class AeroCleanViewCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var doc = commandData.Application.ActiveUIDocument.Document;
        try
        {
            var viewId = doc.ActiveView.Id;
            var notes = new FilteredElementCollector(doc, viewId).OfClass(typeof(TextNote)).Cast<TextNote>()
                .Where(note => note.OwnerViewId == viewId).ToList();
            var owned = notes.Where(AeroAnnotationOwnership.IsOwned).Select(note => note.Id).ToList();
            var legacy = notes.Where(note => !AeroAnnotationOwnership.IsOwned(note) &&
                (note.TextNoteType?.Name ?? "").StartsWith("Аэродинамика_", StringComparison.OrdinalIgnoreCase)).Select(note => note.Id).ToList();
            var dialog = new TaskDialog("N Plugin")
            {
                MainInstruction = "Очистка расчётных отметок текущего вида",
                MainContent = $"Отметки N Plugin: {owned.Count}. Отметки прежних версий или вручную созданные в расчётном стиле: {legacy.Count}.",
                CommonButtons = TaskDialogCommonButtons.Cancel
            };
            if (owned.Count > 0) dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Удалить только отметки N Plugin");
            if (legacy.Count > 0) dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, "Удалить также заметки расчётного стиля", "Включает ранее созданные и ручные заметки в этом стиле.");
            if (owned.Count == 0 && legacy.Count == 0) { TaskDialog.Show("N Plugin", "На текущем виде нет расчётных отметок."); return Result.Succeeded; }
            var selected = dialog.Show();
            if (selected == TaskDialogResult.CommandLink2) owned.AddRange(legacy);
            else if (selected != TaskDialogResult.CommandLink1) return Result.Cancelled;
            using (var tx = new Transaction(doc, Loc.Get("Tx_AeroClean")))
            {
                tx.Start();
                doc.Delete(owned);
                if (tx.Commit() != TransactionStatus.Committed) return Result.Failed;
            }
            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            Log.Error("AeroCleanView: " + ex);
            TaskDialog.Show("N Plugin", Loc.Get("Common_ErrorPrefixNl") + ex.Message);
            return Result.Failed;
        }
    }
}

/// <summary>Общий сбор систем для окон аэродинамики.</summary>
public static class AeroUiHelper
{
    public static List<AeroSystemRow> CollectSystems(Document doc)
    {
        var systems = new FilteredElementCollector(doc).OfClass(typeof(MechanicalSystem))
            .Cast<MechanicalSystem>()
            .GroupBy(s => doc.GetElement(s.GetTypeId())?.Name ?? "")
            .OrderBy(g => g.Key)
            .ToList();

        var rows = new List<AeroSystemRow>();
        foreach (var group in systems)
        {
            rows.Add(new AeroSystemRow { Name = group.Key, IsType = true, IsSelected = true });
            foreach (var system in group.OrderBy(s => PadNumbers(s.Name)))
            {
                rows.Add(new AeroSystemRow
                {
                    Name = system.Name,
                    Element = system,
                    IsType = false,
                    IsSelected = true,
                    Temperature = 20.0
                });
            }
        }
        return rows;
    }

    private static string PadNumbers(string name)
    {
        var result = new System.Text.StringBuilder();
        var i = 0;
        while (i < name.Length)
        {
            if (char.IsDigit(name[i]))
            {
                var j = i;
                while (j < name.Length && char.IsDigit(name[j]))
                    j++;
                result.Append(Ids.GetValue(ElementId.InvalidElementId)).Append(name.Substring(i, j - i).PadLeft(10, '0'));
                i = j;
            }
            else
            {
                result.Append(name[i]);
                i++;
            }
        }
        return result.ToString();
    }
}
