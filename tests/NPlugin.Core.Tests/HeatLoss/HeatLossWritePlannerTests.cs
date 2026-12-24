using System.Linq;
using NPlugin.Core.HeatLoss.Reporting;
using Xunit;

namespace NPlugin.Core.Tests.HeatLoss;

public class HeatLossWritePlannerTests
{
    [Fact]
    public void АктуальныйПодтверждённыйСнимок_РазрешаетОтдельноеПрименение()
    {
        var report = HeatLossReportTests.VerifiedReport();
        var preview = HeatLossWritePlanner.Create(report, report.Zones.Select(ValidState));

        Assert.True(preview.CanApply);
        Assert.Equal(report.InputRevision, preview.InputRevision);
        Assert.Equal(2, preview.Items.Count(item => item.IsIncluded));
        Assert.All(preview.Items, item => Assert.Empty(item.Issues));
        Assert.Equal(200.0, preview.Items.Single(item => item.ZoneId == "space-a").HeatingLoadW.Value);
    }

    [Theory]
    [InlineData("StaleSnapshot")]
    [InlineData("ParameterNotFound")]
    [InlineData("ParameterNotNumeric")]
    [InlineData("ParameterNotPower")]
    [InlineData("ParameterReadOnly")]
    public void ОшибкаКонкретнойЗоны_БлокируетВсюТранзакцию(string expectedIssue)
    {
        var report = HeatLossReportTests.VerifiedReport();
        var states = report.Zones.Select(ValidState).ToList();
        var invalid = states[0];
        switch (expectedIssue)
        {
            case "StaleSnapshot": invalid.SourceFingerprint = "changed"; break;
            case "ParameterNotFound": invalid.ParameterExists = false; break;
            case "ParameterNotNumeric": invalid.ParameterIsNumeric = false; break;
            case "ParameterNotPower": invalid.ParameterIsPower = false; break;
            case "ParameterReadOnly": invalid.ParameterIsReadOnly = true; break;
        }

        var preview = HeatLossWritePlanner.Create(report, states);

        Assert.False(preview.CanApply);
        Assert.Contains(expectedIssue, preview.Items[0].Issues);
        Assert.Empty(preview.Items[1].Issues);
    }

    [Fact]
    public void УстаревшийИлиПредварительныйОтчёт_НеМожетПерезаписатьМощность()
    {
        var report = HeatLossReportTests.VerifiedReport();
        report.Status = HeatLossReportStatus.Preliminary;

        var preview = HeatLossWritePlanner.Create(report, report.Zones.Select(ValidState));

        Assert.False(preview.CanApply);
        Assert.Contains("ReportNotVerified", preview.Issues);
    }

    [Fact]
    public void ОтсутствующийSpaceИПовторныйZoneId_Блокируются()
    {
        var report = HeatLossReportTests.VerifiedReport();
        var states = report.Zones.Select(ValidState).Skip(1).ToList();

        var preview = HeatLossWritePlanner.Create(report, states);

        Assert.False(preview.CanApply);
        Assert.Contains("SpaceNotFound", preview.Items.Single(item => item.ZoneId == "space-a").Issues);

        report.Zones[1].ZoneId = report.Zones[0].ZoneId;
        preview = HeatLossWritePlanner.Create(report, report.Zones.Select(ValidState));
        Assert.Contains("InvalidZoneId", preview.Items[1].Issues);
    }

    [Fact]
    public void ИсключённаяЗона_НеТребуетПараметрИНеДаётПустуюОперацию()
    {
        var report = HeatLossReportTests.VerifiedReport();
        foreach (var zone in report.Zones)
            zone.Status = "Excluded";

        var preview = HeatLossWritePlanner.Create(report, Enumerable.Empty<HeatLossWriteZoneState>());

        Assert.False(preview.CanApply);
        Assert.Contains("NoWritableZones", preview.Issues);
        Assert.All(preview.Items, item => Assert.Empty(item.Issues));
    }

    private static HeatLossWriteZoneState ValidState(HeatLossZoneReport zone)
    {
        return new HeatLossWriteZoneState
        {
            ZoneId = zone.ZoneId,
            SpaceExists = true,
            SourceFingerprint = zone.SourceFingerprint,
            ParameterExists = true,
            ParameterIsNumeric = true,
            ParameterIsPower = true,
        };
    }
}
