using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NPlugin.Core;
using NPlugin.Core.ClashAnalysis;
using NPlugin.Core.Coordination;
using Xunit;

namespace NPlugin.Core.Tests;

public class ClashAnalysisLifecycleTests
{
    [Fact]
    public void Begin_CreatesManifestBeforeGeometryAndCompleteKeepsRunId()
    {
        using var fixture = new Fixture();
        var path = Path.Combine(fixture.Store.RunDirectory("P1", "R1", fixture.Prepared.Manifest.AnalysisRunId), "manifest.json");

        Assert.True(File.Exists(path));
        var manifest = Json.Deserialize<ClashAnalysisRunManifest>(File.ReadAllText(path));
        Assert.Equal(ClashAnalysisState.ValidatingInputs, manifest.State);
        var completed = fixture.Complete(fixture.Geometry());

        Assert.Equal(manifest.AnalysisRunId, completed.Manifest.AnalysisRunId);
        Assert.Equal(ClashAnalysisState.ReadyForReview, completed.Manifest.State);
    }

    [Fact]
    public void Complete_MoveOnly_DoesNotGenerateDogleg()
    {
        using var fixture = new Fixture();
        fixture.Profile.MoveSearch.Enabled = true;
        fixture.Profile.RerouteSearch.Enabled = false;
        fixture.Profile.AStarSearch.Enabled = false;

        var completed = fixture.Complete(fixture.Geometry());
        var candidates = completed.Results.SelectMany(item => item.Candidates).ToList();

        Assert.NotEmpty(candidates);
        Assert.All(candidates, item => Assert.Equal(ClashDisposition.Move, item.Kind));
    }

    [Fact]
    public void Complete_RerouteOnly_GeneratesDoglegWithoutMoveSearch()
    {
        using var fixture = new Fixture();
        fixture.Profile.MoveSearch.Enabled = false;
        fixture.Profile.RerouteSearch.Enabled = true;
        fixture.Profile.AStarSearch.Enabled = false;

        var completed = fixture.Complete(fixture.Geometry());

        Assert.Contains(completed.Results.SelectMany(item => item.Candidates), item => item.Kind == ClashDisposition.LocalReroute && item.CandidateId.StartsWith("REROUTE-"));
    }

    [Fact]
    public void Complete_AStarOnly_GeneratesGridWithoutMoveOrDogleg()
    {
        using var fixture = new Fixture();
        fixture.Profile.MoveSearch.Enabled = false;
        fixture.Profile.RerouteSearch.Enabled = false;
        fixture.Profile.AStarSearch.Enabled = true;

        var completed = fixture.Complete(fixture.Geometry());

        Assert.Contains(completed.Results.SelectMany(item => item.Candidates), item => item.CandidateId.StartsWith("ASTAR-"));
    }

    [Fact]
    public void FailureHelper_PersistsCancelledAndFailedSnapshots()
    {
        using var fixture = new Fixture();
        var snapshot = fixture.Prepared;

        ClashAnalysisRunFailure.Save(fixture.Store, snapshot, ClashAnalysisState.Cancelled, "cancelled by test");
        Assert.Equal(ClashAnalysisState.Cancelled, fixture.Store.Load("P1", "R1", snapshot.Manifest.AnalysisRunId).Manifest.State);
        ClashAnalysisRunFailure.Save(fixture.Store, snapshot, ClashAnalysisState.Failed, "failed by test");
        var failed = fixture.Store.Load("P1", "R1", snapshot.Manifest.AnalysisRunId);
        Assert.Equal(ClashAnalysisState.Failed, failed.Manifest.State);
        Assert.Equal("failed by test", failed.Manifest.LastError);
        Assert.False(failed.Manifest.PublicationAllowed);
    }

    private sealed class Fixture : IDisposable
    {
        public Fixture()
        {
            Root = Path.Combine(Path.GetTempPath(), "NPluginLifecycle_" + Guid.NewGuid().ToString("N"));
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
                Models = new List<CoordinationModel> { Model("M", nwc, "ОВ"), Model("S", nwc, "КР") },
            };
            var scene = ClashAnalysisGeometryTests.Scene(false);
            var analytical = ClashAnalysisGeometryTests.Result(scene);
            var sourceRecord = analytical.Record.Source;
            sourceRecord.ElementA = analytical.Record.ElementA.Identity;
            sourceRecord.ElementB = analytical.Record.ElementB.Identity;
            sourceRecord.GroupingValuesA["builtin:Category"] = analytical.Record.ElementA.Category;
            sourceRecord.GroupingValuesA["builtin:System"] = analytical.Record.ElementA.System;
            sourceRecord.GroupingValuesB["builtin:Category"] = analytical.Record.ElementB.Category;
            sourceRecord.GroupingValuesB["builtin:System"] = analytical.Record.ElementB.System;
            sourceRecord.ProjectId = "P1";
            sourceRecord.RunId = "R1";
            sourceRecord.TestId = "T1";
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
                Results = new List<ClashResultRecord> { sourceRecord },
            };
            ConfigurationJson = Json.Serialize(Task);
            new RunHistoryStore(Root).Write(Source, ConfigurationJson, new Dictionary<string, string>());
            Store = new ClashAnalysisStore(Root);
            Profile = ClashAnalysisGeometryTests.Profile();
            var directory = AnalysisInputValidator.FindSourceDirectory(Root, "P1", "R1");
            Prepared = new ClashAnalysisService(Store).Begin(Task, Source, ConfigurationJson, directory, Profile, out var validation);
            Validation = validation;
            SourceDirectory = directory;
        }

        public string Root { get; }
        public CoordinationTask Task { get; }
        public ClashRunSnapshot Source { get; }
        public ClashAnalysisStore Store { get; }
        public ClashAnalysisProfile Profile { get; }
        public ClashAnalysisSnapshot Prepared { get; }
        public AnalysisInputValidation Validation { get; }
        public string SourceDirectory { get; }
        public string ConfigurationJson { get; }

        public AnalysisGeometrySnapshot Geometry()
        {
            var geometry = ClashAnalysisGeometryTests.Scene(false);
            geometry.SourceNwfSha256 = Validation.SourceNwfSha256;
            geometry.SnapshotId = "GEO-LIFECYCLE";
            return geometry;
        }

        public ClashAnalysisSnapshot Complete(AnalysisGeometrySnapshot geometry) => new ClashAnalysisService(Store).Complete(
            Prepared, Task, Source, ConfigurationJson, SourceDirectory, Profile, Validation, CancellationToken.None, geometry);

        public void Dispose() { if (Directory.Exists(Root)) Directory.Delete(Root, true); }

        private static CoordinationModel Model(string id, string path, string section) => new CoordinationModel
        {
            ModelId = id,
            RepresentationId = id,
            Selected = true,
            NwcPath = path,
            NwcSha256 = Hash(path),
            SectionCode = section,
        };

        private static string Hash(string path)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            using (var stream = File.OpenRead(path)) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }
    }
}
