using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using NPlugin.Application;
using NPlugin.Infrastructure;
using NPlugin.Services;
using NPlugin.UI.Views;

namespace NPlugin.Commands;

[Transaction(TransactionMode.Manual)]
[Regeneration(RegenerationOption.Manual)]
public class TagOnViewCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        NPluginApp.GetOrCreateWindow(() =>
        {
            var vm = new NPlugin.UI.ViewModels.TagSolverViewModel();
            var window = new TagSolverWindow(vm);
            new TagSolverService(new RevitActionRunner(), vm).Attach();
            return window;
        });
        return Result.Succeeded;
    }
}
