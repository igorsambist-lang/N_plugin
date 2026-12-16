using System;
using System.IO;
using System.Linq;
using NPlugin.Core.Coordination;
using Xunit;

namespace NPlugin.Core.Tests;

public class HeavyWorkInfrastructureTests
{
    [Fact]
    public void Queue_IsDurableFifoAndIdempotent()
    {
        var root = Path.Combine(Path.GetTempPath(), "NPluginQueueTests_" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(root, "queue.json");
        try
        {
            var queue = new HeavyWorkQueue(path, Guid.NewGuid().ToString("N"));
            var now = DateTime.UtcNow;
            var second = queue.Enqueue(new HeavyWorkItem { UniqueKey = "second", ReadyAtUtc = now.AddMinutes(2) });
            var first = queue.Enqueue(new HeavyWorkItem { UniqueKey = "first", ReadyAtUtc = now });
            var duplicate = queue.Enqueue(new HeavyWorkItem { UniqueKey = "first", ReadyAtUtc = now });

            Assert.Equal(first.JobId, duplicate.JobId);
            Assert.Null(queue.ClaimNext("owner", now.AddMinutes(-1)));
            Assert.Equal("first", queue.ClaimNext("owner", now).UniqueKey);
            Assert.Null(queue.ClaimNext("owner2", now.AddSeconds(1)));
            Assert.Equal("first", queue.ClaimNext("owner2", now.AddMinutes(3)).UniqueKey);
            Assert.Equal("second", queue.ClaimNext("owner2", now.AddMinutes(4)).UniqueKey);
            queue.Complete(first.JobId, "owner2", "Completed");

            var restored = new HeavyWorkQueue(path, "unused");
            Assert.Equal(2, restored.GetAll().Count);
            Assert.Equal("Completed", restored.GetAll().Single(item => item.UniqueKey == "first").State);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Queue_CancelQueuedPreventsExecution()
    {
        var root = Path.Combine(Path.GetTempPath(), "NPluginQueueTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var queue = new HeavyWorkQueue(Path.Combine(root, "queue.json"), Guid.NewGuid().ToString("N"));
            var item = queue.Enqueue(new HeavyWorkItem { UniqueKey = "one" });
            Assert.True(queue.Cancel(item.JobId));
            Assert.Null(queue.ClaimNext("owner", DateTime.UtcNow.AddMinutes(1)));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public async System.Threading.Tasks.Task HeavyWorkGate_AllowsNestedOwnerAndReleaseOnContinuationThread()
    {
        using (var lease = await HeavyWorkGate.AcquireAsync(System.Threading.CancellationToken.None))
        {
            using (var nested = await HeavyWorkGate.AcquireAsync(System.Threading.CancellationToken.None, lease.Token))
                Assert.NotNull(nested);
        }
        using (var next = await HeavyWorkGate.AcquireAsync(System.Threading.CancellationToken.None))
            Assert.False(string.IsNullOrWhiteSpace(next.Token));
    }

    [Fact]
    public void Schedule_ReturnsThreeRunsAndUsesConfiguredTimeZone()
    {
        var schedule = new CoordinationSchedule
        {
            Mode = "Recurring",
            StartAt = new DateTime(2026, 12, 15, 21, 30, 0),
            TimeZoneId = "UTC",
            IntervalDays = 1,
            EndAt = new DateTime(2026, 12, 20),
        };

        var runs = CoordinationScheduleCalculator.NextRuns(schedule, new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc));

        Assert.Equal(3, runs.Count);
        Assert.Equal(new DateTime(2026, 12, 15, 21, 30, 0, DateTimeKind.Utc), runs[0]);
        Assert.Equal(new DateTime(2026, 12, 16, 21, 30, 0, DateTimeKind.Utc), runs[1]);
        Assert.Equal(new DateTime(2026, 12, 17, 21, 30, 0, DateTimeKind.Utc), runs[2]);
        Assert.NotEqual(CoordinationScheduleCalculator.ScheduledUniqueKey("T", runs[0]), CoordinationScheduleCalculator.ScheduledUniqueKey("T", runs[1]));
    }

    [Fact]
    public void Schedule_MissedPolicyIsExplicit()
    {
        var scheduled = new DateTime(2026, 12, 15, 3, 0, 0, DateTimeKind.Utc);
        var started = scheduled.AddHours(2);
        var skip = new CoordinationSchedule { MissedStartPolicy = "Skip" };
        var once = new CoordinationSchedule { MissedStartPolicy = "RunOnce" };

        Assert.False(CoordinationScheduleCalculator.ShouldRunMissed(skip, scheduled, started));
        Assert.True(CoordinationScheduleCalculator.ShouldRunMissed(once, scheduled, started));
        once.LastRunAt = scheduled;
        Assert.False(CoordinationScheduleCalculator.ShouldRunMissed(once, scheduled, started));
    }
}
