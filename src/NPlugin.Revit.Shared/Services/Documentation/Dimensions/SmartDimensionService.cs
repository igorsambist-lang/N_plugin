using System;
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
        vm.LoadRequested += () => _runner.Run(Load);
        vm.RunRequested += analyze => _runner.Run(ui => Execute(ui, analyze));
        vm.NavigateRequested += id => _runner.Run(ui => Navigate(ui, id));
    }

    private static bool Supported(View view) => view is ViewPlan && !view.IsTemplate &&
        (view.ViewType == ViewType.FloorPlan || view.ViewType == ViewType.CeilingPlan || view.ViewType == ViewType.EngineeringPlan);

    private void Load(UIApplication ui)
    {
        var doc = ui.ActiveUIDocument?.Document;
        if (doc == null) { _vm.Status = Loc.Get("Status_NoDocument"); return; }
        _document = doc;
        _vm.Views.Clear(); _vm.Sources.Clear(); _vm.DimensionTypes.Clear();
        foreach (var view in new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>().Where(Supported).OrderBy(v => v.Name))
            _vm.Views.Add(new TagViewRow { Id = Ids.GetValue(view.Id), Name = view.Name, IsSelected = view.Id == doc.ActiveView.Id });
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
        if (!ReferenceEquals(document, _document) || document?.GetElement(Ids.Of(id)) == null) return;
        ui.ActiveUIDocument.Selection.SetElementIds(new[] { Ids.Of(id) });
        ui.ActiveUIDocument.ShowElements(Ids.Of(id));
    }
    private void Execute(UIApplication ui, bool analysis)
    {
        try
        {
            var doc = ui.ActiveUIDocument?.Document;
            if (!ReferenceEquals(doc, _document) || doc == null) { _vm.Status = Loc.Get("Common_RefreshList"); return; }
            var sources = _vm.Sources.Where(row => row.Selected && (row.Id == 0 || doc.GetElement(Ids.Of(row.Id)) is RevitLinkInstance)).Select(row => new DimensionSource { Link = row.Id == 0 ? null : doc.GetElement(Ids.Of(row.Id)) as RevitLinkInstance, Kind = row.Kind, Priority = row.Priority }).ToList();
            if (sources.Count == 0) { _vm.Status = Loc.Get("Dimension_SelectSource"); return; }
            var views = _vm.ActiveView ? new[] { doc.ActiveView } : _vm.Views.Where(v => v.IsSelected).Select(v => doc.GetElement(Ids.Of(v.Id)) as View).Where(v => v != null).ToArray();
            if (views.Length == 0 || views.Any(v => !Supported(v))) { _vm.Status = Loc.Get("Tag_OnlyPlans"); return; }
            if (analysis) _vm.Results.Add(Loc.Get("PlanTag_AnalysisOnly"));
            var done = 0;
            foreach (var view in views.Cast<ViewPlan>())
            {
                if (_vm.CancelRequested) break;
                try
                {
                    var visibleLinks = new System.Collections.Generic.HashSet<ElementId>(new FilteredElementCollector(doc, view.Id).OfClass(typeof(RevitLinkInstance)).ToElementIds());
                    var selectedSources = sources.Where(s => s.Link == null || s.Link.GetLinkDocument() != null && visibleLinks.Contains(s.Link.Id)).ToList();
                    if (selectedSources.Count == 0) { _vm.Results.Add(view.Name + ": " + Loc.Get("Dimension_SelectSource")); done++; continue; }
                    var report = SmartDimensionEngine.Run(view, _vm.Settings, selectedSources, analysis, () => _vm.CancelRequested, text => { _vm.Status = text; Pump(); }, (current, maximum) => { _vm.ProgressMaximum = maximum; _vm.ProgressCurrent = current; });
                    _vm.Results.Add(view.Name + " — " + Loc.Format("Dimension_Report", report.Elements, report.Runs, report.Potential, report.Created, report.Duplicates, report.Excluded));
                    foreach (var issue in report.Issues) _vm.Results.Add(issue);
                }
                catch (Exception ex) { _vm.Results.Add(view.Name + ": " + ex.Message); Log.Error("SmartDimension: " + ex); }
                done++;
            }
            _vm.Status = Loc.Format("Dimension_Completed", done, views.Length);
            _vm.ActiveTab = 6;
        }
        finally { _vm.Busy = false; }
    }

    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
}
