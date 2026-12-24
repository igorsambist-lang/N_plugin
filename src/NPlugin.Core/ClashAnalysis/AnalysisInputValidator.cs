using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NPlugin.Core.Coordination;

namespace NPlugin.Core.ClashAnalysis;

public sealed class AnalysisInputValidation
{
    public List<string> Errors { get; } = new List<string>();
    public List<string> Warnings { get; } = new List<string>();
    public Dictionary<string, string> ModelHashes { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public string SourceSnapshotSha256 { get; set; } = "";
    public string SourceConfigurationSha256 { get; set; } = "";
    public string SourceNwfSha256 { get; set; } = "";
    public string SourceNwfPath { get; set; } = "";
    public CoordinationTask Configuration { get; set; }
    public bool IsValid => Errors.Count == 0;
}

public static class AnalysisInputValidator
{
    public static AnalysisInputValidation Validate(CoordinationTask task, ClashRunSnapshot source, string configurationJson,
        string sourceDirectory, ClashAnalysisProfile profile)
    {
        var result = new AnalysisInputValidation();
        if (task == null) { result.Errors.Add("Выберите задачу поиска коллизий."); return result; }
        if (source == null) { result.Errors.Add("Нет выбранного RunId. Сначала выполните «Поиск коллизий через Navisworks»."); return result; }
        if (string.IsNullOrWhiteSpace(source.RunId)) result.Errors.Add("У исходного пакета отсутствует RunId.");
        if (source.ProjectId != task.ProjectId || source.TaskId != task.TaskId)
            result.Errors.Add("ProjectId или ClashTaskId исходного пакета не совпадает с выбранной задачей.");
        var allowIncomplete = profile?.AllowIncompleteAnalysis == true;
        if (!source.IsComplete)
        {
            const string message = "Исходный поиск завершён ошибкой или частично; достоверная публикация запрещена.";
            if (allowIncomplete) result.Warnings.Add(message + " Включён явно неполный аналитический режим.");
            else result.Errors.Add(message + " Перейдите к этапу 1 и повторите поиск.");
        }
        if (!source.FinishedAtUtc.HasValue) result.Errors.Add("Исходный RunId не зафиксирован как завершённый.");
        var uncovered = source.Tests.Where(test => test.State == "Executed" && !test.CoverageConfirmed).ToList();
        if (uncovered.Count > 0) result.Errors.Add("Не подтверждено покрытие тестов: " + string.Join(", ", uncovered.Select(test => test.TestId)));

        try
        {
            result.Configuration = Json.Deserialize<CoordinationTask>(configurationJson ?? "");
            if (result.Configuration == null) throw new InvalidDataException("Пустая конфигурация.");
        }
        catch (Exception ex)
        {
            result.Errors.Add("Не прочитан неизменяемый снимок конфигурации: " + ex.Message);
            return result;
        }
        if (result.Configuration.TaskId != task.TaskId || result.Configuration.ProjectId != task.ProjectId)
            result.Errors.Add("Снимок конфигурации относится к другой задаче или объекту.");
        result.SourceConfigurationSha256 = ClashAnalysisHash.Text(configurationJson);
        if (!string.IsNullOrWhiteSpace(sourceDirectory) && File.Exists(Path.Combine(sourceDirectory, "manifest.json")))
            result.SourceSnapshotSha256 = ClashAnalysisHash.File(Path.Combine(sourceDirectory, "manifest.json"));
        else
            Optional(result, allowIncomplete, "Отсутствует исходный manifest.json; невозможно проверить актуальность пакета по хешу.");

        var nwf = source.Artifacts.FirstOrDefault(artifact => artifact.Kind == "NWF" && !string.IsNullOrWhiteSpace(artifact.Path));
        if (nwf == null || !File.Exists(nwf.Path))
            Optional(result, allowIncomplete, "Не найден заверенный снимок NWF исходного RunId.");
        else
        {
            result.SourceNwfPath = nwf.Path;
            result.SourceNwfSha256 = ClashAnalysisHash.File(nwf.Path);
            if (!string.IsNullOrWhiteSpace(nwf.Sha256) && !HashesEqual(nwf.Sha256, result.SourceNwfSha256))
                result.Errors.Add("Снимок NWF изменился после фиксации RunId: " + nwf.Path);
        }

        foreach (var model in result.Configuration.Models.Where(model => model.Selected))
        {
            var id = string.IsNullOrWhiteSpace(model.RepresentationId) ? model.ModelId : model.RepresentationId;
            if (string.IsNullOrWhiteSpace(model.NwcPath) || !File.Exists(model.NwcPath))
            {
                Optional(result, allowIncomplete, "Точный NWC исходного прогона недоступен: " + model.DisplayName);
                continue;
            }
            var hash = ClashAnalysisHash.File(model.NwcPath);
            result.ModelHashes[id] = hash;
            if (string.IsNullOrWhiteSpace(model.NwcSha256))
                Optional(result, allowIncomplete, "У NWC отсутствует зафиксированный SHA-256: " + model.DisplayName);
            else if (!HashesEqual(model.NwcSha256, hash))
                result.Errors.Add("NWC не совпадает с использованным в RunId (подстановка последнего файла запрещена): " + model.DisplayName);
        }

        var duplicateIds = source.Results.GroupBy(item => item.ResultId, StringComparer.Ordinal).Where(group => string.IsNullOrWhiteSpace(group.Key) || group.Count() > 1).ToList();
        if (duplicateIds.Count > 0) result.Errors.Add("ResultId исходных результатов пуст или не уникален.");
        foreach (var record in source.Results)
        {
            if (record.ProjectId != source.ProjectId || record.RunId != source.RunId)
                result.Errors.Add("Результат " + record.ResultId + " не принадлежит исходному ProjectId/RunId.");
            if (!source.Tests.Any(test => test.TestId == record.TestId))
                result.Warnings.Add("Результат " + record.ResultId + " ссылается на отсутствующий TestId " + record.TestId + ".");
        }
        return result;
    }

    public static string FindSourceDirectory(string reportsRoot, string projectId, string runId)
    {
        if (string.IsNullOrWhiteSpace(reportsRoot)) return "";
        return Path.Combine(reportsRoot, "_History", projectId ?? "", runId ?? "");
    }

    private static void Optional(AnalysisInputValidation result, bool allowIncomplete, string message)
    {
        if (allowIncomplete) result.Warnings.Add(message + " Анализ помечен неполным.");
        else result.Errors.Add(message);
    }

    private static bool HashesEqual(string left, string right)
    {
        try { return DecodeHash(left).SequenceEqual(DecodeHash(right)); }
        catch (Exception ex) when (ex is FormatException || ex is ArgumentNullException) { return false; }
    }

    private static byte[] DecodeHash(string value)
    {
        value = (value ?? "").Trim();
        if (value.Length == 64 && value.All(Uri.IsHexDigit)) return FromHex(value);
        return Convert.FromBase64String(value);
    }

    private static byte[] FromHex(string value)
    {
        if (value.Length % 2 != 0) throw new FormatException();
        var bytes = new byte[value.Length / 2];
        for (var i = 0; i < bytes.Length; i++) bytes[i] = Convert.ToByte(value.Substring(i * 2, 2), 16);
        return bytes;
    }
}
