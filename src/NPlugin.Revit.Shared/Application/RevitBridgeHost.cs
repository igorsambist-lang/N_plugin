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
            bool? nwcAvailable = null;
            if (!await RunOnRevitAsync(ui =>
            {
                docName = ui.ActiveUIDocument?.Document?.Title ?? "";
                nwcAvailable = Autodesk.Revit.DB.OptionalFunctionalityUtils.IsNavisworksExporterAvailable();
            }, TimeSpan.FromSeconds(2), cts.Token)) return;
            await RevitBridgeProtocol.WriteAsync(server, new RevitBridgeMessage
            {
                Type = "pong",
                RevitVersion = _app?.VersionNumber ?? "",
                PluginVersion = typeof(RevitBridgeHost).Assembly.GetName().Version?.ToString(3) ?? "",
                ActiveDocument = docName,
                NwcExporterAvailable = nwcAvailable,
            }, cts.Token);
            return;
        }

        if (request.Type == "views")
        {
            var response = new RevitBridgeMessage { Type = "views" };
            if (!await RunOnRevitAsync(ui =>
            {
                try { response.ViewNames = ModelExportService.ReadViewNames(ui, request.ModelPath); }
                catch (Exception ex) { response.Type = "error"; response.ErrorMessage = ex.Message; }
            }, TimeSpan.FromMinutes(2), cts.Token))
            {
                response = new RevitBridgeMessage { Type = "error", ErrorMessage = "Revit не закончил загрузку видов за две минуты." };
            }
            await RevitBridgeProtocol.WriteAsync(server, response, cts.Token);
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
                            if (exportCts.IsCancellationRequested) return;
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

    private static async System.Threading.Tasks.Task<bool> RunOnRevitAsync(Action<UIApplication> action, TimeSpan timeout, CancellationToken token)
    {
        var completion = new System.Threading.Tasks.TaskCompletionSource<bool>(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(timeout);
        using var registration = deadline.Token.Register(() => completion.TrySetResult(false));
        _runner.Run(ui =>
        {
            if (completion.Task.IsCompleted) return;
            try
            {
                action(ui);
                completion.TrySetResult(true);
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        });
        return await completion.Task.ConfigureAwait(false);
    }
}
