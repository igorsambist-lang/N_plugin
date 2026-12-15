using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.UI;
using NPlugin.Core.Naming;
using NPlugin.Infrastructure;
using NPlugin.UI.ViewModels;

namespace NPlugin.Services;

public class RenameService
{
    private readonly RevitActionRunner _runner;

    public RenameService(RevitActionRunner runner)
    {
        _runner = runner;
    }

    public void Attach(RenameViewModel vm)
    {
        vm.ReplaceRequested += settings => _runner.Run(ui => Replace(ui, settings, vm));
    }

    private static void Replace(UIApplication ui, RenameSettings settings, RenameViewModel vm)
    {
        var uidoc = ui.ActiveUIDocument;
        var doc = uidoc?.Document;
        if (doc == null)
            return;
        var targets = Collect(uidoc, settings).ToList();
        var rows = new List<RenameResultRow>();
        var changed = 0;
        using (var scope = new CommandAnalyticsScope("Rename.Replace"))
        using (var tx = new Transaction(doc, "N Plugin — переименовать"))
        {
            tx.Start();
            foreach (var element in targets)
            {
                var oldName = GetName(element, settings.Target);
                var newName = TextReplacer.Replace(oldName, settings.Find, settings.Replacement,
                    settings.CaseSensitive, settings.WholeWord);
                var row = new RenameResultRow
                {
                    ElementId = Ids.GetValue(element.Id).ToString(),
                    OldName = oldName,
                    NewName = newName,
                    Status = "Без изменений"
                };
                if (!string.Equals(oldName, newName, StringComparison.Ordinal))
                {
                    try
                    {
                        SetName(element, settings.Target, newName);
                        row.Status = "Переименовано";
                        changed++;
                    }
                    catch (Exception ex)
                    {
                        row.Status = ex.Message;
                    }
                }
                rows.Add(row);
            }
            scope.Transaction(tx.Commit() == TransactionStatus.Committed);
            scope.Succeed();
        }
        vm.SetResults(rows, $"Готово: переименовано {changed}; обработано {rows.Count}.");
    }

    private static IEnumerable<Element> Collect(UIDocument uidoc, RenameSettings settings)
    {
        var doc = uidoc.Document;
        if (settings.SelectedOnly)
            return uidoc.Selection.GetElementIds()
                .Select(id => doc.GetElement(id))
                .Where(e => e != null && MatchesTarget(e, settings.Target))
                .ToList();

        switch (settings.Target)
        {
            case "Views":
                return new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
                    .Where(v => !(v is ViewSheet) && !(v is ViewSchedule)).Cast<Element>().ToList();
            case "Sheets":
                return new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<Element>().ToList();
            case "Rooms":
                return new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_Rooms)
                    .WhereElementIsNotElementType().Cast<Room>().Cast<Element>().ToList();
            case "Families":
                return new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Element>().ToList();
            case "Types":
                return new FilteredElementCollector(doc).WhereElementIsElementType().ToList();
            case "TitleBlocks":
                return new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_TitleBlocks)
                    .WhereElementIsElementType().ToList();
            case "LineStyles":
                return new FilteredElementCollector(doc).OfClass(typeof(GraphicsStyle)).Cast<Element>().ToList();
            default:
                return new List<Element>();
        }
    }

    private static bool MatchesTarget(Element element, string target)
    {
        switch (target)
        {
            case "Views": return element is View view && !(view is ViewSheet) && !(view is ViewSchedule);
            case "Sheets": return element is ViewSheet;
            case "Rooms": return element is Room;
            case "Families": return element is Family;
            case "Types": return element is ElementType;
            case "TitleBlocks": return element is ElementType && element.Category != null
                && Ids.GetValue(element.Category.Id) == (long)BuiltInCategory.OST_TitleBlocks;
            case "LineStyles": return element is GraphicsStyle;
            default: return false;
        }
    }

    private static string GetName(Element element, string target)
    {
        if (target == "Rooms")
            return element.get_Parameter(BuiltInParameter.ROOM_NAME)?.AsString() ?? element.Name ?? "";
        return element.Name ?? "";
    }

    private static void SetName(Element element, string target, string name)
    {
        if (target == "Rooms")
        {
            var parameter = element.get_Parameter(BuiltInParameter.ROOM_NAME);
            if (parameter == null || !parameter.Set(name))
                throw new InvalidOperationException("Не удалось изменить имя помещения");
            return;
        }
        element.Name = name;
    }
}
