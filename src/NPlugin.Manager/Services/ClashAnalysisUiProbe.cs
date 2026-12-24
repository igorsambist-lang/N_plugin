using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NPlugin.Core;
using NPlugin.Core.ClashAnalysis;
using NPlugin.Core.Coordination;
using NPlugin.Manager.ViewModels;
using NPlugin.Manager.Views;

namespace NPlugin.Manager.Services;

public sealed class ClashAnalysisUiProbeResult
{
    public int ResultCount { get; set; }
    public int PageSize { get; set; }
    public int FirstPageRows { get; set; }
    public int NextPageRows { get; set; }
    public int SnapshotResultsRetained { get; set; }
    public long SetupMilliseconds { get; set; }
    public long VmLoadMilliseconds { get; set; }
    public long NextPageMilliseconds { get; set; }
    public long RenderMilliseconds { get; set; }
    public long ManagedBytesBeforeVm { get; set; }
    public long ManagedBytesWithVm { get; set; }
    public long ManagedBytesAfterRender { get; set; }
    public string FirstResultId { get; set; } = "";
    public string NextPageFirstResultId { get; set; } = "";
    public string ImagePath { get; set; } = "";
    public string Notes { get; set; } = "Synthetic linked WPF probe; single run; no SLA; no Autodesk calls.";
}

public static class ClashAnalysisUiProbe
{
    public static ClashAnalysisUiProbeResult Run(int count, string imagePath)
    {
        if (count < 200) throw new ArgumentOutOfRangeException(nameof(count), "Probe требует минимум 200 записей.");
        if (string.IsNullOrWhiteSpace(imagePath)) throw new ArgumentNullException(nameof(imagePath));
        var root = Path.Combine(Path.GetTempPath(), "NPluginUiProbe_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        ClashAnalysisViewModel vm = null;
        ClashAnalysisWindow window = null;
        try
        {
            var watch = Stopwatch.StartNew();
            var task = new CoordinationTask
            {
                TaskId = "TASK1",
                ProjectId = "P1",
                ReportsRoot = root,
                WorkingNwfPath = Path.Combine(root, "working.nwf"),
            };
            File.WriteAllText(task.WorkingNwfPath, "synthetic-nwf");
            var source = new ClashRunSnapshot
            {
                ProjectId = task.ProjectId,
                TaskId = task.TaskId,
                RunId = "R1",
                IsComplete = true,
                StartedAtUtc = DateTime.UtcNow.AddMinutes(-1),
                FinishedAtUtc = DateTime.UtcNow,
            };
            new RunHistoryStore(root).Write(source, "{}", new Dictionary<string, string>());
            var snapshot = Snapshot(count);
            var store = new ClashAnalysisStore(root);
            store.Create(snapshot, PriorityPolicyResolver.DefaultProfile(), "{}", "");
            snapshot = null;
            watch.Stop();
            var setupMilliseconds = watch.ElapsedMilliseconds;
            var before = GC.GetTotalMemory(true);
            var tasks = new CoordinationTaskStore(Path.Combine(root, "tasks.json"));
            var runs = new ClashAnalysisRunService(tasks);

            watch.Restart();
            vm = new ClashAnalysisViewModel(task, tasks, runs) { PageSize = 100 };
            watch.Stop();
            var result = new ClashAnalysisUiProbeResult
            {
                ResultCount = count,
                PageSize = vm.PageSize,
                FirstPageRows = vm.Results.Count,
                SnapshotResultsRetained = vm.Snapshot.Results.Count,
                SetupMilliseconds = setupMilliseconds,
                VmLoadMilliseconds = watch.ElapsedMilliseconds,
                ManagedBytesBeforeVm = before,
                FirstResultId = vm.Results[0].ResultId,
            };
            result.ManagedBytesWithVm = GC.GetTotalMemory(true);
            if (vm.Snapshot.Results.Count != 0 || vm.Results.Count != 100 || vm.FilteredResultCount != count)
                throw new InvalidDataException("Linked VM не сохранила ожидаемую страницу/index.");

            watch.Restart();
            vm.NextPageCommand.Execute(null);
            watch.Stop();
            result.NextPageMilliseconds = watch.ElapsedMilliseconds;
            result.NextPageRows = vm.Results.Count;
            result.NextPageFirstResultId = vm.Results[0].ResultId;
            if (result.NextPageFirstResultId == result.FirstResultId) throw new InvalidDataException("Следующая страница не изменила записи.");

            window = new ClashAnalysisWindow(task, tasks, vm);
            window.Show();
            window.UpdateLayout();
            watch.Restart();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Render);
            var bitmap = new RenderTargetBitmap(1400, 860, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(window);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(imagePath)));
            using (var stream = File.Create(imagePath)) new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } }.Save(stream);
            watch.Stop();
            result.RenderMilliseconds = watch.ElapsedMilliseconds;
            result.ManagedBytesAfterRender = GC.GetTotalMemory(true);
            result.ImagePath = Path.GetFullPath(imagePath);
            if (new FileInfo(imagePath).Length < 1000) throw new InvalidDataException("WPF render probe создал пустой PNG.");
            return result;
        }
        finally
        {
            if (window != null) window.Close();
            else vm?.Dispose();
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static ClashAnalysisSnapshot Snapshot(int count)
    {
        var snapshot = new ClashAnalysisSnapshot
        {
            Manifest = new ClashAnalysisRunManifest
            {
                ProjectId = "P1",
                ClashTaskId = "TASK1",
                SourceRunId = "R1",
                AnalysisRunId = "A1",
                State = ClashAnalysisState.ReadyForReview,
                PublicationAllowed = true,
                ResultCount = count,
            },
            Groups = new List<AnalyticalGroup> { new AnalyticalGroup { GroupId = "G1", DisplayName = "Synthetic", ResultIds = new List<string>() } },
        };
        for (var index = 0; index < count; index++) snapshot.Results.Add(Result(index));
        snapshot.Groups[0].ResultIds = snapshot.Results.Select(item => item.ResultId).ToList();
        return snapshot;
    }

    private static AnalyticalResult Result(int index)
    {
        var id = "C" + index.ToString("D6");
        return new AnalyticalResult
        {
            ResultId = id,
            AnalyticalGroupId = "G1",
            Record = new ClashRecord
            {
                Source = new ClashResultRecord { ProjectId = "P1", RunId = "R1", ResultId = id, TestId = "T1", Kind = ClashKind.Hard },
                ElementA = new ClashElementAnalysis { Identity = new ClashElementIdentity { ModelId = "M1", UniqueId = "A" + id, DisplayName = "Duct " + id } },
                ElementB = new ClashElementAnalysis { Identity = new ClashElementIdentity { ModelId = "M2", UniqueId = "B" + id, DisplayName = "Beam " + id } },
                PointMillimeters = new ClashPointMillimeters { X = index, Y = 0, Z = 3000 },
            },
            Assessment = new ClashAssessment
            {
                Classification = ClashClassification.NeedsReview,
                Severity = ClashSeverity.Unrated,
                Disposition = ClashDisposition.InsufficientData,
            },
        };
    }
}
