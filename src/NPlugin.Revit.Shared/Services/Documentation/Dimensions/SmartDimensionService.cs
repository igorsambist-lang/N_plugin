using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using NPlugin.Core;
using NPlugin.Core.Documentation;
using NPlugin.Infrastructure;
using NPlugin.UI.ViewModels;
using NPlugin.UI.Infrastructure;
using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Services.Documentation.Dimensions;

public sealed class SmartDimensionService
{
    private readonly SmartDimensionViewModel _vm;
    private readonly RevitActionRunner _runner;
    private Document _document;

    public SmartDimensionService(RevitActionRunner runner, SmartDimensionViewModel vm)
    {
        _runner = runner;
        _vm = vm;
        vm.LoadRequested += () => _runner.Run(ui => Load(ui.ActiveUIDocument?.Document));
        vm.RunRequested += analyze => _runner.Run(ui => Execute(ui.ActiveUIDocument?.Document, analyze));
        vm.NavigateRequested += id => _runner.Run(ui => Navigate(ui, id));
    }

    private static bool Supported(View view) => view is ViewPlan && !view.IsTemplate &&
        (view.ViewType == ViewType.FloorPlan || view.ViewType == ViewType.CeilingPlan || view.ViewType == ViewType.EngineeringPlan);

    private void Load(Document doc)
    {
        if (doc == null) { _vm.Status = Loc.Get("Status_NoDocument"); return; }
        _document = doc;
        _vm.Views.Clear(); _vm.Sources.Clear(); _vm.DimensionTypes.Clear();
        foreach (var view in new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>().Where(Supported).OrderBy(v => v.Name))
            _vm.Views.Add(new TagViewRow { Id = Ids.GetValue(view.Id), Name = view.Name, IsSelected = view.Id == doc.ActiveView?.Id });
        foreach (var type in new FilteredElementCollector(doc).OfClass(typeof(DimensionType)).Cast<DimensionType>().Where(t => t.StyleType == DimensionStyleType.Linear).OrderBy(t => t.Name))
            _vm.DimensionTypes.Add(new LocalizedChoice<string>(type.Name, type.Name));
        _vm.DimensionTypes.Insert(0, new LocalizedChoice<string>(string.Empty, Loc.Get("Dimension_DefaultType")));
        var links = new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>().Where(link => link.GetLinkDocument() != null).ToList();
        foreach (var link in links)
        {
            var name = link.Name.ToUpperInvariant();
            var architecture = name.Contains("_AR") || name.Contains("_АР") || name.Contains("ARCH") || name.Contains("АРХ");
            var structure = name.Contains("_KR") || name.Contains("_КР") || name.Contains("_КЖ") || name.Contains("_ST");
            _vm.Sources.Add(new DimensionSourceRow { Id = Ids.GetValue(link.Id), Name = link.Name, Selected = architecture, Kind = architecture ? DimensionSourceKind.Architecture : structure ? DimensionSourceKind.Structure : DimensionSourceKind.OtherLink, Priority = architecture ? 10 : structure ? 20 : 40 });
        }
        _vm.Sources.Add(new DimensionSourceRow { Id = 0, Name = Loc.Get("DimensionSource_Host"), Kind = DimensionSourceKind.Host, Selected = !_vm.Sources.Any(s => s.Selected), Priority = 30 });
        _vm.Status = Loc.Get("Dimension_Ready");
    }

    private void Navigate(UIApplication ui, long id)
    {
        var document = ui.ActiveUIDocument?.Document;
        if (document == null || !document.Equals(_document) || document.GetElement(Ids.Of(id)) == null) return;
        ui.ActiveUIDocument.Selection.SetElementIds(new[] { Ids.Of(id) });
        ui.ActiveUIDocument.ShowElements(Ids.Of(id));
    }
    private void Execute(Document doc, bool analysis)
    {
        try
        {
            if (doc == null || !doc.Equals(_document)) { _vm.Status = Loc.Get("Common_RefreshList"); return; }
            var sources = _vm.Sources.Where(row => row.Selected && (row.Id == 0 || doc.GetElement(Ids.Of(row.Id)) is RevitLinkInstance)).Select(row => new DimensionSource { Link = row.Id == 0 ? null : doc.GetElement(Ids.Of(row.Id)) as RevitLinkInstance, Kind = row.Kind, Priority = row.Priority }).ToList();
            if (sources.Count == 0) { _vm.Status = Loc.Get("Dimension_SelectSource"); return; }
            var views = _vm.ActiveView ? new[] { doc.ActiveView } : _vm.Views.Where(v => v.IsSelected).Select(v => doc.GetElement(Ids.Of(v.Id)) as View).Where(v => v != null).ToArray();
            if (views.Length == 0 || views.Any(v => !Supported(v))) { _vm.Status = Loc.Get("Tag_OnlyPlans"); return; }
            if (analysis) _vm.Results.Add(Loc.Get("PlanTag_AnalysisOnly"));
            var uiUpdate = System.Diagnostics.Stopwatch.StartNew();
            var viewTimer = System.Diagnostics.Stopwatch.StartNew();
            Pump();
            var done = RunBatch(views.Cast<ViewPlan>(), _vm.Settings, sources, analysis, () => _vm.CancelRequested, (view, report) =>
            {
                if (analysis || _vm.Settings.Mode == DimensionRunMode.AddMissing || _vm.Settings.Mode == DimensionRunMode.SkipDimensioned)
                    _vm.Results.Add(view.Name + " — " + Loc.Format("Dimension_Report", report.Elements, report.Runs, report.Potential, report.Created, report.Duplicates, report.Excluded));
                else
                    _vm.Results.Add(view.Name + " — " + Loc.Get("DimensionMode_" + _vm.Settings.Mode) + ": " + report.Created + "/" + report.Elements);
                foreach (var issue in report.Issues) _vm.Results.Add(issue);
            }, (view, error) => _vm.Results.Add(view.Name + ": " + error), text => { _vm.Status = text; if (uiUpdate.ElapsedMilliseconds >= 100) { Pump(); uiUpdate.Restart(); } }, (current, maximum) =>
            {
                if (current == 0) viewTimer.Restart();
                _vm.ProgressMaximum = maximum;
                _vm.ProgressCurrent = current;
                var elapsed = viewTimer.Elapsed;
                var completedTargets = Math.Max(0, current - 1);
                var remaining = completedTargets == 0 ? "—" : TimeSpan.FromSeconds(elapsed.TotalSeconds / completedTargets * Math.Max(0, maximum - completedTargets)).ToString(@"hh\:mm\:ss");
                _vm.ProgressSummary = Loc.Format("Dimension_ProgressSummary", current, maximum, elapsed.ToString(@"hh\:mm\:ss"), remaining);
            });
            _vm.Status = _vm.CancelRequested ? Loc.Get(_vm.Settings.KeepCompletedOnCancel && !analysis ? "Dimension_StoppedSaved" : "Dimension_StoppedRolledBack") : Loc.Format("Dimension_Completed", done, views.Length);
            _vm.ActiveTab = 6;
        }
        finally { _vm.Busy = false; }
    }

    public static int RunBatch(IEnumerable<ViewPlan> views, SmartDimensionSettings settings, IReadOnlyList<DimensionSource> sources, bool analysis, Func<bool> shouldCancel, Action<ViewPlan, SmartDimensionReport> completed, Action<ViewPlan, string> failed, Action<string> progress = null, Action<int, int> progressCount = null)
    {
        var done = 0;
        foreach (var view in views)
        {
            if (shouldCancel?.Invoke() == true) break;
            try
            {
                var doc = view.Document;
                var visibleLinks = new HashSet<ElementId>(new FilteredElementCollector(doc, view.Id).OfClass(typeof(RevitLinkInstance)).ToElementIds());
                var selectedSources = sources.Where(source => source.Link == null || source.Link.GetLinkDocument() != null && visibleLinks.Contains(source.Link.Id)).ToList();
                if (selectedSources.Count == 0) { failed?.Invoke(view, Loc.Get("Dimension_SelectSource")); continue; }
                using (var batch = new TransactionGroup(doc, "N Plugin Smart Dimension — " + view.Name))
                {
                    batch.Start();
                    var report = SmartDimensionEngine.Run(view, settings, selectedSources, analysis, shouldCancel, progress, progressCount);
                    var canceled = shouldCancel?.Invoke() == true;
                    if (analysis || (canceled && !settings.KeepCompletedOnCancel)) batch.RollBack();
                    else if (batch.Assimilate() != TransactionStatus.Committed) { failed?.Invoke(view, Loc.Get("PlanTag_TransactionFailed")); continue; }
                    if (canceled)
                    {
                        if (!analysis && settings.KeepCompletedOnCancel) completed?.Invoke(view, report);
                        break;
                    }
                    completed?.Invoke(view, report);
                    done++;
                }
            }
            catch (Exception ex) { failed?.Invoke(view, ex.Message); Log.Error("SmartDimension: " + ex); }
        }
        return done;
    }

    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
}
