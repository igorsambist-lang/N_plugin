using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace NPlugin.Core.ClashAnalysis;

public sealed class ClashAnalysisResultPage
{
    public int Offset { get; set; }
    public int PageSize { get; set; }
    public int Total { get; set; }
    public List<AnalyticalResult> Results { get; set; } = new List<AnalyticalResult>();
}

public static class ClashAnalysisReportReader
{
    public static ClashAnalysisSnapshot Load(string directory)
    {
        var snapshot = ReadAnalysis(directory);
        if (string.IsNullOrEmpty(snapshot.ContentMode)) return snapshot;
        if (snapshot.ContentMode != "JsonlReference" || snapshot.Results.Count != 0)
            throw new InvalidDataException("Неизвестный или противоречивый режим analysis.json.");
        var results = ReadLines(Resolve(directory, snapshot.ResultsPath)).ToList();
        if (snapshot.Manifest.ResultCount != results.Count)
            throw new InvalidDataException("Число записей master-results.jsonl не совпадает с manifest.ResultCount.");
        snapshot.Results = results;
        snapshot.ContentMode = null;
        snapshot.ResultsPath = null;
        return snapshot;
    }

    public static ClashAnalysisResultPage ReadMasterPage(string directory, int offset, int pageSize)
    {
        ValidatePage(offset, pageSize);
        var index = ReadAnalysis(directory);
        if (string.IsNullOrEmpty(index.ContentMode))
            return Page(index.Results.Skip(offset).Take(pageSize).ToList(), offset, pageSize, index.Results.Count);
        if (index.ContentMode != "JsonlReference") throw new InvalidDataException("Неизвестный режим analysis.json: " + index.ContentMode);
        var results = ReadLines(Resolve(directory, index.ResultsPath)).Skip(offset).Take(pageSize).ToList();
        return Page(results, offset, pageSize, index.Manifest.ResultCount);
    }

    public static ClashAnalysisResultPage ReadActivePage(string directory, int offset, int pageSize)
    {
        ValidatePage(offset, pageSize);
        var path = Path.Combine(directory, "active.json");
        var selection = Json.Deserialize<ActiveSelection>(File.ReadAllText(path));
        if (selection == null || selection.ResultIds == null) throw new InvalidDataException("Повреждён active.json.");
        if (selection.ResultIds.Any(string.IsNullOrWhiteSpace) || selection.ResultIds.Distinct(StringComparer.Ordinal).Count() != selection.ResultIds.Count)
            throw new InvalidDataException("active.json содержит пустые или повторяющиеся ResultId.");
        if (selection.SchemaVersion == "1.2" && selection.ContentMode == "JsonlSelection")
            return ReadSelection(directory, selection.ResultIds, selection.ResultsPath, offset, pageSize);
        if (selection.SchemaVersion == "1.1" && selection.ContentMode == "JsonlReference")
            return ReadSelection(directory, selection.ResultIds, selection.ResultsPath, offset, pageSize);
        throw new InvalidDataException("Неподдерживаемый формат active.json: " + selection.SchemaVersion + "/" + selection.ContentMode);
    }

    private static ClashAnalysisResultPage ReadSelection(string directory, List<string> ids, string resultsPath, int offset, int pageSize)
    {
        var pageIds = ids.Skip(offset).Take(pageSize).ToList();
        if (pageIds.Count == 0) return Page(new List<AnalyticalResult>(), offset, pageSize, ids.Count);
        var required = new HashSet<string>(pageIds, StringComparer.Ordinal);
        var found = new Dictionary<string, AnalyticalResult>(StringComparer.Ordinal);
        foreach (var result in ReadLines(Resolve(directory, resultsPath)))
        {
            if (!required.Contains(result.ResultId)) continue;
            if (found.ContainsKey(result.ResultId)) throw new InvalidDataException("ResultId повторяется в JSONL: " + result.ResultId);
            found.Add(result.ResultId, result);
            if (found.Count == required.Count) break;
        }
        var missing = pageIds.Where(id => !found.ContainsKey(id)).ToList();
        if (missing.Count > 0) throw new InvalidDataException("ResultId отсутствует в JSONL: " + string.Join(", ", missing));
        return Page(pageIds.Select(id => found[id]).ToList(), offset, pageSize, ids.Count);
    }

    private static ClashAnalysisSnapshot ReadAnalysis(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentNullException(nameof(directory));
        var path = Path.Combine(directory, "analysis.json");
        var snapshot = Json.Deserialize<ClashAnalysisSnapshot>(File.ReadAllText(path));
        if (snapshot?.Manifest == null || snapshot.Results == null) throw new InvalidDataException("Повреждён analysis.json.");
        return snapshot;
    }

    private static IEnumerable<AnalyticalResult> ReadLines(string path)
    {
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var result = Json.Deserialize<AnalyticalResult>(line);
            if (result == null || string.IsNullOrWhiteSpace(result.ResultId)) throw new InvalidDataException("Повреждена запись JSONL: " + path);
            yield return result;
        }
    }

    private static string Resolve(string directory, string relativePath)
    {
        if (relativePath == "../records.jsonl")
        {
            var parent = Directory.GetParent(Path.GetFullPath(directory));
            if (parent == null) throw new InvalidDataException("Не найден AnalysisRunId для canonical records.jsonl.");
            return Path.Combine(parent.FullName, "records.jsonl");
        }
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath) || Path.GetFileName(relativePath) != relativePath)
            throw new InvalidDataException("Ссылка отчёта допускает локальный файл или канонический ../records.jsonl.");
        return Path.Combine(directory, relativePath);
    }

    private static void ValidatePage(int offset, int pageSize)
    {
        if (offset < 0 || pageSize < 1 || pageSize > 1000) throw new ArgumentOutOfRangeException(nameof(pageSize), "Offset ≥ 0; размер страницы 1–1000.");
    }

    private static ClashAnalysisResultPage Page(List<AnalyticalResult> results, int offset, int pageSize, int total) => new ClashAnalysisResultPage
    {
        Offset = offset,
        PageSize = pageSize,
        Total = total,
        Results = results,
    };

    private sealed class ActiveSelection
    {
        public string SchemaVersion { get; set; } = "";
        public string ContentMode { get; set; } = "";
        public string ResultsPath { get; set; } = "";
        public List<string> ResultIds { get; set; } = new List<string>();
    }
}
