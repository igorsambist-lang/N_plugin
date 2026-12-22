using System;
using System.IO;
using NPlugin.Core.Coordination;
using Xunit;

namespace NPlugin.Core.Tests;

public class CoordinationTaskStoreTests
{
    [Fact]
    public void Clone_ResetsWorkingArtifactsAndRunState()
    {
        var root = Path.Combine(Path.GetTempPath(), "NPluginTaskStore_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new CoordinationTaskStore(Path.Combine(root, "tasks.json"));
            var original = new CoordinationTask
            {
                ProjectId = "P1",
                WorkingNwfPath = Path.Combine(root, "original.nwf"),
                NwdPath = Path.Combine(root, "original.nwd"),
                LastRunId = "R1",
                State = CoordinationTaskState.Completed,
                ResultSummary = "done",
            };
            store.Save(original);

            var clone = store.Clone(original.TaskId);

            Assert.NotEqual(original.TaskId, clone.TaskId);
            Assert.Equal("", clone.WorkingNwfPath);
            Assert.Equal("", clone.NwdPath);
            Assert.Equal("", clone.LastRunId);
            Assert.Equal(CoordinationTaskState.Draft, clone.State);
            Assert.Equal(0, clone.ProgressPercent);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void Delete_УдаляетТолькоВыбраннуюЗадачу()
    {
        var root = Path.Combine(Path.GetTempPath(), "NPluginTaskStore_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new CoordinationTaskStore(Path.Combine(root, "tasks.json"));
            var first = new CoordinationTask { ProjectId = "P1", Name = "Первая" };
            var second = new CoordinationTask { ProjectId = "P2", Name = "Вторая" };
            store.Save(first);
            store.Save(second);

            store.Delete(first.TaskId);

            var remaining = Assert.Single(store.Load());
            Assert.Equal(second.TaskId, remaining.TaskId);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
    [Fact]
    public void ConcurrentStoreInstancesDoNotLoseTasks()
    {
        var root = Path.Combine(Path.GetTempPath(), "NPluginMultiStore_" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(root, "tasks.json");
            System.Threading.Tasks.Parallel.For(0, 40, index =>
            {
                new CoordinationTaskStore(path).Save(new CoordinationTask { TaskId = "Task-" + index });
            });
            Assert.Equal(40, new CoordinationTaskStore(path).Load().Count);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
