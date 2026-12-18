using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using NPlugin.Core.Exporting;
using NPlugin.Core.Remote;
using Xunit;

namespace NPlugin.Core.Tests;

public sealed class RevitBridgeClientTests
{
    [Fact]
    public async Task ReadAsync_PreservesSuccessiveFramesInOneRead()
    {
        using var stream = new MemoryStream();
        await RevitBridgeProtocol.WriteAsync(stream, new RevitBridgeMessage { Type = "progress" }, CancellationToken.None);
        await RevitBridgeProtocol.WriteAsync(stream, new RevitBridgeMessage { Type = "result" }, CancellationToken.None);
        stream.Position = 0;

        Assert.Equal("progress", (await RevitBridgeProtocol.ReadAsync(stream, CancellationToken.None)).Type);
        Assert.Equal("result", (await RevitBridgeProtocol.ReadAsync(stream, CancellationToken.None)).Type);
        Assert.Null(await RevitBridgeProtocol.ReadAsync(stream, CancellationToken.None));
    }

    [Fact]
    public async Task ExecuteAsync_GracePeriodWaitsForRevitToFinishCanceling()
    {
        var pipeName = "NPlugin.RevitBridge.Test." + Guid.NewGuid().ToString("N");
        using var pipe = RevitBridgeProtocol.CreateServerStream(pipeName);
        using var cancellation = new CancellationTokenSource();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var request = new ExportJobRequest { JobId = "job-with-cancel-ack" };
        var client = new RevitBridgeClient(pipeName);
        var execution = client.ExecuteAsync(request, null, cancellation.Token, TimeSpan.FromSeconds(5));
        await pipe.WaitForConnectionAsync(deadline.Token);
        Assert.Equal("export", (await RevitBridgeProtocol.ReadAsync(pipe, deadline.Token)).Type);

        var cancelTask = Task.Run(cancellation.Cancel);
        Assert.Equal("cancel", (await RevitBridgeProtocol.ReadAsync(pipe, deadline.Token)).Type);
        await cancelTask.WaitAsync(deadline.Token);
        Assert.False(execution.IsCompleted);
        await RevitBridgeProtocol.WriteAsync(pipe, new RevitBridgeMessage
        {
            Type = "result",
            Result = new ExportRunResult { JobId = request.JobId, Status = ExportRunStatus.Canceled },
        }, deadline.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution.WaitAsync(deadline.Token));
    }

    [Fact]
    public async Task ExecuteAsync_ПриОтменеОтправляетCancelВМостДоЗакрытияКанала()
    {
        var pipeName = "NPlugin.RevitBridge.Test." + Guid.NewGuid().ToString("N");
        using var server = RevitBridgeProtocol.CreateServerStream(pipeName);
        var client = new RevitBridgeClient(pipeName);
        using var cancellation = new CancellationTokenSource();
        var exportReceived = new TaskCompletionSource<RevitBridgeMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelReceived = new TaskCompletionSource<RevitBridgeMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var request = new ExportJobRequest { JobId = "job-cancel-1", OutputDir = Environment.CurrentDirectory };

        var serverTask = Task.Run(async () =>
        {
            await server.WaitForConnectionAsync();
            exportReceived.SetResult(await RevitBridgeProtocol.ReadAsync(server, CancellationToken.None));
            cancelReceived.SetResult(await RevitBridgeProtocol.ReadAsync(server, CancellationToken.None));
        });

        var execution = client.ExecuteAsync(request, null, cancellation.Token);
        var export = await exportReceived.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("export", export.Type);
        Assert.Equal(request.JobId, export.JobId);

        cancellation.Cancel();
        var cancel = await cancelReceived.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("cancel", cancel.Type);
        Assert.Equal(request.JobId, cancel.JobId);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution);
        await serverTask.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
