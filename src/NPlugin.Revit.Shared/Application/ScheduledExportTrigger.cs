using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using NPlugin.Core;
using NPlugin.Core.Coordination;
using NPlugin.Infrastructure;
using NPlugin.Services;
using NPlugin.UI.ViewModels;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Application;

public static class ScheduledExportTrigger
{
    private static bool _running;

    public static void Start(UIControlledApplication app)
    {
        app.Idling += OnIdling;
    }

    private static void OnIdling(object sender, IdlingEventArgs e)
    {
        if (_running || !(sender is UIApplication ui))
            return;

        var now = DateTime.Now;
        var version = ui.Application.VersionNumber;
        var due = ModelExportScheduler.Load()
            .Where(j => j.IsScheduled && j.RevitVersion == version && j.ScheduledAt <= now
                        && (!j.LastStartedAt.HasValue || j.LastStartedAt.Value < j.ScheduledAt))
            .ToList();
        if (due.Count == 0)
            return;

        _running = true;
        var jobs = ModelExportScheduler.Load();
        foreach (var job in due)
        {
            var stored = jobs.FirstOrDefault(item => item.Id == job.Id);
            if (stored == null) continue;
            stored.LastStartedAt = now;
            stored.LastStatus = Loc.Get("Status_InQueue");
        }
        ModelExportScheduler.Save(jobs);
        _ = RunDueWithGateAsync(due);
    }

    private static async System.Threading.Tasks.Task RunDueWithGateAsync(List<ModelExportProjectSettings> due)
    {
        IHeavyWorkLease lease = null;
        try
        {
            lease = await HeavyWorkGate.AcquireAsync(CancellationToken.None);
            var runner = new RevitActionRunner();
            runner.Run(ui => ExecuteDue(ui, due, lease));
        }
        catch (Exception ex)
        {
            lease?.Dispose();
            _running = false;
            Log.Error("Scheduled export could not acquire heavy-work slot: " + ex);
        }
    }

    private static void ExecuteDue(UIApplication ui, List<ModelExportProjectSettings> due, IHeavyWorkLease lease)
    {
        try
        {
            var jobs = ModelExportScheduler.Load();
            foreach (var job in due)
            {
                var stored = jobs.FirstOrDefault(item => item.Id == job.Id);
                if (stored == null) continue;
                stored.LastStatus = Loc.Get("Status_Running");
                ModelExportScheduler.Save(jobs);
                try
                {
                    var failed = ModelExportService.ExportProject(ui, stored, heavyWorkOwnerToken: lease.Token);
                    stored.LastStatus = failed == 0 ? Loc.Get("Common_DonePrefix") + DateTime.Now.ToString("dd.MM.yyyy HH:mm")
                        : Loc.Get("Status_FinishedWithErrors") + failed;
                }
                catch (Exception ex)
                {
                    stored.LastStatus = Loc.Get("Common_ErrorPrefix") + ex.Message;
                    Log.Error(Loc.Get("Export_ScheduledPrefix") + ex);
                }
                ModelExportScheduler.Save(jobs);
                ModelExportScheduler.RemoveTask(stored);
            }
        }
        finally
        {
            lease.Dispose();
            _running = false;
        }
    }
}
