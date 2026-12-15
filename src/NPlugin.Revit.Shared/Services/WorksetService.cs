using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using ClosedXML.Excel;
using NPlugin.Core.Worksharing;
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
        vm.ImportRequested += path => _runner.Run(ui => ImportTable(path, vm));
        vm.AutoFillRequested += () => _runner.Run(ui => AutoFill(ui, vm));
    }

    private static void ImportTable(string path, WorksetsViewModel vm)
    {
        vm.Busy = true;
        try
        {
            var names = path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)
                ? ReadCsvNames(path)
                : ReadExcelNames(path);

            if (names.Count == 0)
            {
                vm.Status = Loc.Get("Worksets_ExcelEmpty");
                return;
            }

            var added = vm.AppendNames(names);
            vm.Status = Loc.Format("Worksets_ExcelImported", added, names.Count);
        }
        catch (Exception ex)
        {
            vm.Status = Loc.Get("Common_ErrorPrefix") + ex.Message;
            NPlugin.Core.Log.Error($"Worksets import '{path}': {ex}");
        }
        finally
        {
            vm.Busy = false;
        }
    }

    private static void AutoFill(UIApplication ui, WorksetsViewModel vm)
    {
        var doc = ui.ActiveUIDocument?.Document;
        if (doc == null)
        {
            vm.Status = Loc.Get("Status_NoDocument");
            return;
        }

        try
        {
            var linkNames = new List<string>();
            var seenTypes = new HashSet<ElementId>();
            foreach (var link in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
            {
                var typeId = link.GetTypeId();
                if (!seenTypes.Add(typeId))
                    continue;

                var linkType = doc.GetElement(typeId) as RevitLinkType;
                linkNames.Add(linkType?.Name ?? link.Name);
            }

            var auto = WorksetNamePlanner.BuildAutoNames(
                linkNames,
                Loc.Get("Worksets_AutoCommonName"),
                Loc.Get("Worksets_AutoMainName"),
                Loc.Get("Worksets_AutoLinkFallback"));

            var added = vm.AppendNames(auto);
            vm.Status = Loc.Format("Worksets_AutoFilled", added, auto.Count);
        }
        catch (Exception ex)
        {
            vm.Status = Loc.Get("Common_ErrorPrefix") + ex.Message;
            NPlugin.Core.Log.Error("Worksets autofill: " + ex);
        }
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
            vm.SetResults(Array.Empty<WorksetResultRow>(), Loc.Get("Error_NotWorkshared"));
            return;
        }

        var nameList = WorksetNamePlanner.Merge(null, names);
        if (nameList.Count == 0)
            return;

        vm.Busy = true;
        using (var scope = new CommandAnalyticsScope("Worksets.Create"))
        try
        {
            var results = new List<WorksetResultRow>();
            var candidates = new List<string>();
            var skippedExisting = 0;
            var invalidOrFailed = 0;
            var hasForeignOwner = false;
            var needsSync = false;

            var localWorksets = GetLocalUserWorksets(doc);
            var centralWorksets = GetCentralUserWorksets(doc);

            foreach (var name in nameList)
            {
                if (WorksetNamePlanner.ContainsInvalidChars(name))
                {
                    results.Add(new WorksetResultRow { Name = name, Status = Loc.Get("Worksets_InvalidName") });
                    invalidOrFailed++;
                    continue;
                }

                if (localWorksets.TryGetValue(name, out var localOwner))
                {
                    skippedExisting++;
                    if (!string.IsNullOrEmpty(localOwner) &&
                        !string.Equals(localOwner, ui.Application.Username, StringComparison.OrdinalIgnoreCase))
                        hasForeignOwner = true;

                    results.Add(new WorksetResultRow
                    {
                        Name = name,
                        Status = string.IsNullOrEmpty(localOwner)
                            ? Loc.Get("Status_AlreadyExists")
                            : Loc.Format("Worksets_ExistsOwned", localOwner),
                    });
                    continue;
                }

                if (centralWorksets.TryGetValue(name, out var centralOwner))
                {
                    needsSync = true;
                    if (!string.IsNullOrEmpty(centralOwner) &&
                        !string.Equals(centralOwner, ui.Application.Username, StringComparison.OrdinalIgnoreCase))
                        hasForeignOwner = true;

                    results.Add(new WorksetResultRow
                    {
                        Name = name,
                        Status = string.IsNullOrEmpty(centralOwner)
                            ? Loc.Get("Worksets_OnCentral")
                            : Loc.Format("Worksets_OnCentralOwned", centralOwner),
                    });
                    continue;
                }

                candidates.Add(name);
            }

            var createdNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var createErrors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            if (candidates.Count > 0)
            {
                using (var tx = new Transaction(doc, Loc.Get("Tx_CreateWorksets")))
                {
                    tx.Start();
                    var handling = tx.GetFailureHandlingOptions();
                    handling.SetFailuresPreprocessor(new WorksetFailurePreprocessor());
                    tx.SetFailureHandlingOptions(handling);

                    foreach (var name in candidates)
                    {
                        try
                        {
                            Workset.Create(doc, name);
                            createdNames.Add(name);
                        }
                        catch (Exception ex)
                        {
                            createErrors[name] = ex.Message;
                        }
                    }

                    var status = tx.Commit();
                    scope.Transaction(status == TransactionStatus.Committed);
                    if (status != TransactionStatus.Committed)
                    {
                        foreach (var name in candidates)
                            createErrors[name] = Loc.Get("Worksets_TxNotCommitted");
                        createdNames.Clear();
                    }
                }
            }

            var refreshed = GetLocalUserWorksets(doc);
            var createdCount = 0;
            foreach (var name in candidates)
            {
                if (createdNames.Contains(name) || refreshed.ContainsKey(name))
                {
                    createdCount++;
                    results.Add(new WorksetResultRow { Name = name, Status = Loc.Get("Status_Created") });
                }
                else
                {
                    invalidOrFailed++;
                    var reason = createErrors.TryGetValue(name, out var err) ? err : Loc.Get("Worksets_NotCreated");
                    results.Add(new WorksetResultRow { Name = name, Status = Loc.Get("Common_ErrorPrefix") + reason });
                }
            }

            results = results
                .OrderBy(r => nameList.FindIndex(n => string.Equals(n, r.Name, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            var summary = Loc.Format("Worksets_CreateSummary", createdCount, skippedExisting, invalidOrFailed);
            var hint = BuildHint(createdCount, needsSync, hasForeignOwner, invalidOrFailed);
            vm.SetResults(results, summary, hint);
            if (invalidOrFailed == 0) scope.Succeed();
            else if (createdCount > 0 || skippedExisting > 0) scope.PartiallySucceeded();
        }
        finally
        {
            vm.Busy = false;
        }
    }

    private static string BuildHint(int created, bool needsSync, bool hasForeignOwner, int failed)
    {
        var parts = new List<string>();
        if (created > 0)
            parts.Add(Loc.Get("Relinquish_SyncHint"));
        if (needsSync)
            parts.Add(Loc.Get("Worksets_HintSyncCentral"));
        if (hasForeignOwner)
            parts.Add(Loc.Get("Worksets_HintOwned"));
        if (failed > 0)
            parts.Add(Loc.Get("Worksets_HintRetry"));
        return string.Join(" ", parts);
    }

    private static Dictionary<string, string> GetLocalUserWorksets(Document doc)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Workset ws in new FilteredWorksetCollector(doc).OfKind(WorksetKind.UserWorkset).ToWorksets())
            map[ws.Name] = ws.Owner ?? "";
        return map;
    }

    private static Dictionary<string, string> GetCentralUserWorksets(Document doc)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var centralPath = doc.GetWorksharingCentralModelPath();
            if (centralPath != null)
            {
                foreach (var preview in WorksharingUtils.GetUserWorksetInfo(centralPath))
                    map[preview.Name] = preview.Owner ?? "";
            }
        }
        catch (Exception ex)
        {
            NPlugin.Core.Log.Warn("GetUserWorksetInfo: " + ex.Message);
        }

        return map;
    }

    private static List<string> ReadExcelNames(string path)
    {
        using (var workbook = new XLWorkbook(path))
        {
            var sheet = workbook.Worksheets.FirstOrDefault();
            if (sheet == null)
                return new List<string>();

            var lastRow = sheet.LastRowUsed()?.RowNumber() ?? 0;
            if (lastRow == 0)
                return new List<string>();

            var startRow = 1;
            var column = 1;
            var headerFound = false;

            for (var r = 1; r <= Math.Min(lastRow, 10) && !headerFound; r++)
            {
                var lastCol = sheet.Row(r).LastCellUsed()?.Address.ColumnNumber ?? 0;
                for (var c = 1; c <= lastCol; c++)
                {
                    if (IsHeader(sheet.Cell(r, c).GetString()))
                    {
                        column = c;
                        startRow = r + 1;
                        headerFound = true;
                        break;
                    }
                }
            }

            var names = new List<string>();
            for (var r = startRow; r <= lastRow; r++)
            {
                var value = sheet.Cell(r, column).GetString().Trim();
                if (value.Length > 0 && !IsHeader(value))
                    names.Add(value);
            }

            return WorksetNamePlanner.Merge(null, names);
        }
    }

    private static List<string> ReadCsvNames(string path)
    {
        var lines = File.ReadAllLines(path, Encoding.UTF8);
        var names = new List<string>();
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            var parts = line.Split(new[] { ';', '\t', ',' }, StringSplitOptions.None);
            var value = parts[0].Trim().Trim('"');
            if (value.Length > 0 && !IsHeader(value))
                names.Add(value);
        }

        return WorksetNamePlanner.Merge(null, names);
    }

    private static bool IsHeader(string value)
    {
        var v = (value ?? "").Trim().ToLowerInvariant();
        return v == "наименование" ||
               v == "наименование рабочего набора" ||
               v == "рабочий набор" ||
               v == "имя" ||
               v == "name" ||
               v == "workset" ||
               v == "workset name" ||
               v == "nombre" ||
               v == "nom";
    }

    private sealed class WorksetFailurePreprocessor : IFailuresPreprocessor
    {
        public FailureProcessingResult PreprocessFailures(FailuresAccessor failuresAccessor)
        {
            var handled = false;
            foreach (var failure in failuresAccessor.GetFailureMessages())
            {
                if (failure.GetSeverity() != FailureSeverity.Error)
                    continue;

                NPlugin.Core.Log.Warn("Worksets tx failure: " + failure.GetDescriptionText());
                try
                {
                    if (failure.HasResolutions() && failuresAccessor.IsFailureResolutionPermitted(failure))
                    {
                        failuresAccessor.ResolveFailure(failure);
                        handled = true;
                    }
                }
                catch (Exception ex)
                {
                    NPlugin.Core.Log.Warn("Cannot resolve workset failure: " + ex.Message);
                }
            }

            return handled ? FailureProcessingResult.ProceedWithCommit : FailureProcessingResult.Continue;
        }
    }
}
