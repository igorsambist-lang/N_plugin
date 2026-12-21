using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using NPlugin.Application;
using NPlugin.Infrastructure;
using NPlugin.Services;
using NPlugin.UI.Views;
using NPlugin.UI.ViewModels;

namespace NPlugin.Commands;

[Transaction(TransactionMode.Manual)]
[Regeneration(RegenerationOption.Manual)]
public sealed class PlanTaggingCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        NPluginApp.GetOrCreateWindow(() =>
        {
            var vm = new TagSolverViewModel(planOnly: true);
            var window = new PlanTaggingWindow(vm);
            new TagSolverService(new RevitActionRunner(), vm).Attach();
            return window;
        });
        return Result.Succeeded;
    }
}