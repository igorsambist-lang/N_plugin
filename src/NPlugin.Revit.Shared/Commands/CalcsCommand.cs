using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using NPlugin.UI.ViewModels;
using NPlugin.UI.Views;

namespace NPlugin.Commands;

/// <summary>Инженерные калькуляторы (порт расчётного ядра) — ручная проверка расчётных функций в Revit.</summary>
[Transaction(TransactionMode.Manual)]
[Regeneration(RegenerationOption.Manual)]
public class CalcsCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var window = new CalcsWindow(new CalcsViewModel());
        window.ShowDialog();
        return Result.Succeeded;
    }
}
