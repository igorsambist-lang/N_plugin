using System;
using System.Collections.Generic;
using System.Diagnostics;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using NPlugin.Infrastructure;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Services;

/// <summary>
/// Освобождение рабочих наборов без входа в модель:
/// фоновое открытие центральной модели с закрытыми рабочими наборами,
/// затем RelinquishOwnership и закрытие без сохранения локальной копии.
/// </summary>
public class RelinquishService
{
    private readonly RevitActionRunner _runner;

    public RelinquishService(RevitActionRunner runner)
    {
        _runner = runner;
    }

    public void Attach(NPlugin.UI.ViewModels.RelinquishViewModel vm)
    {
        vm.ReleaseRequested += models => _runner.Run(ui => Release(ui, models, vm));
    }

    private static void Release(UIApplication ui, List<string> models, NPlugin.UI.ViewModels.RelinquishViewModel vm)
    {
        vm.Busy = true;
        try
        {
            foreach (var path in models)
            {
                var row = vm.FindRow(path);
                if (row == null)
                    continue;

                Document doc = null;
                try
                {
                    row.Status = Loc.Get("Status_OpeningModel");
                    var modelPath = ModelPathUtils.ConvertUserVisiblePathToModelPath(path);
                    var openOptions = new OpenOptions { Audit = false };
                    openOptions.SetOpenWorksetsConfiguration(
                        new WorksetConfiguration(WorksetConfigurationOption.CloseAllWorksets));
                    doc = ui.Application.OpenDocumentFile(modelPath, openOptions);

                    row.Status = Loc.Get("Relinquish_Releasing");
                    var relinquishOptions = new RelinquishOptions(true)
                    {
                        CheckedOutElements = true,
                        UserWorksets = true,
                        FamilyWorksets = true,
                        ViewWorksets = true,
                        StandardWorksets = true
                    };
                    WorksharingUtils.RelinquishOwnership(doc, relinquishOptions, new TransactWithCentralOptions());
                    row.Status = Loc.Get("Common_Done");
                }
                catch (Exception ex)
                {
                    row.Status = Loc.Get("Common_ErrorPrefix") + ex.Message;
                    NPlugin.Core.Log.Error($"Relinquish {path}: {ex}");
                }
                finally
                {
                    try
                    {
                        doc?.Close(false);
                    }
                    catch (Exception ex)
                    {
                        NPlugin.Core.Log.Warn(Loc.Format("Error_CannotCloseFile", path, ex.Message));
                    }
                }
            }

            vm.Status = Loc.Get("Status_ProcessingDone");
        }
        finally
        {
            vm.Busy = false;
        }
    }
}
