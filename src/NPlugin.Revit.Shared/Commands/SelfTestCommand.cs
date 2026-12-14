using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using NPlugin.Application;

namespace NPlugin.Commands;

/// <summary>
/// Диагностический запуск самотеста (без файла-триггера) — для AddIn Manager: загрузить сборку,
/// выполнить команду, отчёт — в %TEMP%\<песочница>\NPluginHeatLossSelfTest\result.txt.
/// </summary>
[Transaction(TransactionMode.Manual)]
[Regeneration(RegenerationOption.Manual)]
public class SelfTestCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        SelfTestTrigger.Run(commandData.Application);
        return Result.Succeeded;
    }
}
