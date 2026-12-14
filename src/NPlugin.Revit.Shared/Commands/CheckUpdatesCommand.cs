using System.Diagnostics;
using System.IO;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Commands;

[Transaction(TransactionMode.Manual)]
[Regeneration(RegenerationOption.Manual)]
public class CheckUpdatesCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var exePath = NPlugin.Core.Paths.UpdaterExePath;
        if (!File.Exists(exePath))
        {
            TaskDialog.Show("N Plugin",
                Loc.Get("Error_UpdaterNotFound") + exePath + Loc.Get("Error_InstallScriptHint"));
            return Result.Failed;
        }

        Process.Start(new ProcessStartInfo { FileName = exePath, UseShellExecute = true });
        return Result.Succeeded;
    }
}
