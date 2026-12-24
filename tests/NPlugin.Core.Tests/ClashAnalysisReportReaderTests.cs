using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NPlugin.Core.ClashAnalysis;
using NPlugin.Core.Coordination;
using Xunit;

namespace NPlugin.Core.Tests;

public class ClashAnalysisReportReaderTests
{
    [Fact]
    public void LinkedReport_ReconstructsSnapshotAndReadsOnlyRequestedPages()
    {
        var root = Path.Combine(Path.GetTempPath(), "NPluginReportReader_" + Guid.NewGuid().ToString("N"));
        var storeRoot = root;
        try
        {
            var snapshot = new ClashAnalysisSnapshot
            {
                Manifest = new ClashAnalysisRunManifest
                {
                    ProjectId = "P1",
                    SourceRunId = "R1",
                    AnalysisRunId = "A1",
                    ResultCount = 3,
                },
                Results = new List<AnalyticalResult> { Result("C1", true), Result("C2", false), Result("C3", true) },
            };
            var store = new ClashAnalysisStore(root);
            store.Create(snapshot, PriorityPolicyResolver.DefaultProfile(), "{}", "");
            root = Path.Combine(store.RunDirectory("P1", "R1", "A1"), "report");
            ClashAnalysisReportWriter.Write(snapshot, root);

            var index = Json.Deserialize<ClashAnalysisSnapshot>(File.ReadAllText(Path.Combine(root, "analysis.json")));
            Assert.Equal("JsonlReference", index.ContentMode);
            Assert.Empty(index.Results);
            Assert.False(File.Exists(Path.Combine(root, "active-results.jsonl")));
            Assert.False(File.Exists(Path.Combine(root, "master-results.jsonl")));
            Assert.Contains("JsonlSelection", File.ReadAllText(Path.Combine(root, "active.json")));

            var master = ClashAnalysisReportReader.ReadMasterPage(root, 1, 1);
            Assert.Equal(3, master.Total);
            Assert.Equal("C2", Assert.Single(master.Results).ResultId);
            var active = ClashAnalysisReportReader.ReadActivePage(root, 1, 1);
            Assert.Equal(2, active.Total);
            Assert.Equal("C3", Assert.Single(active.Results).ResultId);
            Assert.Equal(3, ClashAnalysisReportReader.Load(root).Results.Count);
            Assert.Throws<ArgumentOutOfRangeException>(() => ClashAnalysisReportReader.ReadMasterPage(root, 0, 1001));
        }
        finally { if (Directory.Exists(storeRoot)) Directory.Delete(storeRoot, true); }
    }

    [Fact]
    public void LegacyActive11_RemainsReadable()
    {
        var root = Path.Combine(Path.GetTempPath(), "NPluginReportReader_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllLines(Path.Combine(root, "active-results.jsonl"), new[] { Json.SerializeCompact(Result("C1", true)) });
            File.WriteAllText(Path.Combine(root, "active.json"), Json.Serialize(new
            {
                schemaVersion = "1.1",
                contentMode = "JsonlReference",
                resultIds = new[] { "C1" },
                resultsPath = "active-results.jsonl",
            }));

            var page = ClashAnalysisReportReader.ReadActivePage(root, 0, 100);
            Assert.Equal("C1", Assert.Single(page.Results).ResultId);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private static AnalyticalResult Result(string id, bool active) => new AnalyticalResult
    {
        ResultId = id,
        Record = new ClashRecord
        {
            Source = new ClashResultRecord { ResultId = id, ProjectId = "P1", RunId = "R1" },
            ElementA = new ClashElementAnalysis { Identity = new ClashElementIdentity { UniqueId = id + "-A" } },
            ElementB = new ClashElementAnalysis { Identity = new ClashElementIdentity { UniqueId = id + "-B" } },
        },
        Review = new CoordinatorReview
        {
            Resolution = active ? ResolutionState.Open : ResolutionState.AuthorizedException,
            SynchronizationState = active ? "" : "Synchronized",
        },
        NativeStatusAfter = active ? NativeClashStatus.New : NativeClashStatus.Approved,
    };
}
