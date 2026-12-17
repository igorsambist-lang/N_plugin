using System;
using System.Linq;
using System.Threading;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.UI;
using NPlugin.Core;
using NPlugin.Core.Exporting;
using NPlugin.Core.Remote;
using NPlugin.Infrastructure;
using NPlugin.Services;

namespace NPlugin.Application;

/// <summary>
/// Локальный мост удалённого экспорта: слушает именованный канал текущего пользователя
/// и выполняет ExportJobRequest через RevitActionRunner в потоке Revit.
/// </summary>
public static class RevitBridgeHost
{
    private static RevitActionRunner _runner;
    private static ControlledApplication _app;
    private static Thread _thread;
    private static volatile bool _stopped;

    public static void Start(RevitActionRunner runner, ControlledApplication app)
    {
        if (_thread != null)
            return;

        _runner = runner;
        _app = app;
        _stopped = false;
        _thread = new Thread(ListenLoop)
        {
            IsBackground = true,
            Name = "NPluginRevitBridge",
        };
        _thread.Start();
        Log.Info("RevitBridgeHost started on pipe " + RevitBridgeProtocol.PipeName);
    }

    public static void Stop()
    {
        _stopped = true;
    }

    private static void ListenLoop()
    {
        while (!_stopped)
        {
            try
            {
                using (var server = RevitBridgeProtocol.CreateServerStream())
                {
                    server.WaitForConnection();
                    HandleClientAsync(server).GetAwaiter().GetResult();
                }
            }
            catch (Exception ex)
            {
                if (!_stopped)
                    Log.Warn("RevitBridgeHost loop: " + ex.Message);
                Thread.Sleep(500);
            }
        }
    }

    private static async System.Threading.Tasks.Task HandleClientAsync(System.IO.Pipes.NamedPipeServerStream server)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(30));
        var request = await RevitBridgeProtocol.ReadAsync(server, cts.Token);
        if (request == null)
            return;

        var expectedToken = RevitBridgeProtocol.GetOrCreateToken();
        if (!string.IsNullOrEmpty(expectedToken) && request.Token != expectedToken)
        {
            await RevitBridgeProtocol.WriteAsync(server, new RevitBridgeMessage
            {
                Type = "error",
                ErrorCode = "UnauthorizedModel",
                ErrorMessage = "Invalid bridge token.",
            }, cts.Token);
            return;
        }

        if (request.Type == "ping")
        {
            var docName = "";
            RunOnRevit(ui => { docName = ui.ActiveUIDocument?.Document?.Title ?? ""; });
            await RevitBridgeProtocol.WriteAsync(server, new RevitBridgeMessage
            {
                Type = "pong",
                RevitVersion = _app?.VersionNumber ?? "",
                PluginVersion = typeof(RevitBridgeHost).Assembly.GetName().Version?.ToString(3) ?? "",
                ActiveDocument = docName,
            }, cts.Token);
            return;
        }

        if (request.Type != "export" || request.Request == null)
        {
            await RevitBridgeProtocol.WriteAsync(server, new RevitBridgeMessage
            {
                Type = "error",
                ErrorCode = "InvalidFormat",
                ErrorMessage = "Unsupported bridge message.",
            }, cts.Token);
            return;
        }

        using var exportCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
        var cancellationMonitor = MonitorCancellationAsync(server, request.Request.JobId, exportCts);
        try
        {
            var job = request.Request;
            var result = await System.Threading.Tasks.Task.Run(() =>
            {
                ExportRunResult runResult = null;
                Exception error = null;
                using var done = new ManualResetEventSlim(false);
                _runner.Run(ui =>
                {
                    try
                    {
                        runResult = ModelExportService.ExecuteJob(ui, job, item =>
                        {
                            RevitBridgeProtocol.WriteAsync(server, new RevitBridgeMessage
                            {
                                Type = "progress",
                                Item = item,
                            }, CancellationToken.None).GetAwaiter().GetResult();
                        }, exportCts.Token);
                    }
                    catch (Exception ex)
                    {
                        error = ex;
                    }
                    finally
                    {
                        done.Set();
                    }
                });
                done.Wait(cts.Token);
                if (error != null)
                    throw error;
                return runResult;
            }, cts.Token);

            await RevitBridgeProtocol.WriteAsync(server, new RevitBridgeMessage
            {
                Type = "result",
                Result = result.ToSanitized(),
            }, cts.Token);
        }
        catch (Exception ex)
        {
            var code = ExportErrorClassifier.Classify(ex);
            await RevitBridgeProtocol.WriteAsync(server, new RevitBridgeMessage
            {
                Type = "error",
                ErrorCode = code.ToString(),
                ErrorMessage = ex.Message,
            }, CancellationToken.None);
        }
    }

    private static async System.Threading.Tasks.Task MonitorCancellationAsync(
        System.IO.Pipes.NamedPipeServerStream server, string jobId, CancellationTokenSource exportCancellation)
    {
        try
        {
            var message = await RevitBridgeProtocol.ReadAsync(server, CancellationToken.None);
            if (message == null || (message.Type == "cancel" &&
                (string.IsNullOrWhiteSpace(message.JobId) || string.Equals(message.JobId, jobId, StringComparison.Ordinal))))
                exportCancellation.Cancel();
        }
        catch
        {
            exportCancellation.Cancel();
        }
    }

    private static void RunOnRevit(Action<UIApplication> action)
    {
        using var done = new ManualResetEventSlim(false);
        _runner.Run(ui =>
        {
            try { action(ui); }
            finally { done.Set(); }
        });
        done.Wait(TimeSpan.FromSeconds(10));
    }
}
