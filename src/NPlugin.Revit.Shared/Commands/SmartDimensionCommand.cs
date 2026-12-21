using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using NPlugin.Application;
using NPlugin.Infrastructure;
using NPlugin.Services.Documentation.Dimensions;
using NPlugin.UI.ViewModels;
using NPlugin.UI.Views;

namespace NPlugin.Commands;

[Transaction(TransactionMode.Manual)]
[Regeneration(RegenerationOption.Manual)]
public sealed class SmartDimensionCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        NPluginApp.GetOrCreateWindow(() =>
        {
            var vm = new SmartDimensionViewModel();
            var service = new SmartDimensionService(new RevitActionRunner(), vm);
            return new SmartDimensionWindow(vm);
        });
        return Result.Succeeded;
    }
}
