using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NPlugin.Core;
using NPlugin.Core.Coordination;

namespace NPlugin.Manager.Services;

public sealed class NavisworksProcessAdapter
{
    public async Task<NavisworksAdapterResponse> ExecuteAsync(NavisworksAdapterRequest request, NavisworksInstallation installation,
        CancellationToken cancellationToken, Action<int, string> analysisProgress = null)
    {
        if (request == null) throw new ArgumentNullException(nameof(request));
        if (installation == null || !installation.CanRunClashDetective) throw new InvalidOperationException("Для Clash Detective требуется Navisworks Manage.");
        if (!installation.AdapterAvailable || !File.Exists(installation.AdapterPath))
            throw new FileNotFoundException("Не установлен адаптер N Plugin для выбранной версии Manage.", installation.AdapterPath);
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(request.OutputDirectory);
        var requestPath = Path.Combine(request.OutputDirectory, "request.json");
        var responsePath = Path.Combine(request.OutputDirectory, "adapter-response.json");
        var cancelPath = Path.Combine(request.OutputDirectory, "cancel.request");
        var startedPath = Path.Combine(request.OutputDirectory, "adapter.started");
        var openingPath = Path.Combine(request.OutputDirectory, "adapter.opening");
        var progressPath = Path.Combine(request.OutputDirectory, "analysis-progress.txt");
        File.WriteAllText(requestPath, Json.Serialize(request));
        if (File.Exists(responsePath)) File.Delete(responsePath);
        if (File.Exists(cancelPath)) File.Delete(cancelPath);
        if (File.Exists(startedPath)) File.Delete(startedPath);
        if (File.Exists(openingPath)) File.Delete(openingPath);
        if (File.Exists(progressPath)) File.Delete(progressPath);

        var start = new ProcessStartInfo
        {
            FileName = installation.AdapterPath,
            Arguments = "\"" + requestPath.Replace("\"", "\\\"") + "\"",
            WorkingDirectory = Path.GetDirectoryName(installation.AdapterPath),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.EnvironmentVariables["NPLUGIN_NAVISWORKS_DIR"] = installation.InstallPath;
        using (var process = Process.Start(start))
        {
            if (process == null) throw new InvalidOperationException("Не удалось запустить адаптер Navisworks.");
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using (cancellationToken.Register(() =>
            {
                try { File.WriteAllText(cancelPath, DateTime.UtcNow.ToString("O")); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }))
                await WaitForManageAsync(process, startedPath, openingPath, cancellationToken, progressPath, analysisProgress);
            File.WriteAllText(Path.Combine(request.OutputDirectory, "runner.stdout.log"), await stdout);
            File.WriteAllText(Path.Combine(request.OutputDirectory, "runner.stderr.log"), await stderr);
            if (process.ExitCode != 0)
            {
                var response = File.Exists(responsePath) ? Json.Deserialize<NavisworksAdapterResponse>(File.ReadAllText(responsePath)) : null;
                var message = response?.Error;
                if (process.ExitCode == 3 || response?.Canceled == true)
                    throw new OperationCanceledException(string.IsNullOrWhiteSpace(message) ? "Операция остановлена пользователем." : message);
                if (string.IsNullOrWhiteSpace(message)) message = await stderr;
                if (string.IsNullOrWhiteSpace(message)) message = "Navisworks Automation завершился с кодом " + process.ExitCode + ". Проверьте лицензию, интерактивную сессию и стартовые диалоги Manage.";
                throw new InvalidOperationException(message);
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(responsePath)) throw new InvalidDataException("Адаптер Manage не вернул JSON-результат.");
        var result = Json.Deserialize<NavisworksAdapterResponse>(File.ReadAllText(responsePath));
        if (!result.Succeeded || result.RunId != request.RunId) throw new InvalidDataException(result.Error ?? "RunId ответа Manage не совпадает с запросом.");
        if (request.Operation == "AnalyzeNwc" || request.Operation == "ExtractAnalysisGeometry")
        {
            if (!File.Exists(result.AnalysisJsonPath)) throw new FileNotFoundException("Анализ NWC/снимок геометрии не создан.", result.AnalysisJsonPath);
            return result;
        }
        if (request.Operation == "VerifyNwd")
        {
            if (!result.Succeeded || result.PublishedModelCount == 0) throw new InvalidDataException("NWD не содержит моделей после изолированного открытия.");
            return result;
        }
        if (!File.Exists(result.WorkingNwfPath)) throw new FileNotFoundException("NWF не создан.", result.WorkingNwfPath);
        if (!string.IsNullOrWhiteSpace(result.PublishedNwdPath) && !File.Exists(result.PublishedNwdPath))
            throw new FileNotFoundException("NWD не создан.", result.PublishedNwdPath);
        return result;
    }

    private static async Task WaitForManageAsync(Process process, string startedPath, string openingPath, CancellationToken cancellationToken,
        string progressPath, Action<int, string> analysisProgress)
    {
        var exited = process.WaitForExitAsync(CancellationToken.None);
        var startup = Stopwatch.StartNew();
        Stopwatch cancellation = null;
        string lastProgress = null;
        while (!exited.IsCompleted)
        {
            if (await Task.WhenAny(exited, Task.Delay(TimeSpan.FromSeconds(2))) == exited) break;
            if (analysisProgress != null && !cancellationToken.IsCancellationRequested)
            {
                try
                {
                    var lines = File.ReadAllLines(progressPath);
                    if (lines.Length == 2 && int.TryParse(lines[0], out var percent))
                    {
                        var current = string.Join("\n", lines);
                        if (current != lastProgress)
                        {
                            lastProgress = current;
                            analysisProgress(Math.Max(0, Math.Min(100, percent)), lines[1]);
                        }
                    }
                }
                catch (IOException) { /* Progress may be unavailable while Manage writes it. */ }
            }
            if (cancellationToken.IsCancellationRequested) cancellation ??= Stopwatch.StartNew();
            if (cancellation?.Elapsed > TimeSpan.FromMinutes(3))
            {
                StopRunner(process);
                throw new OperationCanceledException("Navisworks не ответил на отмену в течение трёх минут.", cancellationToken);
            }
            if (startup.Elapsed > TimeSpan.FromMinutes(3) && !File.Exists(startedPath))
            {
                StopRunner(process);
                throw new TimeoutException("Navisworks Manage не запустил адаптер за три минуты. Проверьте лицензию и стартовые окна Manage.");
            }
            var opening = File.GetLastWriteTimeUtc(openingPath);
            if (opening.Year > 2000 && DateTime.UtcNow - opening > TimeSpan.FromMinutes(5))
            {
                StopRunner(process);
                throw new TimeoutException("Navisworks Manage не открыл NWF за пять минут. Проверьте доступность ссылок NWC и окна открытия проекта.");
            }
        }
        await exited;
    }

    private static void StopRunner(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception ex) { Log.Warn("Не удалось остановить процесс адаптера Manage: " + ex.Message); }
    }
}
