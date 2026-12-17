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
        CancellationToken cancellationToken)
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
        File.WriteAllText(requestPath, Json.Serialize(request));
        if (File.Exists(responsePath)) File.Delete(responsePath);
        if (File.Exists(cancelPath)) File.Delete(cancelPath);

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
                await process.WaitForExitAsync(CancellationToken.None);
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
        if (request.Operation == "AnalyzeNwc")
        {
            if (!File.Exists(result.AnalysisJsonPath)) throw new FileNotFoundException("Анализ NWC не создан.", result.AnalysisJsonPath);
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
}
