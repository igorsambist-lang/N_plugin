using System;
using System.Diagnostics;
using NPlugin.Core.Analytics;

namespace NPlugin.Infrastructure;

/// <summary>Записывает запуск команды, её исход и транзакции в локальное хранилище аналитики.</summary>
public sealed class CommandAnalyticsScope : IDisposable
{
    private readonly AnalyticsStore _store = AnalyticsStore.Default;
    private readonly string _command;
    private readonly string _runId;
    private readonly Stopwatch _watch = Stopwatch.StartNew();
    private string _outcome = "Failed";
    private string _errorCode = "ExportFailed";

    public CommandAnalyticsScope(string command, string runId = null)
    {
        _command = command;
        _runId = string.IsNullOrWhiteSpace(runId) ? Guid.NewGuid().ToString("N") : runId;
        _store.CommandStarted(_command, _runId);
    }

    public string RunId => _runId;

    public void Succeed() => SetOutcome("Succeeded", "None");

    public void PartiallySucceeded() => SetOutcome("PartiallySucceeded", "None");

    public void SetOutcome(string outcome, string errorCode = "None")
    {
        _outcome = outcome;
        _errorCode = errorCode ?? "None";
    }

    public void Cancel()
    {
        _store.Canceled(_command, _runId);
        SetOutcome("Canceled", "Canceled");
    }

    public void Transaction(bool committed) => _store.Transaction(_command, _runId, committed);

    public void Dispose()
    {
        _store.CommandFinished(_command, _runId, _outcome, _errorCode, _watch.ElapsedMilliseconds);
    }
}
