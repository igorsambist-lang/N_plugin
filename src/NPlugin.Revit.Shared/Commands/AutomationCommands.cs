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
public class ParametrizationCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        NPluginApp.GetOrCreateWindow(() =>
        {
            var window = new ParametrizationWindow();
            new ParametrizationService(new RevitActionRunner(), commandData.Application.ActiveUIDocument?.Document).Attach(window.VM);
            return window;
        });
        return Result.Succeeded;
    }
}

[Transaction(TransactionMode.Manual)]
[Regeneration(RegenerationOption.Manual)]
public class ConnectConnectorsCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        new MepEditService().ConnectConnectors(commandData.Application.ActiveUIDocument);
        return Result.Succeeded;
    }
}

[Transaction(TransactionMode.Manual)]
[Regeneration(RegenerationOption.Manual)]
public class RotateMepCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        new MepEditService().Rotate(commandData.Application.ActiveUIDocument);
        return Result.Succeeded;
    }
}

[Transaction(TransactionMode.Manual)]
[Regeneration(RegenerationOption.Manual)]
public class AlignMepCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        new MepEditService().Align(commandData.Application.ActiveUIDocument, false);
        return Result.Succeeded;
    }
}

[Transaction(TransactionMode.Manual)]
[Regeneration(RegenerationOption.Manual)]
public class AlignMepElevationCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        new MepEditService().Align(commandData.Application.ActiveUIDocument, true);
        return Result.Succeeded;
    }
}

[Transaction(TransactionMode.Manual)]
[Regeneration(RegenerationOption.Manual)]
public class ClashBypassCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        new ClashBypassService().Execute(commandData.Application.ActiveUIDocument);
        return Result.Succeeded;
    }
}

[Transaction(TransactionMode.Manual)]
[Regeneration(RegenerationOption.Manual)]
public class RenameCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        NPluginApp.GetOrCreateWindow(() =>
        {
            var window = new RenameWindow();
            new RenameService(new RevitActionRunner()).Attach(window.VM);
            return window;
        });
        return Result.Succeeded;
    }
}

[Transaction(TransactionMode.Manual)]
[Regeneration(RegenerationOption.Manual)]
public class CopyViewsCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        NPluginApp.GetOrCreateWindow(() =>
        {
            var window = new ViewCopyWindow();
            new ViewCopyService(new RevitActionRunner()).Attach(window.VM);
            return window;
        });
        return Result.Succeeded;
    }
}

[Transaction(TransactionMode.Manual)]
[Regeneration(RegenerationOption.Manual)]
public class CopySheetsCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        NPluginApp.GetOrCreateWindow(() =>
        {
            var window = new SheetCopyWindow();
            new SheetCopyService(new RevitActionRunner()).Attach(window.VM);
            return window;
        });
        return Result.Succeeded;
    }
}

[Transaction(TransactionMode.Manual)]
[Regeneration(RegenerationOption.Manual)]
public class ExportTablesCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        NPluginApp.GetOrCreateWindow(() =>
        {
            var window = new ScheduleExportWindow();
            new ScheduleExportService(new RevitActionRunner()).Attach(window.VM);
            return window;
        });
        return Result.Succeeded;
    }
}

[Transaction(TransactionMode.Manual)]
[Regeneration(RegenerationOption.Manual)]
public class ImportTablesCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        NPluginApp.GetOrCreateWindow(() =>
        {
            var window = new TableImportWindow();
            new TableImportService(new RevitActionRunner()).Attach(window.VM);
            return window;
        });
        return Result.Succeeded;
    }
}
