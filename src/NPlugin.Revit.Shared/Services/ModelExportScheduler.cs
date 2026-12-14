using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Autodesk.Revit.UI;
using NPlugin.Core;
using NPlugin.UI.ViewModels;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Services;

public static class ModelExportScheduler
{
    private static readonly object Gate = new object();

    public static void Schedule(UIApplication ui, ModelExportProjectSettings project)
    {
        if (project.ScheduledAt <= DateTime.Now)
            throw new InvalidOperationException(Loc.Get("Export_PickFutureDate") + project.Name + "».");
        if (string.IsNullOrWhiteSpace(project.Id))
            project.Id = Guid.NewGuid().ToString("N");
        project.RevitVersion = ui.Application.VersionNumber;
        project.LastStartedAt = null;
        project.LastStatus = Loc.Get("Export_ScheduledOnPrefix") + project.ScheduledAt.ToString("dd.MM.yyyy HH:mm");

        lock (Gate)
        {
            var jobs = Load().Where(j => j.Id != project.Id).ToList();
            jobs.Add(project);
            Save(jobs);
        }

        try
        {
            RegisterTask(project);
        }
        catch
        {
            lock (Gate)
                Save(Load().Where(j => j.Id != project.Id).ToList());
            throw;
        }
    }

    public static List<ModelExportProjectSettings> Load()
    {
        try
        {
            if (!File.Exists(Paths.ModelExportJobsPath))
                return new List<ModelExportProjectSettings>();
            return Json.Deserialize<List<ModelExportProjectSettings>>(File.ReadAllText(Paths.ModelExportJobsPath))
                   ?? new List<ModelExportProjectSettings>();
        }
        catch (Exception ex)
        {
            Log.Warn(Loc.Get("Export_CannotReadJobs") + ex.Message);
            return new List<ModelExportProjectSettings>();
        }
    }

    public static void Save(IEnumerable<ModelExportProjectSettings> projects)
    {
        lock (Gate)
        {
            Directory.CreateDirectory(Paths.BaseDir);
            var temporary = Paths.ModelExportJobsPath + ".tmp";
            File.WriteAllText(temporary, Json.Serialize(projects.ToList()));
            if (File.Exists(Paths.ModelExportJobsPath))
                File.Delete(Paths.ModelExportJobsPath);
            File.Move(temporary, Paths.ModelExportJobsPath);
        }
    }

    public static void RemoveTask(ModelExportProjectSettings project)
    {
        var start = new ProcessStartInfo
        {
            FileName = "schtasks.exe",
            Arguments = "/Delete /TN " + TaskName(project) + " /F",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        try
        {
            using (var process = Process.Start(start))
            {
                process.WaitForExit(15000);
            }
        }
        catch (Exception ex)
        {
            Log.Warn(Loc.Get("Export_CannotDeleteScheduledTask") + ex.Message);
        }
    }

    private static void RegisterTask(ModelExportProjectSettings project)
    {
        Directory.CreateDirectory(Paths.BaseDir);
        File.WriteAllText(Paths.ModelExportSchedulerScriptPath,
@"param([string]$TaskName, [string]$RevitPath, [string]$RunAt)
$action = New-ScheduledTaskAction -Execute $RevitPath
$trigger = New-ScheduledTaskTrigger -Once -At ([DateTime]::Parse($RunAt, [Globalization.CultureInfo]::InvariantCulture))
Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Force | Out-Null
");

        var revitPath = Process.GetCurrentProcess().MainModule.FileName;
        var start = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
            Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File " + Quote(Paths.ModelExportSchedulerScriptPath)
                        + " " + Quote(TaskName(project)) + " " + Quote(revitPath)
                        + " " + Quote(project.ScheduledAt.ToString("yyyy-MM-ddTHH:mm:ss")),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using (var process = Process.Start(start))
        {
            if (process == null)
                throw new InvalidOperationException(Loc.Get("Error_CannotStartScheduler"));
            if (!process.WaitForExit(30000))
            {
                process.Kill();
                throw new TimeoutException(Loc.Get("Error_SchedulerTimeout"));
            }
            if (process.ExitCode != 0)
                throw new InvalidOperationException(Loc.Get("Common_SchedulerPrefix") + process.StandardError.ReadToEnd());
        }
    }

    private static string TaskName(ModelExportProjectSettings project)
    {
        return "NPlugin_ModelExport_" + project.Id;
    }

    private static string Quote(string value)
    {
        return "\"" + (value ?? "").Replace("\"", "\\\"") + "\"";
    }
}
