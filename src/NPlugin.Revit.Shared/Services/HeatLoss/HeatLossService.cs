using NPlugin.Infrastructure;
using NPlugin.UI.ViewModels;

namespace NPlugin.Services;

/// <summary>
/// Фасад модуля теплопотерь: связывает ViewModel с Revit API через RevitActionRunner
/// (окна живут на потоке Revit, обмен с ViewModel безопасен).
/// Этап 2: выбор модели АР/связей, размещение пространств, экспликация с записью ADSK-параметров.
/// </summary>
public class HeatLossService
{
    private readonly RevitActionRunner _runner;

    public HeatLossService(RevitActionRunner runner)
    {
        _runner = runner;
    }

    public void Attach(HeatLossViewModel vm)
    {
        var log = new SessionLog();
        var spaces = new SpaceService(vm.Profile, log, _runner);
        var modelSelection = new ModelSelectionService(vm.Profile, log);
        var constructions = new ConstructionService(vm.Profile, log);

        vm.Explication.ModelSelectionRequested += () => _runner.Run(ui => modelSelection.Run(ui, vm.Explication, spaces));
        vm.Explication.PlacementRequested += () => _runner.Run(ui => spaces.PlaceSpaces(ui, vm.Explication));
        vm.Explication.TransferRequested += () => _runner.Run(ui => spaces.TransferSpaces(ui, vm.Explication));
        vm.Explication.ReloadRequested += () => _runner.Run(ui => spaces.Sync(ui, vm.Explication));
        vm.Explication.EditCommitted += (row, field) => _runner.Run(ui => spaces.WriteBack(ui, row, field));

        vm.Constructions.AutoAnalysisRequested += () => _runner.Run(ui => constructions.AutoAnalyze(ui, vm.Constructions));
        vm.Constructions.ApprovalRequested += () => _runner.Run(ui => constructions.Approve(ui, vm.Constructions));
        vm.Constructions.PreviewRequested += () => _runner.Run(ui => constructions.Preview(ui, vm.Constructions));

        var results = new ResultsService(vm.Profile, log, _runner);
        vm.Results.ScopeOptionsRequested += () => _runner.Run(ui => results.LoadScopeOptions(ui, vm.Results));
        vm.Results.CalculateRequested += () => _runner.Run(ui => results.Calculate(ui, vm.Results));
        vm.Results.CancelRequestedHandler += () => results.Cancel(vm.Results);
        vm.Results.ShowElementRequested += id => _runner.Run(ui => results.ShowElement(ui, id));
        vm.Results.RefreshProblemsRequested += () => _runner.Run(ui => results.RefreshProblems(ui, vm.Results));
        vm.Results.ExportRequested += () => _runner.Run(ui => results.ExportExcel(ui, vm.Results));
        vm.Results.PreviewWriteRequested += () => _runner.Run(ui => results.PreviewWrite(ui, vm.Results));
        vm.Results.WriteRequested += () => _runner.Run(ui => results.WriteHeatingLoads(ui, vm.Results));
        vm.Results.SaveAndCloseRequested += () => results.SaveCurrent(vm.Results);

        results.LoadPersisted(vm.Results);
    }
}
