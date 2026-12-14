using System;
using System.Linq;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using NPlugin.Core;
using NPlugin.Services;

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
        if (_running)
            return;
        var ui = sender as UIApplication;
        if (ui == null)
            return;

        var now = DateTime.Now;
        var version = ui.Application.VersionNumber;
        var due = ModelExportScheduler.Load()
            .Where(j => j.RevitVersion == version && j.ScheduledAt <= now
                        && (!j.LastStartedAt.HasValue || j.LastStartedAt.Value < j.ScheduledAt))
            .ToList();
        if (due.Count == 0)
            return;

        _running = true;
        try
        {
            var jobs = ModelExportScheduler.Load();
            foreach (var job in due)
            {
                var stored = jobs.FirstOrDefault(j => j.Id == job.Id);
                if (stored == null)
                    continue;
                stored.LastStartedAt = now;
                stored.LastStatus = "Выполняется";
                ModelExportScheduler.Save(jobs);
                try
                {
                    var failed = ModelExportService.ExportProject(ui, stored);
                    stored.LastStatus = failed == 0 ? "Готово: " + DateTime.Now.ToString("dd.MM.yyyy HH:mm")
                        : "Завершено с ошибками: " + failed;
                }
                catch (Exception ex)
                {
                    stored.LastStatus = "Ошибка: " + ex.Message;
                    Log.Error("Запланированный экспорт: " + ex);
                }
                ModelExportScheduler.Save(jobs);
                ModelExportScheduler.RemoveTask(stored);
            }
        }
        finally
        {
            _running = false;
        }
    }
}
