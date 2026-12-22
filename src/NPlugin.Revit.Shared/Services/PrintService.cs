using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using NPlugin.Core;
using NPlugin.Infrastructure;
using NPlugin.UI.ViewModels;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Services;

/// <summary>
/// Сервис пакетной печати: собирает листы и окружение модели (принтеры, форматы бумаги,
/// наборы настроек экспорта) и выполняет печать/экспорт по настройкам ViewModel.
/// </summary>
public class PrintService
{
    private static readonly string[] CombineFormats = { "PDF", "DWF" };

    private readonly RevitActionRunner _runner;
    private Document _loadedDocument;

    public PrintService(RevitActionRunner runner)
    {
        _runner = runner;
    }

    public void Attach(BatchPrintViewModel vm)
    {
        vm.RefreshRequested += () => _runner.Run(ui => Load(ui, vm));
        vm.StartRequested += settings => _runner.Run(ui =>
        {
            if (ui.ActiveUIDocument?.Document?.Equals(_loadedDocument) != true) { vm.Status = Loc.Get("Common_RefreshList"); return; }
            Start(ui, settings, vm);
        });
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(vm.PrinterName)) LoadPaperSizesAsync(vm);
        };
    }

    // ---------- Загрузка ----------

    private void Load(UIApplication ui, BatchPrintViewModel vm)
    {
        var doc = ui.ActiveUIDocument?.Document;
        if (doc == null)
        {
            vm.Status = Loc.Get("Status_NoDocument");
            return;
        }

        if (!doc.Equals(_loadedDocument)) vm.ClearSheets();
        _loadedDocument = doc;
        LoadSheets(doc, vm);
        LoadEnvironment(doc, vm);
    }

    private static void LoadEnvironment(Document doc, BatchPrintViewModel vm)
    {
        LoadPrintersAsync(vm);

        try
        {
            vm.PdfPaperSizes.Clear();
            vm.PdfPaperSizes.Add(new NamedItem { Id = "auto", Name = Loc.Get("Print_PaperByTitleblock") });
            foreach (var name in Enum.GetNames(typeof(ExportPaperFormat)))
                vm.PdfPaperSizes.Add(new NamedItem { Id = name, Name = name });
        }
        catch (Exception ex)
        {
            Log.Error("PrintService: не удалось получить таблицу форматов PDF: " + ex.Message);
        }

        FillSetups<ExportDWGSettings>(doc, vm.DwgSetups);
        FillSetups<ExportDWGSettings>(doc, vm.DxfSetups);

        try
        {
            vm.DgnSetups.Clear();
            foreach (var name in DGNExportOptions.GetPredefinedSetupNames(doc))
                vm.DgnSetups.Add(name);
        }
        catch (Exception ex)
        {
            Log.Error("PrintService: не удалось получить наборы настроек DGN: " + ex.Message);
        }

        try
        {
            var selectedSet = vm.SelectedSheetSet;
            vm.SheetSets.Clear();
            var sets = new FilteredElementCollector(doc).OfClass(typeof(ViewSheetSet)).Cast<ViewSheetSet>();
            foreach (var set in sets.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
                vm.SheetSets.Add(set.Name);
            if (vm.SheetSets.Contains(selectedSet)) vm.SelectedSheetSet = selectedSet;
        }
        catch (Exception ex)
        {
            Log.Error("PrintService: не удалось получить наборы листов: " + ex.Message);
        }

        vm.EnvironmentLoaded = true;
    }

    private static async void LoadPrintersAsync(BatchPrintViewModel vm)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        try
        {
            var printers = await Task.Run(() => System.Drawing.Printing.PrinterSettings.InstalledPrinters.Cast<string>().ToArray()).ConfigureAwait(false);
            await dispatcher.InvokeAsync(() =>
            {
                var selected = vm.PrinterName;
                vm.Printers.Clear();
                foreach (var printer in printers) vm.Printers.Add(printer);
                vm.PrinterName = printers.Contains(selected) ? selected : printers.FirstOrDefault();
                LoadPaperSizesAsync(vm);
            });
        }
        catch (Exception ex) { Log.Error("PrintService: " + ex.Message); }
    }

    private static async void LoadPaperSizesAsync(BatchPrintViewModel vm)
    {
        var selectedPrinter = vm.PrinterName;
        var dispatcher = Dispatcher.CurrentDispatcher;
        try
        {
            var names = await Task.Run(() =>
            {
                if (string.IsNullOrWhiteSpace(selectedPrinter)) return Array.Empty<string>();
                var settings = new System.Drawing.Printing.PrinterSettings { PrinterName = selectedPrinter };
                return settings.IsValid ? settings.PaperSizes.Cast<System.Drawing.Printing.PaperSize>().Select(p => p.PaperName).Where(name => !string.IsNullOrEmpty(name)).Distinct().ToArray() : Array.Empty<string>();
            }).ConfigureAwait(false);
            await dispatcher.InvokeAsync(() =>
            {
                if (vm.PrinterName != selectedPrinter) return;
                var paper = vm.PrintPaperSize;
                vm.PrintPaperSizes.Clear();
                vm.PrintPaperSizes.Add("auto");
                foreach (var name in names) vm.PrintPaperSizes.Add(name);
                vm.PrintPaperSize = vm.PrintPaperSizes.Contains(paper) ? paper : "auto";
            });
        }
        catch (Exception ex) { Log.Error("PrintService: " + ex.Message); }
    }
    private static void FillSetups<TSettings>(Document doc, ICollection<string> target) where TSettings : Element
    {
        try
        {
            target.Clear();
            var setups = new FilteredElementCollector(doc).OfClass(typeof(TSettings)).Cast<TSettings>();
            foreach (var setup in setups.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
                target.Add(setup.Name);
        }
        catch (Exception ex)
        {
            Log.Error($"PrintService: не удалось получить наборы настроек {typeof(TSettings).Name}: " + ex.Message);
        }
    }

    private static void LoadSheets(Document doc, BatchPrintViewModel vm)
    {
        var sheets = new FilteredElementCollector(doc)
            .OfClass(typeof(ViewSheet))
            .Cast<ViewSheet>()
            .Where(s => !s.IsPlaceholder && s.CanBePrinted)
            .OrderBy(s => s.SheetNumber, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var titleblocks = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_TitleBlocks)
            .OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>().GroupBy(tb => tb.OwnerViewId)
            .ToDictionary(group => group.Key, group => group.ToList());
        var rows = new List<SheetRow>();
        var paramValues = new List<KeyValuePair<string, string>>();
        var paramNames = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var sheet in sheets)
        {
            var id = Ids.GetValue(sheet.Id);
            rows.Add(new SheetRow
            {
                Id = id,
                Number = sheet.SheetNumber,
                Name = sheet.Name,
                Revision = PrintExportEngine.GetCurrentRevision(doc, sheet)?.RevisionNumber ?? "",
                Size = titleblocks.TryGetValue(sheet.Id, out var blocks) ? PrintExportEngine.DetectSheetSize(blocks) : ""
            });

            foreach (Parameter p in sheet.Parameters)
            {
                if (string.IsNullOrEmpty(p.Definition?.Name))
                    continue;

                paramNames.Add(p.Definition.Name);
                var value = ParamText(p);
                if (value != null)
                    paramValues.Add(new KeyValuePair<string, string>(p.Definition.Name + "|" + id, value));
            }
        }

        try
        {
            var sets = new FilteredElementCollector(doc).OfClass(typeof(ViewSheetSet)).Cast<ViewSheetSet>();
            foreach (var set in sets)
            {
                foreach (View view in set.Views)
                {
                    if (view is ViewSheet sheet && !sheet.IsPlaceholder && sheet.CanBePrinted)
                        paramValues.Add(new KeyValuePair<string, string>(
                            "$set$" + set.Name + "|" + Ids.GetValue(sheet.Id), ""));
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("PrintService: не удалось прочитать наборы листов: " + ex.Message);
        }

        vm.SetParamValues(paramValues);
        var filterParameter = vm.FilterParameter;
        vm.SheetParameters.Clear();
        foreach (var name in paramNames)
            vm.SheetParameters.Add(name);
        if (vm.SheetParameters.Contains(filterParameter)) vm.FilterParameter = filterParameter;

        vm.SetSheets(rows);
    }

    private static string ParamText(Parameter p)
    {
        try
        {
            if (!p.HasValue)
                return null;
            switch (p.StorageType)
            {
                case StorageType.String:
                    return p.AsString();
                case StorageType.Double:
                case StorageType.Integer:
                case StorageType.ElementId:
                    return p.AsValueString();
                default:
                    return null;
            }
        }
        catch
        {
            return null;
        }
    }

    // ---------- Печать / экспорт ----------

    private static void Start(UIApplication ui, BatchPrintSettings settings, BatchPrintViewModel vm)
    {
        var doc = ui.ActiveUIDocument?.Document;
        if (doc == null)
        {
            vm.Status = Loc.Get("Status_NoDocument");
            return;
        }

        var selected = vm.Sheets.Where(s => s.Checked).ToList();
        if (selected.Count == 0)
        {
            vm.Status = Loc.Get("Print_NoSheetsSelected");
            return;
        }

        if (!settings.PrintEnabled && settings.Formats.Count == 0)
        {
            vm.Status = Loc.Get("Print_SelectFormatHint");
            return;
        }

        if (settings.PrintEnabled && string.IsNullOrWhiteSpace(settings.PrinterName))
        {
            vm.Status = "Выберите принтер.";
            return;
        }
        var writesFiles = settings.Formats.Count > 0 || (settings.PrintEnabled && settings.PrintToFile);
        try
        {
            if (writesFiles) Directory.CreateDirectory(settings.OutputDir);
        }
        catch (Exception ex)
        {
            vm.Status = Loc.Get("Error_CannotCreateOutputDir") + ex.Message;
            return;
        }

        var sheets = selected
            .Select(r => doc.GetElement(Ids.Of(r.Id)) as ViewSheet)
            .Where(s => s != null)
            .ToList();

        if (sheets.Count == 0)
        {
            vm.Status = Loc.Get("Print_SelectedSheetsMissing");
            return;
        }

        var formats = settings.Formats.Where(f => !string.IsNullOrWhiteSpace(f)).ToList();
        var combinedFormats = settings.Combine
            ? formats.Where(CombineFormats.Contains).ToList()
            : new List<string>();
        var singleFormats = formats.Except(combinedFormats).ToList();

        var total = sheets.Count * (singleFormats.Count + (settings.PrintEnabled ? 1 : 0)) + combinedFormats.Count;
        var done = 0;

        vm.Busy = true;
        vm.ReportProgress(0, total, Loc.Get("Print_Processing"));
        Pump();
        vm.Report.Clear();
        try
        {
            // Объединённые файлы (весь комплект в одном файле)
            foreach (var format in combinedFormats)
            {
                if (vm.CancellationRequested) break;
                try
                {
                    var viewSet = new ViewSet();
                    foreach (var sheet in sheets)
                        viewSet.Insert(sheet);

                    var common = PrintExportEngine.BuildCommonValues(doc);
                    var dir = TargetDir(settings.OutputDir, settings.SubfolderTemplate, common, null);
                    if (settings.GroupByFormat) dir = Path.Combine(dir, format);
                    Directory.CreateDirectory(dir);
                    var name = PrintExportEngine.RenderName(settings.FileTemplate, common, null);
                    var path = PrintExportEngine.ExportCombined(doc, viewSet, format, settings,
                        Path.Combine(dir, name));

                    vm.AddReportRow(Loc.Format("Print_SheetsCount", sheets.Count), format, Loc.Get("Common_Ok"), path);
                }
                catch (Exception ex)
                {
                    Log.Error($"PrintService: объединённый экспорт {format}: " + ex);
                    vm.AddReportRow(Loc.Format("Print_SheetsCount", sheets.Count), format, Loc.Get("Common_Error"), ex.Message);
                }
                finally
                {
                    done++;
                    vm.ReportProgress(done, total, Loc.Format("Print_CombinedFileDone", format)); Pump();
                }
            }

            // По одному файлу на лист
            foreach (var sheet in sheets)
            {
                if (vm.CancellationRequested) break;
                var values = PrintExportEngine.BuildValues(doc, sheet);
                var dir = writesFiles ? TargetDir(settings.OutputDir, settings.SubfolderTemplate, values, sheet) : null;
                if (writesFiles) Directory.CreateDirectory(dir);
                var name = PrintExportEngine.RenderName(settings.FileTemplate, values, sheet);
                var label = $"{sheet.SheetNumber} {sheet.Name}";

                foreach (var format in singleFormats)
                {
                    if (vm.CancellationRequested) break;
                    try
                    {
                        var formatDir = settings.GroupByFormat ? Path.Combine(dir, format) : dir;
                        Directory.CreateDirectory(formatDir);
                        var path = PrintExportEngine.ExportSheet(doc, sheet, format, settings,
                            Path.Combine(formatDir, name));
                        vm.AddReportRow(label, format, Loc.Get("Common_Ok"), path);
                    }
                    catch (Exception ex)
                    {
                        Log.Error($"PrintService: {format} для листа {label}: " + ex);
                        vm.AddReportRow(label, format, Loc.Get("Common_Error"), ex.Message);
                    }
                    finally
                    {
                        done++;
                        vm.ReportProgress(done, total, Loc.Format("Print_FormatSheetDone", label, format)); Pump();
                    }
                }

                if (settings.PrintEnabled && !vm.CancellationRequested)
                {
                    try
                    {
                        var printValues = new Dictionary<string, string>(values) { ["$dir"] = dir };
                        PrintExportEngine.PrintSheet(doc, sheet, settings, printValues);
                        vm.AddReportRow(label, Loc.Get("Common_Print"), Loc.Get("Common_Ok"), settings.PrinterName ?? "");
                    }
                    catch (Exception ex)
                    {
                        Log.Error($"PrintService: печать листа {label}: " + ex);
                        vm.AddReportRow(label, Loc.Get("Common_Print"), Loc.Get("Common_Error"), ex.Message);
                    }
                    finally
                    {
                        done++;
                        vm.ReportProgress(done, total, Loc.Format("Print_PrintSheetDone", label)); Pump();
                    }
                }
            }

            vm.ReportProgress(done, total, vm.CancellationRequested
                ? $"Остановлено. Выполнено операций: {done} из {total}."
                : Loc.Format("Print_CompletedSummary", sheets.Count, done, vm.Report.Count(r => r.Status == Loc.Get("Common_Error"))));

            if (settings.OpenAfter && writesFiles)
                Process.Start(new ProcessStartInfo { FileName = settings.OutputDir, UseShellExecute = true });
        }
        finally
        {
            vm.Busy = false;
        }
    }

    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static string TargetDir(string outputDir, string subfolderTemplate,
        IDictionary<string, string> values, ViewSheet sheet)
    {
        if (string.IsNullOrWhiteSpace(subfolderTemplate))
            return outputDir;

        var sub = PrintExportEngine.RenderName(subfolderTemplate, values, sheet);
        return string.IsNullOrEmpty(sub) ? outputDir : Path.Combine(outputDir, sub);
    }
}
