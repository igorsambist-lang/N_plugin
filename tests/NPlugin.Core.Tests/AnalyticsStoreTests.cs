using System;
using System.IO;
using NPlugin.Core.Analytics;
using Xunit;

namespace NPlugin.Core.Tests;

public class AnalyticsStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nplugin_analytics_tests_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void Query_СчитаетЗапускиДолюОшибокТранзакцииОтменыИУникальныеМодели()
    {
        var store = new AnalyticsStore(_dir);
        var from = DateTime.UtcNow.AddHours(-1);
        var to = DateTime.UtcNow.AddMinutes(1);

        store.CommandStarted("ModelExport", "run-ok");
        store.ModelProcessed("ModelExport", "run-ok", "hash-a", "NWC", "Succeeded", "None", 100);
        store.CommandFinished("ModelExport", "run-ok", "Succeeded", "None", 120);

        store.CommandStarted("ModelExport", "run-partial");
        store.ModelProcessed("ModelExport", "run-partial", "hash-a", "IFC", "Failed", "FileNotFound", 50);
        store.ModelProcessed("ModelExport", "run-partial", "hash-b", "IFC", "Succeeded", "None", 200);
        store.CommandFinished("ModelExport", "run-partial", "PartiallySucceeded", "FileNotFound", 250);

        store.CommandStarted("ModelExport", "run-fail");
        store.Transaction("ModelExport", "run-fail", committed: true);
        store.Transaction("ModelExport", "run-fail", committed: false);
        store.Canceled("ModelExport", "run-fail");
        store.CommandFinished("ModelExport", "run-fail", "Failed", "OutputPathUnavailable", 80);

        store.CommandStarted("Parametrization.Run", "run-param");
        store.CommandFinished("Parametrization.Run", "run-param", "Succeeded", "None", 40);

        var summary = store.Query(from, to);
        Assert.Equal(4, summary.TotalLaunches);
        Assert.Equal(1, summary.FailedLaunches);
        Assert.Equal(25.0, summary.ErrorRatePercent);
        Assert.Equal(1, summary.CommittedTransactions);
        Assert.Equal(1, summary.RolledBackTransactions);
        Assert.Equal(1, summary.Cancellations);
        Assert.Equal(2, summary.UniqueModels);
        Assert.Equal(3, summary.Commands.Find(c => c.Command == "ModelExport").Launches);
    }

    [Fact]
    public void Query_ЗависшийЗапускСтаршеСутокСчитаетсяПрерванным()
    {
        var store = new AnalyticsStore(_dir);
        store.Record(new AnalyticsEvent
        {
            EventType = AnalyticsEventTypes.CommandStarted,
            Command = "ModelExport",
            RunId = "stale-run",
            TimestampUtc = DateTime.UtcNow.AddDays(-2),
        });

        var summary = store.Query(DateTime.UtcNow.AddDays(-3), DateTime.UtcNow.AddMinutes(1));
        Assert.Equal(1, summary.TotalLaunches);
        Assert.Equal(1, summary.FailedLaunches);
    }

    [Fact]
    public void BuildSanitizedReport_НеСодержитПутейИлиЛишнихПолей()
    {
        var store = new AnalyticsStore(_dir);
        store.CommandStarted("ModelExport", "run-1");
        store.ModelProcessed("ModelExport", "run-1", "0123456789abcdef", "NWC", "Succeeded", "None", 10);
        store.CommandFinished("ModelExport", "run-1", "Succeeded", "None", 20);

        var report = store.BuildSanitizedReport(DateTime.UtcNow.AddHours(-1), DateTime.UtcNow.AddMinutes(1), "0.16.0");
        var json = Json.Serialize(report);
        Assert.Equal(1, report.Summary.UniqueModels);
        Assert.DoesNotContain(".rvt", json);
        Assert.DoesNotContain("ModelPath", json);
        Assert.Contains("0123456789abcdef", json);
    }
}
