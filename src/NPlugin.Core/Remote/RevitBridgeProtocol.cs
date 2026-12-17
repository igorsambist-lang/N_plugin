using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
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
    public string ActiveDocument { get; set; } = "";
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
        await stream.WriteAsync(bytes, 0, bytes.Length, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    public static async Task<RevitBridgeMessage> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[4096];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, 0, buffer.Length, cancellationToken);
            if (read == 0)
                return null;

            for (var i = 0; i < read; i++)
            {
                if (buffer[i] == (byte)'\n')
                    return Json.Deserialize<RevitBridgeMessage>(System.Text.Encoding.UTF8.GetString(ms.ToArray()));
                ms.WriteByte(buffer[i]);
            }

            if (ms.Length > 16 * 1024 * 1024)
                throw new InvalidDataException("Bridge message too large.");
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

    public async Task<ExportRunResult> ExecuteAsync(
        ExportJobRequest request,
        Action<ExportItemResult> onProgress,
        CancellationToken cancellationToken = default)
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

        using var readCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var cancellationRegistration = cancellationToken.Register(() =>
        {
            try
            {
                RevitBridgeProtocol.WriteAsync(client, new RevitBridgeMessage
                {
                    Type = "cancel",
                    Token = RevitBridgeProtocol.GetOrCreateToken(),
                    JobId = request.JobId,
                }, CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Log.Warn("Cannot send Revit export cancellation: " + ex.Message);
            }
            finally
            {
                readCancellation.Cancel();
            }
        });

        while (true)
        {
            var message = await RevitBridgeProtocol.ReadAsync(client, readCancellation.Token);
            if (message == null)
                throw new RemoteApiException(ExportErrorCode.RevitUnavailable, "Соединение с Revit закрыто до завершения экспорта.");

            switch (message.Type)
            {
                case "progress":
                    if (message.Item != null)
                        onProgress?.Invoke(message.Item);
                    break;
                case "result":
                    return message.Result;
                case "error":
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

        if (RevitVersionDetector.IsRevitRunning())
        {
            throw new RemoteApiException(ExportErrorCode.RevitBusy,
                "Revit запущен, но мост плагина ещё не готов или Revit занят стартовым диалогом. Завершите диалоги в Revit и повторите.");
        }

        if (Process.GetCurrentProcess().SessionId == 0)
        {
            throw new RemoteApiException(ExportErrorCode.RevitUnavailable,
                "Закрытый Revit нельзя запустить из фоновой сессии без интерактивного входа пользователя.");
        }

        var installDir = RevitVersionDetector.FindRevitInstallPath(revitYear)
                         ?? RevitVersionDetector.SupportedYears
                             .Select(RevitVersionDetector.FindRevitInstallPath)
                             .FirstOrDefault(d => d != null);
        if (installDir == null)
        {
            throw new RemoteApiException(ExportErrorCode.RevitUnavailable,
                "На ПК не найдена установленная версия Revit для удалённого экспорта.");
        }

        var exe = Path.Combine(installDir, "Revit.exe");
        Process.Start(new ProcessStartInfo { FileName = exe, UseShellExecute = true });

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
            $"Revit не стал доступен за {startupTimeout.TotalSeconds:0} с. Проверьте стартовые диалоги Revit на ПК.");
    }
}
