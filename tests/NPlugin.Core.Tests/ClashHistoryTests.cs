using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NPlugin.Core.Coordination;
using Xunit;

namespace NPlugin.Core.Tests;

public class ClashHistoryTests
{
    [Fact]
    public void Compare_FixedPersistedNewAndSkippedTest()
    {
        var baseline = Run("R1", true, Test("T1"), Test("T2"), Test("T3"));
        baseline.Results.Add(Result("C1", "T1"));
        baseline.Results.Add(Result("C2", "T2"));
        baseline.Results.Add(Result("C3", "T3"));
        var current = Run("R2", true, Test("T1"), Test("T2"), Test("T3", "Skipped"));
        current.Results.Add(Result("C2", "T2"));
        current.Results.Add(Result("C4", "T2"));

        var comparison = ClashRunComparer.Compare(current, baseline);

        Assert.Equal(1, comparison.Persisted);
        Assert.Equal(1, comparison.New);
        Assert.Equal(1, comparison.Resolved);
        Assert.Equal(1, comparison.Skipped);
        Assert.Equal(0, comparison.Reappeared);
        Assert.Equal(2, comparison.Open);
    }

    [Fact]
    public void Compare_UniquePairIsIndependentOfTestAndPointCount()
    {
        var current = Run("R1", true, Test("T1"), Test("T2"));
        var first = Result("C1", "T1");
        var second = Result("C2", "T2");
        second.ElementA = first.ElementA;
        second.ElementB = first.ElementB;
        second.Point = new ClashPointMeters { X = 1 };
        current.Results.Add(first);
        current.Results.Add(second);

        var comparison = ClashRunComparer.Compare(current, null);

        Assert.Equal(2, comparison.RawResults);
        Assert.Equal(1, comparison.UniqueElementPairs);
    }

    [Fact]
    public void Compare_IncompleteRunDoesNotCloseMissingResults()
    {
        var baseline = Run("R1", true, Test("T1"));
        baseline.Results.Add(Result("C1", "T1"));
        var current = Run("R2", false, Test("T1", "Skipped"));

        var comparison = ClashRunComparer.Compare(current, baseline);

        Assert.Equal(0, comparison.Resolved);
        Assert.True(comparison.IsIncomplete);
        Assert.Equal("Проверка неполная", comparison.Evaluation);
    }

    [Fact]
    public void Compare_ReappearedAndBaseChangeAreSeparate()
    {
        var older = Run("R0", true, Test("T1"));
        older.Results.Add(Result("C5", "T1"));
        var baseline = Run("R1", true, Test("T1"));
        baseline.Results.Add(Result("C2", "T1"));
        var current = Run("R2", true, Test("T1"));
        current.Results.Add(Result("C5", "T1"));
        current.ConfigurationFingerprint = "changed";

        var comparison = ClashRunComparer.Compare(current, baseline, new[] { older });

        Assert.Equal(1, comparison.Reappeared);
        Assert.Equal(0, comparison.New);
        Assert.True(comparison.BaseChanged);
    }

    [Fact]
    public void Assessment_SwitchesAt100AndSupportsCleanLanguage()
    {
        var at100 = CoordinationAssessment.Evaluate(100, false, true, false);
        var at101 = CoordinationAssessment.Evaluate(101, false, true, false);

        Assert.NotEqual(at100.Text, at101.Text);
        Assert.DoesNotContain("сука", CoordinationAssessment.Evaluate(20, false, true, false).Text);
        Assert.Contains("чёрт возьми", CoordinationAssessment.Evaluate(20, false, true, false).Text);
        Assert.DoesNotContain("наебали", CoordinationAssessment.Evaluate(501, false, true, false).Text);
        Assert.True(CoordinationAssessment.Evaluate(0, true, false, false).CriticalWarning);
        Assert.False(CoordinationAssessment.Evaluate(20, false, false, true).IsJoke);
    }

    [Fact]
    public void HistoryStore_CommitsManifestAndRebuildsIndex()
    {
        var root = Path.Combine(Path.GetTempPath(), "NPluginHistoryTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var snapshot = Run("R1", true, Test("T1"));
            snapshot.ProjectId = "P1";
            snapshot.Groups.Add(new ClashGroupRecord { GroupId = "G1", GroupKey = "key", TestId = "T1", ResultIds = { "C1" } });
            snapshot.GroupingCriteria.Add(new GroupingCriterion { CriterionId = "level", Kind = GroupingCriterionKind.Level });
            var store = new RunHistoryStore(root, Path.Combine(root, "fallback"));

            var written = store.Write(snapshot, "{\"schemaVersion\":1}", new Dictionary<string, string> { ["journal.log"] = "ok" });
            var restored = store.RebuildIndex("P1");

            Assert.True(File.Exists(written.ManifestPath));
            Assert.False(written.PendingSynchronization);
            Assert.Single(restored);
            Assert.Equal("R1", restored[0].RunId);
            Assert.Equal("G1", Assert.Single(restored[0].Groups).GroupId);
            Assert.Equal("level", Assert.Single(restored[0].GroupingCriteria).CriterionId);
            Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(written.ManifestPath), "groups.json")));
            Assert.False(Directory.GetFiles(root, "*.tmp", SearchOption.AllDirectories).Any());
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void HistoryStore_RestoresAutomaticGroupMetadataWithoutChangingManualGroups()
    {
        var older = Run("R1", true);
        older.StartedAtUtc = DateTime.UtcNow.AddMinutes(-2);
        older.Groups.Add(new ClashGroupRecord { GroupId = "auto", GroupKey = "original", IsManualLocked = false });
        older.Groups.Add(new ClashGroupRecord { GroupId = "manual", IsManualLocked = true });
        var latest = Run("R2", true);
        latest.StartedAtUtc = DateTime.UtcNow;
        latest.Groups.Add(new ClashGroupRecord { GroupId = "auto", GroupKey = "", IsManualLocked = true });
        latest.Groups.Add(new ClashGroupRecord { GroupId = "manual", IsManualLocked = true });

        var restored = RunHistoryStore.RestoreGroupMetadata(new[] { latest, older });

        Assert.False(restored.Single(group => group.GroupId == "auto").IsManualLocked);
        Assert.Equal("original", restored.Single(group => group.GroupId == "auto").GroupKey);
        Assert.True(restored.Single(group => group.GroupId == "manual").IsManualLocked);
    }

    private static ClashRunSnapshot Run(string runId, bool complete, params ClashTestRunRecord[] tests)
    {
        return new ClashRunSnapshot
        {
            ProjectId = "P1",
            RunId = runId,
            IsComplete = complete,
            ConfigurationFingerprint = "same",
            UniqueCheckedElements = 100,
            Tests = tests.ToList(),
        };
    }

    private static ClashTestRunRecord Test(string id, string state = "Executed")
    {
        return new ClashTestRunRecord { TestId = id, State = state, CoverageConfirmed = state == "Executed", ConfigurationFingerprint = "same" };
    }

    private static ClashResultRecord Result(string id, string testId)
    {
        return new ClashResultRecord
        {
            ResultId = id,
            TestId = testId,
            Status = NativeClashStatus.New,
            ElementA = new ClashElementIdentity { UniqueId = id + "A", ModelId = "M1" },
            ElementB = new ClashElementIdentity { UniqueId = id + "B", ModelId = "M2" },
        };
    }
}
