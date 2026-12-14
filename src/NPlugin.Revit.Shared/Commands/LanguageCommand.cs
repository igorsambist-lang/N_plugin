using System.Diagnostics;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using NPlugin.UI.Views;

namespace NPlugin.Commands;

[Transaction(TransactionMode.Manual)]
[Regeneration(RegenerationOption.Manual)]
public class LanguageCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var window = new LanguageWindow();
        try
        {
            new WindowInteropHelper(window).Owner = Process.GetCurrentProcess().MainWindowHandle;
        }
        catch
        {
            // владелец недоступен — окно всё равно покажется
        }

        window.ShowDialog();
        return Result.Succeeded;
    }
}
