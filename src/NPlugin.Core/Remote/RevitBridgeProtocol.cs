using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using NPlugin.Core.Exporting;
using NPlugin.Core.Manager;

namespace NPlugin.Core.Remote;

public sealed class RevitBridgeMessage
{
    public string Type { get; set; } = "";
    public string Token { get; set; } = "";
    public string JobId { get; set; } = "";
    public string RevitVersion { get; set; } = "";
    public string PluginVersion { get; set; } = "";
    public bool? NwcExporterAvailable { get; set; }
    public string ActiveDocument { get; set; } = "";
    public string ModelPath { get; set; } = "";
    public string[] ViewNames { get; set; } = Array.Empty<string>();
    public ExportJobRequest Request { get; set; }
    public ExportItemResult Item { get; set; }
    public ExportRunResult Result { get; set; }
    public string ErrorCode { get; set; } = "";
    public string ErrorMessage { get; set; } = "";
}

public static class RevitBridgeProtocol
{
    public static string PipeName =>
        "NPlugin.RevitBridge." + Environment.UserName.Replace('\\', '_').Replace('/', '_');

    public static string TokenPath => Path.Combine(Paths.BaseDir, "remote", "bridge.token");

    public static string GetOrCreateToken()
    {
        try
        {
            if (File.Exists(TokenPath))
            {
                var existing = File.ReadAllText(TokenPath).Trim();
                if (existing.Length >= 32)
                    return existing;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(TokenPath));
            var bytes = new byte[24];
            using (var rng = RandomNumberGenerator.Create())
                rng.GetBytes(bytes);
            var token = BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
            File.WriteAllText(TokenPath, token);
            return token;
        }
        catch (Exception ex)
        {
            Log.Warn("Cannot initialize bridge token: " + ex.Message);
            return "";
        }
    }

    public static NamedPipeServerStream CreateServerStream(string pipeName = null)
    {
        return new NamedPipeServerStream(
            pipeName ?? PipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous);
    }

    public static async Task WriteAsync(Stream stream, RevitBridgeMessage message, CancellationToken cancellationToken)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(Json.SerializeCompact(message) + "\n");
        await stream.WriteAsync(bytes, 0, bytes.Length, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static readonly ConditionalWeakTable<Stream, FrameReader> Readers = new ConditionalWeakTable<Stream, FrameReader>();

    public static Task<RevitBridgeMessage> ReadAsync(Stream stream, CancellationToken cancellationToken)
        => Readers.GetValue(stream, _ => new FrameReader()).ReadAsync(stream, cancellationToken);

    private sealed class FrameReader
    {
        private readonly byte[] _buffer = new byte[4096];
        private int _position;
        private int _available;

        public async Task<RevitBridgeMessage> ReadAsync(Stream stream, CancellationToken cancellationToken)
        {
            using var message = new MemoryStream();
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_position == _available)
                {
                    _available = await stream.ReadAsync(_buffer, 0, _buffer.Length, cancellationToken).ConfigureAwait(false);
                    _position = 0;
                    if (_available == 0) return null;
                }

                var newline = Array.IndexOf(_buffer, (byte)'\n', _position, _available - _position);
                var end = newline < 0 ? _available : newline;
                message.Write(_buffer, _position, end - _position);
                _position = newline < 0 ? end : end + 1;
                if (message.Length > 16 * 1024 * 1024)
                    throw new InvalidDataException("Bridge message too large.");
                if (newline >= 0)
                    return Json.Deserialize<RevitBridgeMessage>(System.Text.Encoding.UTF8.GetString(message.ToArray()));
            }
        }
    }
}

public sealed class RevitBridgeClient
{
    private readonly string _pipeName;

    public RevitBridgeClient(string pipeName = null)
    {
        _pipeName = string.IsNullOrWhiteSpace(pipeName) ? RevitBridgeProtocol.PipeName : pipeName;
    }

    public async Task<RevitBridgeMessage> PingAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);
        try
        {
            using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await client.ConnectAsync((int)Math.Max(500, timeout.TotalMilliseconds), cts.Token);
            await RevitBridgeProtocol.WriteAsync(client, new RevitBridgeMessage
            {
                Type = "ping",
                Token = RevitBridgeProtocol.GetOrCreateToken(),
            }, cts.Token);
            return await RevitBridgeProtocol.ReadAsync(client, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    public async Task<string[]> ListViewsAsync(string path, CancellationToken token)
    {
        using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(10000, token);
        await RevitBridgeProtocol.WriteAsync(client, new RevitBridgeMessage
        {
            Type = "views", ModelPath = path, Token = RevitBridgeProtocol.GetOrCreateToken(),
        }, token);
        var reply = await RevitBridgeProtocol.ReadAsync(client, token);
        if (reply?.Type != "views") throw new InvalidOperationException(reply?.ErrorMessage ?? "Revit не вернул список видов.");
        return reply.ViewNames;
    }

    public Task<ExportRunResult> ExecuteAsync(
        ExportJobRequest request,
        Action<ExportItemResult> onProgress,
        CancellationToken cancellationToken = default)
        => ExecuteAsync(request, onProgress, cancellationToken, TimeSpan.Zero);

    public async Task<ExportRunResult> ExecuteAsync(
        ExportJobRequest request,
        Action<ExportItemResult> onProgress,
        CancellationToken cancellationToken,
        TimeSpan cancellationGracePeriod)
    {
        using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(10000, cancellationToken);
        await RevitBridgeProtocol.WriteAsync(client, new RevitBridgeMessage
        {
            Type = "export",
            Token = RevitBridgeProtocol.GetOrCreateToken(),
            JobId = request.JobId,
            Request = request,
        }, cancellationToken);

        using var readCancellation = new CancellationTokenSource();
        using var cancellationRegistration = cancellationToken.Register(() =>
        {
            try
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                RevitBridgeProtocol.WriteAsync(client, new RevitBridgeMessage
                {
                    Type = "cancel",
                    Token = RevitBridgeProtocol.GetOrCreateToken(),
                    JobId = request.JobId,
                }, deadline.Token).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Log.Warn("Cannot send Revit export cancellation: " + ex.Message);
            }
            finally
            {
                if (cancellationGracePeriod <= TimeSpan.Zero) readCancellation.Cancel();
                else readCancellation.CancelAfter(cancellationGracePeriod);
            }
        });

        while (true)
        {
            var message = await RevitBridgeProtocol.ReadAsync(client, readCancellation.Token);
            if (message == null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new RemoteApiException(ExportErrorCode.RevitUnavailable, "Соединение с Revit закрыто до завершения экспорта.");
            }

            switch (message.Type)
            {
                case "progress":
                    if (message.Item != null && !cancellationToken.IsCancellationRequested)
                        onProgress?.Invoke(message.Item);
                    break;
                case "result":
                    cancellationToken.ThrowIfCancellationRequested();
                    return message.Result;
                case "error":
                    cancellationToken.ThrowIfCancellationRequested();
                    throw new RemoteApiException(
                        Enum.TryParse<ExportErrorCode>(message.ErrorCode, out var code) ? code : ExportErrorCode.ExportFailed,
                        message.ErrorMessage);
            }
        }
    }

    /// <summary>Проверяет открытый Revit; при необходимости запускает закрытый Revit в интерактивной сессии и ждёт мост.</summary>
    public async Task<RevitBridgeMessage> EnsureRevitReadyAsync(
        string revitYear,
        TimeSpan startupTimeout,
        CancellationToken cancellationToken = default)
    {
        var pong = await PingAsync(TimeSpan.FromSeconds(3), cancellationToken);
        if (pong != null)
            return pong;

        var alreadyRunning = RevitVersionDetector.IsRevitRunning();
        if (!alreadyRunning && Process.GetCurrentProcess().SessionId == 0)
        {
            throw new RemoteApiException(ExportErrorCode.RevitUnavailable,
                "Закрытый Revit нельзя запустить из фоновой сессии без интерактивного входа пользователя.");
        }

        if (!alreadyRunning)
        {
            var installDir = RevitVersionDetector.FindRevitInstallPath(revitYear);
            if (installDir == null)
                throw new RemoteApiException(ExportErrorCode.RevitUnavailable, $"На ПК не найден Revit {revitYear}.");

            var exe = Path.Combine(installDir, "Revit.exe");
            Process.Start(new ProcessStartInfo { FileName = exe, UseShellExecute = true, WindowStyle = ProcessWindowStyle.Minimized });
        }

        var deadline = DateTime.UtcNow + startupTimeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
            pong = await PingAsync(TimeSpan.FromSeconds(3), cancellationToken);
            if (pong != null)
                return pong;
        }

        throw new RemoteApiException(ExportErrorCode.StartupTimeout,
            $"Мост Revit {revitYear} не ответил за {startupTimeout.TotalSeconds:0} с. Если Revit ждёт подтверждения загрузки N Plugin, подтвердите доверенную надстройку на ПК и повторите задачу.");
    }
}
