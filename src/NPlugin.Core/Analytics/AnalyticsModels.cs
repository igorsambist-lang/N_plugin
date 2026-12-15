using System;
using System.Collections.Generic;
using System.Linq;

namespace NPlugin.Core.Analytics;

public static class AnalyticsEventTypes
{
    public const string CommandStarted = "CommandStarted";
    public const string CommandFinished = "CommandFinished";
    public const string TransactionCommitted = "TransactionCommitted";
    public const string TransactionRolledBack = "TransactionRolledBack";
    public const string OperationCanceled = "OperationCanceled";
    public const string ModelProcessed = "ModelProcessed";
}

public sealed class AnalyticsEvent
{
    public string EventId { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string EventType { get; set; } = "";
    public string Command { get; set; } = "";
    public string RunId { get; set; } = "";
    public string Outcome { get; set; } = "";
    public string ErrorCode { get; set; } = "None";
    public string ModelHash { get; set; } = "";
    public string Format { get; set; } = "";
    public long DurationMs { get; set; }
}

public sealed class CommandAnalytics
{
    public string Command { get; set; } = "";
    public int Launches { get; set; }
    public int FailedLaunches { get; set; }
    public double ErrorRatePercent => Launches == 0 ? 0 : Math.Round(100.0 * FailedLaunches / Launches, 1);
    public long AvgDurationMs { get; set; }
}

public sealed class AnalyticsSummary
{
    public DateTime FromUtc { get; set; }
    public DateTime ToUtc { get; set; }
    public int TotalLaunches { get; set; }
    public int FailedLaunches { get; set; }
    public double ErrorRatePercent => TotalLaunches == 0 ? 0 : Math.Round(100.0 * FailedLaunches / TotalLaunches, 1);
    public int CommittedTransactions { get; set; }
    public int RolledBackTransactions { get; set; }
    public int Cancellations { get; set; }
    public int UniqueModels { get; set; }
    public List<CommandAnalytics> Commands { get; set; } = new List<CommandAnalytics>();
}

public sealed class AnalyticsReport
{
    public string PluginVersion { get; set; } = "";
    public DateTime GeneratedAtUtc { get; set; } = DateTime.UtcNow;
    public AnalyticsSummary Summary { get; set; }
    public List<AnalyticsEvent> Events { get; set; } = new List<AnalyticsEvent>();
}
