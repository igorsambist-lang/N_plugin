using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;

namespace NPlugin.Core.ClashAnalysis;

public static class ClashAnalysisReportWriter
{
    public static bool IsAuthorizedException(AnalyticalResult result) => result.Review.Resolution == ResolutionState.AuthorizedException &&
        result.Review.SynchronizationState == "Synchronized" && result.NativeStatusAfter == Coordination.NativeClashStatus.Approved;

    public static bool IsVerifiedResolved(AnalyticalResult result) => result.Review.Resolution == ResolutionState.VerifiedResolved &&
        result.NativeStatusAfter == Coordination.NativeClashStatus.Resolved;

    public static bool IsActive(AnalyticalResult result) => !IsAuthorizedException(result) && !IsVerifiedResolved(result);

    public static List<string> Write(ClashAnalysisSnapshot snapshot, string directory)
    {
        if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
        if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentNullException(nameof(directory));
        Directory.CreateDirectory(directory);
        var active = snapshot.Results.Where(IsActive).ToList();
        var authorized = snapshot.Results.Where(IsAuthorizedException).ToList();
        var resolved = snapshot.Results.Where(IsVerifiedResolved).ToList();
        var paths = new List<string>();
        WriteJson(paths, Path.Combine(directory, "analysis.json"), new ClashAnalysisSnapshot
        {
            Manifest = snapshot.Manifest,
            ContentMode = "JsonlReference",
            ResultsPath = "../records.jsonl",
            Results = new List<AnalyticalResult>(),
            Groups = snapshot.Groups,
            GroupPlans = snapshot.GroupPlans,
            Warnings = snapshot.Warnings,
        });
        WriteJson(paths, Path.Combine(directory, "active.json"), new
        {
            schemaVersion = "1.2",
            contentMode = "JsonlSelection",
            resultIds = active.Select(item => item.ResultId).ToList(),
            results = new List<AnalyticalResult>(),
            resultsPath = "../records.jsonl",
            snapshot.Manifest.ProjectId,
            snapshot.Manifest.SourceRunId,
            snapshot.Manifest.AnalysisRunId,
            snapshot.Manifest.AnalysisProfileId,
            snapshot.Manifest.AnalysisProfileVersion,
            snapshot.Manifest.MlModelVersion,
        });
        WriteJson(paths, Path.Combine(directory, "authorized-exceptions.json"), authorized);
        WriteJson(paths, Path.Combine(directory, "resolved-results.json"), resolved);
        WriteJson(paths, Path.Combine(directory, "opening-requests.json"), snapshot.Results.SelectMany(result => result.Candidates)
            .Where(candidate => candidate.Kind == ClashDisposition.OpeningRequest).ToList());
        var legacyActive = Path.Combine(directory, "active-results.jsonl");
        if (File.Exists(legacyActive)) File.Delete(legacyActive);
        var legacyMaster = Path.Combine(directory, "master-results.jsonl");
        if (File.Exists(legacyMaster)) File.Delete(legacyMaster);
        WriteHtml(paths, snapshot, directory, active, authorized, resolved);
        paths.Add(ClashPilotReportWriter.Write(snapshot, directory));
        return paths;
    }

    private const int HtmlPageSize = 1000;

    private static void WriteHtml(List<string> paths, ClashAnalysisSnapshot snapshot, string directory,
        List<AnalyticalResult> active, List<AnalyticalResult> authorized, List<AnalyticalResult> resolved)
    {
        Write(paths, Path.Combine(directory, "report.html"), Summary(snapshot, active, authorized, resolved));
        WriteResultPages(paths, snapshot, directory, "active", "Активная выдача", active);
        WriteResultPages(paths, snapshot, directory, "authorized", "Согласованные исключения", authorized);
        WriteResultPages(paths, snapshot, directory, "resolved", "Подтверждённо решённые", resolved);
        WriteGroupPages(paths, snapshot, directory);
    }

    private static string Summary(ClashAnalysisSnapshot snapshot, List<AnalyticalResult> active,
        List<AnalyticalResult> authorized, List<AnalyticalResult> resolved)
    {
        string E(object value) => WebUtility.HtmlEncode(value?.ToString() ?? "");
        var html = StartHtml("Анализ коллизий");
        html.Append("<h1>Анализ коллизий</h1><p>Объект: <b>").Append(E(snapshot.Manifest.ProjectId)).Append("</b><br>SourceRunId: ").Append(E(snapshot.Manifest.SourceRunId));
        html.Append("<br>AnalysisRunId: ").Append(E(snapshot.Manifest.AnalysisRunId)).Append("<br>Профиль: ").Append(E(snapshot.Manifest.AnalysisProfileId))
            .Append(" v").Append(E(snapshot.Manifest.AnalysisProfileVersion)).Append("<br>Решение: ").Append(E(snapshot.Manifest.DecisionBasis)).Append("</p>");
        html.Append("<p>Исходных: ").Append(snapshot.Results.Count).Append("; активных: ").Append(active.Count).Append("; согласованных исключений: ").Append(authorized.Count)
            .Append("; подтверждённо решённых: ").Append(resolved.Count).Append("; групп: ").Append(snapshot.Groups.Count).Append("</p>");
        if (snapshot.Manifest.IsIncomplete) html.Append("<p class='warn'><b>Неполный аналитический режим. Публикация запрещена.</b></p>");
        html.Append("<ul><li><a href='pages/active-001.html'>Активная выдача</a></li><li><a href='pages/authorized-001.html'>Согласованные исключения</a></li>")
            .Append("<li><a href='pages/resolved-001.html'>Подтверждённо решённые</a></li><li><a href='pages/groups-001.html'>Аналитические группы</a></li></ul>");
        foreach (var warning in snapshot.Warnings) html.Append("<p class='warn'>").Append(E(warning)).Append("</p>");
        return html.Append("</html>").ToString();
    }

    private static void WriteResultPages(List<string> paths, ClashAnalysisSnapshot snapshot, string directory,
        string name, string title, List<AnalyticalResult> results)
    {
        var count = PageCount(results.Count);
        for (var page = 1; page <= count; page++)
        {
            var html = StartHtml(title);
            PageNavigation(html, name, page, count);
            html.Append("<h1>").Append(WebUtility.HtmlEncode(title)).Append("</h1><p>Страница ").Append(page).Append("/").Append(count)
                .Append("; всего: ").Append(results.Count).Append("</p>");
            Table(html, results.Skip((page - 1) * HtmlPageSize).Take(HtmlPageSize));
            Write(paths, Path.Combine(directory, "pages", PageName(name, page)), html.Append("</html>").ToString());
        }
    }

    private static void WriteGroupPages(List<string> paths, ClashAnalysisSnapshot snapshot, string directory)
    {
        var count = PageCount(snapshot.Groups.Count);
        for (var page = 1; page <= count; page++)
        {
            var html = StartHtml("Аналитические группы");
            PageNavigation(html, "groups", page, count);
            html.Append("<h1>Аналитические группы</h1><table><tr><th>GroupId</th><th>Название</th><th>Тип</th><th>ResultId</th><th>Основания</th></tr>");
            foreach (var group in snapshot.Groups.Skip((page - 1) * HtmlPageSize).Take(HtmlPageSize))
                html.Append("<tr><td>").Append(E(group.GroupId)).Append("</td><td>").Append(E(group.DisplayName)).Append("</td><td>").Append(E(group.Kind))
                    .Append("</td><td>").Append(E(string.Join(", ", group.ResultIds))).Append("</td><td>").Append(E(string.Join(" ", group.Reasons))).Append("</td></tr>");
            Write(paths, Path.Combine(directory, "pages", PageName("groups", page)), html.Append("</table></html>").ToString());
        }
    }

    private static StringBuilder StartHtml(string title) => new StringBuilder("<!doctype html><html lang='ru'><meta charset='utf-8'><title>")
        .Append(WebUtility.HtmlEncode(title)).Append("</title><style>body{font-family:Segoe UI;margin:28px}table{border-collapse:collapse;width:100%}td,th{border:1px solid #ccc;padding:6px;text-align:left} .warn{background:#fff4ce}</style>");

    private static void PageNavigation(StringBuilder html, string name, int page, int count)
    {
        html.Append("<p><a href='../report.html'>Сводка</a>");
        if (page > 1) html.Append(" · <a href='").Append(PageName(name, page - 1)).Append("'>Предыдущая</a>");
        if (page < count) html.Append(" · <a href='").Append(PageName(name, page + 1)).Append("'>Следующая</a>");
        html.Append("</p>");
    }

    private static int PageCount(int count) => Math.Max(1, (int)Math.Ceiling(count / (double)HtmlPageSize));
    private static string PageName(string name, int page) => name + "-" + page.ToString("D3") + ".html";
    private static string E(object value) => WebUtility.HtmlEncode(value?.ToString() ?? "");

    private static void Table(StringBuilder html, IEnumerable<AnalyticalResult> results)
    {
        string E(object value) => WebUtility.HtmlEncode(value?.ToString() ?? "");
        html.Append("<table><tr><th>ResultId</th><th>Элементы</th><th>Класс</th><th>Срочность</th><th>Метод/блокер</th><th>Решение</th><th>Native</th><th>Синхронизация</th><th>Обоснование</th></tr>");
        foreach (var result in results)
        {
            html.Append("<tr><td>").Append(E(result.ResultId)).Append("</td><td>")
                .Append(E(result.Record.ElementA.Identity?.DisplayName)).Append(" / ").Append(E(result.Record.ElementB.Identity?.DisplayName))
                .Append("</td><td>").Append(E(result.EffectiveClassification)).Append("</td><td>").Append(E(result.EffectiveSeverity))
                .Append("</td><td>").Append(E(result.Assessment.Disposition)).Append("</td><td>").Append(E(result.Review.State)).Append(" / ").Append(E(result.Review.Resolution))
                .Append("</td><td>").Append(E(result.NativeStatusBefore)).Append(" → ").Append(E(result.NativeStatusAfter))
                .Append("</td><td>").Append(E(result.Review.SynchronizationState)).Append("</td><td>")
                .Append(E(string.Join(" ", result.Assessment.Evidence.Select(item => item.Message).Concat(result.Assessment.Warnings)))).Append("</td></tr>");
        }
        html.Append("</table>");
    }

    private static void WriteJson<T>(List<string> paths, string path, T value)
    {
        using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            System.Text.Json.JsonSerializer.Serialize(stream, value, new System.Text.Json.JsonSerializerOptions
            {
                PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
                DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
            });
        paths.Add(path);
    }

    private static void Write(List<string> paths, string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
        File.WriteAllText(path, content, new UTF8Encoding(false));
        paths.Add(path);
    }
}
