using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using NPlugin.Core.Coordination;
using NPlugin.Manager.Services;
using NPlugin.UI.Infrastructure;

namespace NPlugin.Manager.ViewModels;

public sealed class CoordinationDecisionQueueViewModel : ViewModelBase
{
    private readonly CoordinationDecisionStore _store;
    private readonly CoordinationDecisionService _service;
    private CoordinationDecision _selected;
    private string _status = "Импортируйте версионный JSON ответов инженера.";
    private string _reviewComment = "";
    private bool _busy;

    public ObservableCollection<CoordinationDecision> Decisions { get; } = new ObservableCollection<CoordinationDecision>();
    public CoordinationDecision Selected { get => _selected; set => SetProperty(ref _selected, value); }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public string ReviewComment { get => _reviewComment; set => SetProperty(ref _reviewComment, value); }
    public bool IsBusy { get => _busy; private set => SetProperty(ref _busy, value); }
    public RelayCommand ImportCommand { get; }
    public RelayCommand ConfirmCommand { get; }
    public RelayCommand RejectCommand { get; }
    public RelayCommand ClarifyCommand { get; }
    public RelayCommand RefreshCommand { get; }

    public CoordinationDecisionQueueViewModel()
    {
        _store = CoordinationDecisionStore.Default;
        _service = new CoordinationDecisionService();
        ImportCommand = new RelayCommand(_ => Import());
        ConfirmCommand = new RelayCommand(async _ => await Confirm(), _ => Selected != null && !IsBusy);
        RejectCommand = new RelayCommand(_ => Local(false), _ => Selected != null && !IsBusy);
        ClarifyCommand = new RelayCommand(_ => Local(true), _ => Selected != null && !IsBusy);
        RefreshCommand = new RelayCommand(_ => Refresh());
        Refresh();
    }

    public void Refresh()
    {
        Decisions.Clear();
        foreach (var decision in _store.Load().OrderByDescending(decision => decision.CreatedAt)) Decisions.Add(decision);
        Selected = Decisions.FirstOrDefault(decision => decision.State == "Pending" || decision.State == "Disputed") ?? Decisions.FirstOrDefault();
    }

    private void Import()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "JSON (*.json)|*.json", Multiselect = false };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var summary = _service.Import(dialog.FileName);
            Status = $"Принято: {summary.Accepted}; повторных: {summary.Repeated}; несопоставленных: {summary.Unmatched}; спорных: {summary.Disputed}.";
            Refresh();
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    private async System.Threading.Tasks.Task Confirm()
    {
        if (Selected == null) return;
        IsBusy = true;
        try
        {
            var decision = await _service.ConfirmAsync(Selected.DecisionId, Environment.UserName, CancellationToken.None);
            Status = decision.SynchronizationState == "Synchronized" ? "Статус и комментарий записаны и перечитаны в NWF." : "Не синхронизировано: " + decision.SynchronizationState;
        }
        catch (Exception ex) { Status = ex.Message; }
        finally { IsBusy = false; Refresh(); }
    }

    private void Local(bool clarify)
    {
        if (Selected == null) return;
        var decision = clarify ? _service.Clarify(Selected.DecisionId, Environment.UserName, ReviewComment) : _service.Reject(Selected.DecisionId, Environment.UserName, ReviewComment);
        Status = clarify ? "Запрошено уточнение у инженера." : "Ответ отклонён и возвращён на доработку.";
        Refresh();
        Selected = Decisions.FirstOrDefault(item => item.DecisionId == decision.DecisionId);
    }
}
