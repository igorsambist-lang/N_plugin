using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using NPlugin.Core;
using NPlugin.Core.ClashAnalysis;
using NPlugin.Core.Coordination;
using Xunit;
using Xunit.Abstractions;

namespace NPlugin.Core.Tests;

public class ClashAnalysisPipelinePerformanceTests
{
    private readonly ITestOutputHelper _output;
    public ClashAnalysisPipelinePerformanceTests(ITestOutputHelper output) { _output = output; }

    [Theory]
    [InlineData(1000)]
    [InlineData(10000)]
    [InlineData(50000)]
    public void FullRuleOnlyPipeline_RecordsObservedTimeMemoryAndArtifactSize(int count)
    {
        using var fixture = new PipelineFixture(count);
        var before = GC.GetTotalMemory(true);
        var watch = Stopwatch.StartNew();

        var snapshot = fixture.Run();

        watch.Stop();
        var bytes = Directory.GetFiles(fixture.Root, "*", SearchOption.AllDirectories).Sum(path => new FileInfo(path).Length);
        Assert.Equal(count, snapshot.Results.Count);
        Assert.Equal(ClashAnalysisState.ReadyForReview, snapshot.Manifest.State);
        _output.WriteLine($"full-pipeline clashes={count}; elapsedMs={watch.ElapsedMilliseconds}; managedBytes={GC.GetTotalMemory(false) - before}; artifactBytes={bytes}; single-run; no SLA");
        foreach (var file in Directory.GetFiles(fixture.Root, "*", SearchOption.AllDirectories).Select(path => new FileInfo(path)).OrderByDescending(file => file.Length).Take(8))
            _output.WriteLine($"artifact {file.Name}: {file.Length}");
    }

    [Fact]
    public void CancellationDuringClassification_PersistsCancelledCheckpoint()
    {
        using var fixture = new PipelineFixture(10);
        using var cancellation = new CancellationTokenSource();
        var rules = new CancelAfterFirst(cancellation);
        var service = new ClashAnalysisService(fixture.Store, rules);

        Assert.Throws<OperationCanceledException>(() => fixture.Run(service, cancellation.Token));
        var manifest = Assert.Single(fixture.Store.List("P1", "R1"));
        Assert.Equal(ClashAnalysisState.Cancelled, manifest.State);
        Assert.False(manifest.PublicationAllowed);
    }

    [Fact]
    public void Resume_AfterCancellation_ReusesRunIdWithoutDuplicatesAndAuditsResume()
    {
        using var fixture = new PipelineFixture(10);
        using var cancellation = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => fixture.Run(new ClashAnalysisService(fixture.Store, new CancelAfterFirst(cancellation)), cancellation.Token));
        var cancelled = Assert.Single(fixture.Store.List("P1", "R1"));

        var resumed = fixture.Resume(cancelled.AnalysisRunId);

        Assert.Equal(cancelled.AnalysisRunId, resumed.Manifest.AnalysisRunId);
        Assert.Equal(ClashAnalysisState.ReadyForReview, resumed.Manifest.State);
        Assert.True(resumed.Manifest.PublicationAllowed);
        Assert.Equal(10, resumed.Results.Count);
        Assert.Equal(10, resumed.Results.Select(item => item.ResultId).Distinct().Count());
        Assert.Single(fixture.Store.List("P1", "R1"));
        Assert.Single(fixture.Store.Events("P1", "R1", cancelled.AnalysisRunId).Where(item => item.Kind == "Resume"));
        Assert.Throws<InvalidOperationException>(() => fixture.Resume(cancelled.AnalysisRunId));
    }

    [Fact]
    public void Resume_ChangedNwc_IsRejectedWithoutMutatingCheckpoint()
    {
        using var fixture = new PipelineFixture(10);
        using var cancellation = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => fixture.Run(new ClashAnalysisService(fixture.Store, new CancelAfterFirst(cancellation)), cancellation.Token));
        var cancelled = Assert.Single(fixture.Store.List("P1", "R1"));
        File.WriteAllText(fixture.Task.Models[0].NwcPath, "changed-nwc");

        Assert.Throws<InvalidDataException>(() => fixture.Resume(cancelled.AnalysisRunId));

        var current = Assert.Single(fixture.Store.List("P1", "R1"));
        Assert.Equal(ClashAnalysisState.Cancelled, current.State);
        Assert.Empty(fixture.Store.Events("P1", "R1", cancelled.AnalysisRunId).Where(item => item.Kind == "Resume"));
    }

    [Fact]
    public void Resume_DifferentProfile_IsRejectedBeforeExecution()
    {
        using var fixture = new PipelineFixture(10);
        using var cancellation = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => fixture.Run(new ClashAnalysisService(fixture.Store, new CancelAfterFirst(cancellation)), cancellation.Token));
        var cancelled = Assert.Single(fixture.Store.List("P1", "R1"));
        var changed = fixture.Profile;
        changed.Version++;

        Assert.Throws<InvalidDataException>(() => fixture.Resume(cancelled.AnalysisRunId, changed));

        Assert.Equal(ClashAnalysisState.Cancelled, Assert.Single(fixture.Store.List("P1", "R1")).State);
        Assert.Empty(fixture.Store.Events("P1", "R1", cancelled.AnalysisRunId).Where(item => item.Kind == "Resume"));
    }

    private sealed class CancelAfterFirst : IRuleEngine
    {
        private readonly ClashRuleEngine _inner = new ClashRuleEngine();
        private readonly CancellationTokenSource _cancellation;
        private int _calls;
        public CancelAfterFirst(CancellationTokenSource cancellation) { _cancellation = cancellation; }
        public ClashAssessment Classify(ClashRecord record, ClashAnalysisProfile profile)
        {
            var result = _inner.Classify(record, profile);
            if (++_calls == 1) _cancellation.Cancel();
            return result;
        }
    }

    private sealed class PipelineFixture : IDisposable
    {
        public PipelineFixture(int count)
        {
            Root = Path.Combine(Path.GetTempPath(), "NPluginPipeline_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            var nwc = Path.Combine(Root, "model.nwc");
            var nwf = Path.Combine(Root, "snapshot.nwf");
            File.WriteAllText(nwc, "synthetic-nwc");
            File.WriteAllText(nwf, "synthetic-nwf");
            Task = new CoordinationTask
            {
                TaskId = "TASK1",
                ProjectId = "P1",
                ReportsRoot = Root,
                LastRunId = "R1",
                Tests = new List<PlannedClashTest> { new PlannedClashTest { TestId = "T1", Kind = ClashKind.Hard, Tolerance = LinearTolerance.FromMillimeters(20) } },
                Models = new List<CoordinationModel>
                {
                    Model("M1", nwc, "ОВ"),
                    Model("M2", nwc, "КР"),
                },
            };
            Source = new ClashRunSnapshot
            {
                ProjectId = "P1",
                TaskId = "TASK1",
                RunId = "R1",
                IsComplete = true,
                StartedAtUtc = DateTime.UtcNow.AddMinutes(-1),
                FinishedAtUtc = DateTime.UtcNow,
                Tests = new List<ClashTestRunRecord> { new ClashTestRunRecord { TestId = "T1", State = "Executed", CoverageConfirmed = true } },
                Artifacts = new List<RunArtifact> { new RunArtifact { Kind = "NWF", Path = nwf } },
            };
            for (var i = 0; i < count; i++) Source.Results.Add(Result(i));
            new RunHistoryStore(Root).Write(Source, Json.Serialize(Task), new Dictionary<string, string>());
            Store = new ClashAnalysisStore(Root);
            Profile = PriorityPolicyResolver.DefaultProfile();
            Profile.MoveSearch.Enabled = false;
        }

        public string Root { get; }
        public CoordinationTask Task { get; }
        public ClashRunSnapshot Source { get; }
        public ClashAnalysisStore Store { get; }
        public ClashAnalysisProfile Profile { get; }

        public ClashAnalysisSnapshot Run(ClashAnalysisService service = null, CancellationToken cancellationToken = default) =>
            (service ?? new ClashAnalysisService(Store)).Analyze(Task, Source, Json.Serialize(Task), AnalysisInputValidator.FindSourceDirectory(Root, "P1", "R1"), Profile, cancellationToken);

        public ClashAnalysisSnapshot Resume(string analysisRunId, ClashAnalysisProfile profile = null) =>
            new ClashAnalysisService(Store).Resume(Task, Source, Json.Serialize(Task), AnalysisInputValidator.FindSourceDirectory(Root, "P1", "R1"),
                analysisRunId, profile ?? Profile, CancellationToken.None);

        public void Dispose() { if (Directory.Exists(Root)) Directory.Delete(Root, true); }

        private static CoordinationModel Model(string id, string path, string section) => new CoordinationModel
        {
            ModelId = id,
            RepresentationId = id,
            Selected = true,
            NwcPath = path,
            NwcSha256 = HexHash(path),
            SectionCode = section,
        };

        private static ClashResultRecord Result(int index) => new ClashResultRecord
        {
            ProjectId = "P1",
            RunId = "R1",
            TestId = "T1",
            ResultId = "C" + index,
            NativeGuid = Guid.NewGuid().ToString(),
            Kind = ClashKind.Hard,
            Status = NativeClashStatus.New,
            ElementA = new ClashElementIdentity { ModelId = "M1", UniqueId = "a" + index, DisplayName = "Duct" },
            ElementB = new ClashElementIdentity { ModelId = "M2", UniqueId = "b" + index, DisplayName = "Beam" },
            Point = new ClashPointMeters { X = index * 10 },
            GroupingValuesA = new Dictionary<string, string> { ["builtin:Category"] = "Воздуховоды", ["builtin:System"] = "ОВ1", ["builtin:Level"] = "L1" },
            GroupingValuesB = new Dictionary<string, string> { ["builtin:Category"] = "Балки", ["builtin:System"] = "КР", ["builtin:Level"] = "L1" },
        };

        private static string HexHash(string path)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            using (var stream = File.OpenRead(path)) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }
    }
}
