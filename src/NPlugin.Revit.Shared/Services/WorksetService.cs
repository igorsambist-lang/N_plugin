using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using NPlugin.Infrastructure;
using NPlugin.UI.ViewModels;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Services;

public class WorksetService
{
    private readonly RevitActionRunner _runner;

    public WorksetService(RevitActionRunner runner)
    {
        _runner = runner;
    }

    public void Attach(WorksetsViewModel vm)
    {
        vm.CreateRequested += names => _runner.Run(ui => Create(ui, names, vm));
    }

    private static void Create(UIApplication ui, IEnumerable<string> names, WorksetsViewModel vm)
    {
        var doc = ui.ActiveUIDocument?.Document;
        if (doc == null)
        {
            vm.SetResults(Array.Empty<WorksetResultRow>(), Loc.Get("Status_NoDocument"));
            return;
        }

        if (!doc.IsWorkshared)
        {
            vm.SetResults(Array.Empty<WorksetResultRow>(),
                Loc.Get("Error_NotWorkshared"));
            return;
        }

        var nameList = names?.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).ToList()
                       ?? new List<string>();
        if (nameList.Count == 0)
            return;

        vm.Busy = true;
        try
        {
            var existing = GetWorksetNames(doc);
            var results = new List<WorksetResultRow>();
            var created = 0;
            var skipped = 0;

            using (var tx = new Transaction(doc, Loc.Get("Tx_CreateWorksets")))
            {
                tx.Start();
                foreach (var name in nameList)
                {
                    if (existing.Contains(name))
                    {
                        results.Add(new WorksetResultRow { Name = name, Status = Loc.Get("Status_AlreadyExists") });
                        skipped++;
                        continue;
                    }

                    try
                    {
                        Workset.Create(doc, name);
                        existing.Add(name);
                        results.Add(new WorksetResultRow { Name = name, Status = Loc.Get("Status_Created") });
                        created++;
                    }
                    catch (Exception ex)
                    {
                        results.Add(new WorksetResultRow { Name = name, Status = Loc.Get("Common_ErrorPrefix") + ex.Message });
                    }
                }

                tx.Commit();
            }

            vm.SetResults(results,
                Loc.Format("Worksets_CompletedSummary", created, skipped) +
                Loc.Get("Relinquish_SyncHint"));
        }
        finally
        {
            vm.Busy = false;
        }
    }

    private static HashSet<string> GetWorksetNames(Document doc)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Workset workset in new FilteredWorksetCollector(doc).OfKind(WorksetKind.UserWorkset))
            names.Add(workset.Name);
        return names;
    }
}
