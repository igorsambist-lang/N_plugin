using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NPlugin.Core.ClashAnalysis;
using NPlugin.Core.Coordination;
using Xunit;

namespace NPlugin.Core.Tests;

public class ClashAnalysisCompactStoreTests
{
    [Fact]
    public void LinkedSnapshot_ReconstructsRecordsAndReadsPageWithoutFullResultsInIndex()
    {
        var root = Path.Combine(Path.GetTempPath(), "NPluginCompact_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ClashAnalysisStore(root);
            store.Create(Snapshot(), PriorityPolicyResolver.DefaultProfile(), "{}", "");
            var directory = store.RunDirectory("P1", "R1", "A1");
            var indexText = File.ReadAllText(Path.Combine(directory, "snapshot.json"));
            Assert.Contains("JsonlReference", indexText);
            Assert.DoesNotContain("unique-", indexText);
            var classifications = File.ReadAllText(Path.Combine(directory, "classifications.json"));
            Assert.Contains("JsonlReference", classifications);
            Assert.DoesNotContain("unique-", classifications);
            Assert.Equal(3, File.ReadLines(Path.Combine(directory, "records.jsonl")).Count());
            Assert.Empty(store.LoadIndex("P1", "R1", "A1").Results);

            var page = store.ReadResultPage("P1", "R1", "A1", 1, 1);
            Assert.Equal(3, page.Total);
            Assert.Equal("C2", Assert.Single(page.Results).ResultId);
            var loaded = store.Load("P1", "R1", "A1");
            Assert.Equal(3, loaded.Results.Count);
            Assert.Equal("unique-2", loaded.Results[1].Record.ElementA.Identity.UniqueId);

            var index = store.LoadIndex("P1", "R1", "A1");
            index.ResultsPath = "../records.jsonl";
            File.WriteAllText(Path.Combine(directory, "snapshot.json"), Json.Serialize(index));
            Assert.Throws<InvalidDataException>(() => store.ReadResultPage("P1", "R1", "A1", 0, 1));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void ResultIndex_TracksRevisionAndSelectedReadsPreserveRequestedOrder()
    {
        var root = Path.Combine(Path.GetTempPath(), "NPluginCompact_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ClashAnalysisStore(root);
            var snapshot = Snapshot();
            snapshot.Results[0].Assessment.Severity = ClashSeverity.Critical;
            store.Create(snapshot, PriorityPolicyResolver.DefaultProfile(), "{}", "");
            snapshot.Results[0].Revision = 3;
            snapshot.Results[0].Review.State = ReviewState.Confirmed;
            snapshot.Results[0].Review.Resolution = ResolutionState.VerifiedResolved;
            snapshot.Results[0].NativeStatusAfter = NativeClashStatus.Resolved;
            store.Save(snapshot);

            var index = store.ReadResultIndex("P1", "R1", "A1");
            Assert.Equal(3, index.Count);
            Assert.Equal(3, index[0].Revision);
            Assert.Equal(ReviewState.Confirmed, index[0].ReviewState);
            Assert.True(index[0].IsResolved);
            Assert.False(index[0].IsActive);
            var selected = store.ReadResults("P1", "R1", "A1", new[] { "C3", "C1" });
            Assert.Equal(new[] { "C3", "C1" }, selected.Select(item => item.ResultId).ToArray());
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void LegacyInlineSnapshot_RemainsReadableAndPageable()
    {
        var root = Path.Combine(Path.GetTempPath(), "NPluginCompact_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ClashAnalysisStore(root);
            var directory = store.RunDirectory("P1", "R1", "A1");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "snapshot.json"), Json.Serialize(Snapshot()));

            var loaded = store.Load("P1", "R1", "A1");

            Assert.Equal(3, loaded.Results.Count);
            Assert.Empty(store.LoadIndex("P1", "R1", "A1").Results);
            Assert.Equal("C3", Assert.Single(store.ReadResultPage("P1", "R1", "A1", 2, 1).Results).ResultId);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private static ClashAnalysisSnapshot Snapshot() => new ClashAnalysisSnapshot
    {
        Manifest = new ClashAnalysisRunManifest
        {
            ProjectId = "P1",
            SourceRunId = "R1",
            AnalysisRunId = "A1",
            ResultCount = 3,
        },
        Results = new List<AnalyticalResult> { Result("C1"), Result("C2"), Result("C3") },
        Groups = new List<AnalyticalGroup> { new AnalyticalGroup { GroupId = "G1", ResultIds = new List<string> { "C1", "C2", "C3" } } },
    };

    private static AnalyticalResult Result(string id) => new AnalyticalResult
    {
        ResultId = id,
        Record = new ClashRecord
        {
            Source = new ClashResultRecord { ResultId = id, ProjectId = "P1", RunId = "R1" },
            ElementA = new ClashElementAnalysis { Identity = new ClashElementIdentity { UniqueId = "unique-" + id.Substring(1) } },
            ElementB = new ClashElementAnalysis(),
        },
    };
}
