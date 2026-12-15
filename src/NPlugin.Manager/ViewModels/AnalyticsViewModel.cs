using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using Microsoft.Win32;
using NPlugin.Core;
using NPlugin.Core.Analytics;
using NPlugin.UI.Infrastructure;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Manager.ViewModels;

public sealed class AnalyticsPeriodOption
{
    public int Days { get; }
    public string Title { get; }

    public AnalyticsPeriodOption(int days, string title)
    {
        Days = days;
        Title = title;
    }

    public override string ToString() => Title;
}

public sealed class CommandAnalyticsRow
{
    public string Command { get; set; } = "";
    public int Launches { get; set; }
    public int FailedLaunches { get; set; }
    public double ErrorRatePercent { get; set; }
    public string ErrorRateText => ErrorRatePercent.ToString("0.0") + " %";
    public string AvgDurationText => AvgDurationMs < 1000 ? AvgDurationMs + " мс" : (AvgDurationMs / 1000.0).ToString("0.0") + " с";
    public long AvgDurationMs { get; set; }
}

public sealed class AnalyticsViewModel : ViewModelBase
{
    private AnalyticsPeriodOption _selectedPeriod;
    private int _totalLaunches;
    private string _errorRateText = "0,0 %";
    private int _committedTransactions;
    private int _rolledBackTransactions;
    private int _cancellations;
    private int _uniqueModels;
    private string _status = "";

    public ObservableCollection<AnalyticsPeriodOption> PeriodOptions { get; } = new ObservableCollection<AnalyticsPeriodOption>();
    public ObservableCollection<CommandAnalyticsRow> CommandRows { get; } = new ObservableCollection<CommandAnalyticsRow>();

    public AnalyticsPeriodOption SelectedPeriod
    {
        get => _selectedPeriod;
        set
        {
            if (SetProperty(ref _selectedPeriod, value))
                Refresh();
        }
    }

    public int TotalLaunches
    {
        get => _totalLaunches;
        private set => SetProperty(ref _totalLaunches, value);
    }

    public string ErrorRateText
    {
        get => _errorRateText;
        private set => SetProperty(ref _errorRateText, value);
    }

    public int CommittedTransactions
    {
        get => _committedTransactions;
        private set => SetProperty(ref _committedTransactions, value);
    }

    public int RolledBackTransactions
    {
        get => _rolledBackTransactions;
        private set => SetProperty(ref _rolledBackTransactions, value);
    }

    public int Cancellations
    {
        get => _cancellations;
        private set => SetProperty(ref _cancellations, value);
    }

    public int UniqueModels
    {
        get => _uniqueModels;
        private set => SetProperty(ref _uniqueModels, value);
    }

    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    public string DefinitionsText => Loc.Get("Analytics_Definitions");

    public RelayCommand RefreshCommand { get; }
    public RelayCommand ExportReportCommand { get; }

    public AnalyticsViewModel()
    {
        RebuildPeriods();
        RefreshCommand = new RelayCommand(_ => Refresh());
        ExportReportCommand = new RelayCommand(_ => ExportReport());
        Refresh();
    }

    public void RefreshTexts()
    {
        var days = SelectedPeriod?.Days ?? 7;
        RebuildPeriods(days);
        OnPropertyChanged(nameof(DefinitionsText));
        Refresh();
    }

    public (DateTime fromUtc, DateTime toUtc) GetPeriod()
    {
        var days = SelectedPeriod?.Days ?? 7;
        var now = DateTime.UtcNow;
        if (days <= 1)
        {
            var today = DateTime.Today;
            return (today.ToUniversalTime(), now);
        }

        return (now.AddDays(-days), now);
    }

    public void Refresh()
    {
        var (fromUtc, toUtc) = GetPeriod();
        var summary = AnalyticsStore.Default.Query(fromUtc, toUtc);
        TotalLaunches = summary.TotalLaunches;
        ErrorRateText = summary.ErrorRatePercent.ToString("0.0") + " %";
        CommittedTransactions = summary.CommittedTransactions;
        RolledBackTransactions = summary.RolledBackTransactions;
        Cancellations = summary.Cancellations;
        UniqueModels = summary.UniqueModels;

        CommandRows.Clear();
        foreach (var cmd in summary.Commands)
        {
            CommandRows.Add(new CommandAnalyticsRow
            {
                Command = cmd.Command,
                Launches = cmd.Launches,
                FailedLaunches = cmd.FailedLaunches,
                ErrorRatePercent = cmd.ErrorRatePercent,
                AvgDurationMs = cmd.AvgDurationMs,
            });
        }

        Status = Loc.Format("Analytics_Updated", DateTime.Now.ToString("HH:mm:ss"));
    }

    private void ExportReport()
    {
        var (fromUtc, toUtc) = GetPeriod();
        var dialog = new SaveFileDialog
        {
            Filter = "JSON (*.json)|*.json",
            FileName = $"NPlugin-analytics-{DateTime.Now:yyyyMMdd-HHmm}.json",
            Title = Loc.Get("Analytics_ExportReport"),
        };
        if (dialog.ShowDialog() != true)
            return;

        try
        {
            var version = LocalVersion.Read(Paths.VersionPath) ?? "";
            var report = AnalyticsStore.Default.BuildSanitizedReport(fromUtc, toUtc, version);
            File.WriteAllText(dialog.FileName, Json.Serialize(report));
            Status = Loc.Get("Analytics_ReportSaved") + dialog.FileName;
        }
        catch (Exception ex)
        {
            Status = Loc.Get("Common_ErrorPrefix") + ex.Message;
        }
    }

    private void RebuildPeriods(int? selectDays = null)
    {
        PeriodOptions.Clear();
        PeriodOptions.Add(new AnalyticsPeriodOption(1, Loc.Get("Analytics_PeriodToday")));
        PeriodOptions.Add(new AnalyticsPeriodOption(7, Loc.Get("Analytics_Period7Days")));
        PeriodOptions.Add(new AnalyticsPeriodOption(30, Loc.Get("Analytics_Period30Days")));
        _selectedPeriod = PeriodOptions.FirstOrDefault(p => p.Days == (selectDays ?? 7)) ?? PeriodOptions[1];
        OnPropertyChanged(nameof(SelectedPeriod));
    }
}
