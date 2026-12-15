using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace NPlugin.Core.Analytics;

/// <summary>
/// Локальный журнал аналитики (JSONL по месяцам).
/// Запуск — завершённая команда (CommandFinished) либо зависший CommandStarted старше 24 ч (Aborted).
/// Транзакция — явно зафиксированная (Committed) или откаченная (RolledBack) транзакция плагина.
/// Уникальная модель — distinct ModelHash (SHA-256 нормализованного пути) в событиях ModelProcessed.
/// </summary>
public sealed class AnalyticsStore
{
    private static readonly TimeSpan AbandonedRunAge = TimeSpan.FromHours(24);
    private readonly string _directory;
    private readonly object _gate = new object();

    public static AnalyticsStore Default { get; } = new AnalyticsStore(Path.Combine(Paths.BaseDir, "analytics"));

    public AnalyticsStore(string directory)
    {
        _directory = directory ?? throw new ArgumentNullException(nameof(directory));
    }

    public void Record(AnalyticsEvent evt)
    {
        if (evt == null)
            return;

        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(_directory);
                var path = PathForMonth(evt.TimestampUtc);
                File.AppendAllText(path, Json.SerializeCompact(evt) + Environment.NewLine, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                Log.Warn("Analytics write failed: " + ex.Message);
            }
        }
    }

    public void CommandStarted(string command, string runId) =>
        Record(new AnalyticsEvent { EventType = AnalyticsEventTypes.CommandStarted, Command = command, RunId = runId });

    public void CommandFinished(string command, string runId, string outcome, string errorCode, long durationMs) =>
        Record(new AnalyticsEvent
        {
            EventType = AnalyticsEventTypes.CommandFinished,
            Command = command,
            RunId = runId,
            Outcome = outcome,
            ErrorCode = errorCode ?? "None",
            DurationMs = durationMs,
        });

    public void Transaction(string command, string runId, bool committed) =>
        Record(new AnalyticsEvent
        {
            EventType = committed ? AnalyticsEventTypes.TransactionCommitted : AnalyticsEventTypes.TransactionRolledBack,
            Command = command,
            RunId = runId,
            Outcome = committed ? "Committed" : "RolledBack",
        });

    public void Canceled(string command, string runId) =>
        Record(new AnalyticsEvent
        {
            EventType = AnalyticsEventTypes.OperationCanceled,
            Command = command,
            RunId = runId,
            Outcome = "Canceled",
            ErrorCode = "Canceled",
        });

    public void ModelProcessed(string command, string runId, string modelHash, string format, string outcome, string errorCode, long durationMs) =>
        Record(new AnalyticsEvent
        {
            EventType = AnalyticsEventTypes.ModelProcessed,
            Command = command,
            RunId = runId,
            ModelHash = modelHash,
            Format = format,
            Outcome = outcome,
            ErrorCode = errorCode ?? "None",
            DurationMs = durationMs,
        });

    public AnalyticsSummary Query(DateTime fromUtc, DateTime toUtc) =>
        BuildSummary(ReadEvents(fromUtc, toUtc), fromUtc, toUtc);

    public AnalyticsReport BuildSanitizedReport(DateTime fromUtc, DateTime toUtc, string pluginVersion)
    {
        var events = ReadEvents(fromUtc, toUtc);
        return new AnalyticsReport
        {
            PluginVersion = pluginVersion ?? "",
            GeneratedAtUtc = DateTime.UtcNow,
            Summary = BuildSummary(events, fromUtc, toUtc),
            Events = events.Select(Sanitize).ToList(),
        };
    }

    public List<AnalyticsEvent> ReadEvents(DateTime fromUtc, DateTime toUtc)
    {
        var result = new List<AnalyticsEvent>();
        lock (_gate)
        {
            if (!Directory.Exists(_directory))
                return result;

            for (var month = new DateTime(fromUtc.Year, fromUtc.Month, 1);
                 month <= toUtc;
                 month = month.AddMonths(1))
            {
                var path = PathForMonth(month);
                if (!File.Exists(path))
                    continue;

                foreach (var line in File.ReadLines(path, Encoding.UTF8))
                {
                    if (string.IsNullOrWhiteSpace(line))
                        continue;
                    try
                    {
                        var evt = Json.Deserialize<AnalyticsEvent>(line);
                        if (evt != null && evt.TimestampUtc >= fromUtc && evt.TimestampUtc <= toUtc)
                            result.Add(evt);
                    }
                    catch
                    {
                        // повреждённая строка журнала не должна ломать агрегацию
                    }
                }
            }
        }

        return result.OrderBy(e => e.TimestampUtc).ToList();
    }

    private static AnalyticsSummary BuildSummary(List<AnalyticsEvent> events, DateTime fromUtc, DateTime toUtc)
    {
        var finishedRuns = new HashSet<string>(
            events.Where(e => e.EventType == AnalyticsEventTypes.CommandFinished).Select(e => e.RunId),
            StringComparer.OrdinalIgnoreCase);

        var launches = events
            .Where(e => e.EventType == AnalyticsEventTypes.CommandFinished ||
                        (e.EventType == AnalyticsEventTypes.CommandStarted &&
                         !finishedRuns.Contains(e.RunId) &&
                         DateTime.UtcNow - e.TimestampUtc > AbandonedRunAge))
            .ToList();

        var canceledRuns = new HashSet<string>(
            events.Where(e => e.EventType == AnalyticsEventTypes.OperationCanceled).Select(e => e.RunId),
            StringComparer.OrdinalIgnoreCase);
        foreach (var evt in events.Where(e => e.EventType == AnalyticsEventTypes.CommandFinished && e.Outcome == "Canceled"))
            canceledRuns.Add(evt.RunId);

        var commandGroups = launches
            .GroupBy(e => string.IsNullOrEmpty(e.Command) ? "Unknown" : e.Command, StringComparer.OrdinalIgnoreCase)
            .Select(g => new CommandAnalytics
            {
                Command = g.Key,
                Launches = g.Count(),
                FailedLaunches = g.Count(e => e.EventType == AnalyticsEventTypes.CommandStarted ||
                                              e.Outcome == "Failed" ||
                                              e.Outcome == "Aborted" ||
                                              e.ErrorCode == "Aborted"),
                AvgDurationMs = (long)g.Average(e => e.DurationMs),
            })
            .OrderByDescending(c => c.Launches)
            .ThenBy(c => c.Command, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new AnalyticsSummary
        {
            FromUtc = fromUtc,
            ToUtc = toUtc,
            TotalLaunches = launches.Count,
            FailedLaunches = commandGroups.Sum(c => c.FailedLaunches),
            CommittedTransactions = events.Count(e => e.EventType == AnalyticsEventTypes.TransactionCommitted),
            RolledBackTransactions = events.Count(e => e.EventType == AnalyticsEventTypes.TransactionRolledBack),
            Cancellations = canceledRuns.Count,
            UniqueModels = events
                .Where(e => e.EventType == AnalyticsEventTypes.ModelProcessed && !string.IsNullOrEmpty(e.ModelHash))
                .Select(e => e.ModelHash)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count(),
            Commands = commandGroups,
        };
    }

    private static AnalyticsEvent Sanitize(AnalyticsEvent evt) => new AnalyticsEvent
    {
        EventId = evt.EventId,
        TimestampUtc = evt.TimestampUtc,
        EventType = evt.EventType,
        Command = evt.Command,
        RunId = evt.RunId,
        Outcome = evt.Outcome,
        ErrorCode = evt.ErrorCode,
        ModelHash = evt.ModelHash,
        Format = evt.Format,
        DurationMs = evt.DurationMs,
    };

    private string PathForMonth(DateTime timestampUtc) =>
        Path.Combine(_directory, $"events-{timestampUtc.Year:D4}{timestampUtc.Month:D2}.jsonl");
}
