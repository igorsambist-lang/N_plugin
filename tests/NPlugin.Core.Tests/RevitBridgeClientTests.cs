using System;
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
