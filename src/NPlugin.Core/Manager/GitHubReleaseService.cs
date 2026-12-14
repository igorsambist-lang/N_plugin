using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace NPlugin.Core.Manager;

public sealed class GitHubReleaseInfo
{
    public string Version { get; set; }
    public string Name { get; set; }
    public string Notes { get; set; }
    public string HtmlUrl { get; set; }
    public string ManifestUrl { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
}

/// <summary>Проверка последнего релиза N Plugin на GitHub (публичный API без токена).</summary>
public sealed class GitHubReleaseService
{
    public const string RepoUrl = "https://github.com/igorsambist-lang/N_plugin";
    private const string LatestReleaseUrl = "https://api.github.com/repos/igorsambist-lang/N_plugin/releases/latest";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("NPlugin-Manager/1.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    /// <summary>Возвращает последний релиз или null, если релизов на GitHub ещё нет (404).</summary>
    public async Task<GitHubReleaseInfo> GetLatestReleaseAsync()
    {
        using var response = await Http.GetAsync(LatestReleaseUrl);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;

        response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync();
        using var doc = await JsonDocument.ParseAsync(stream);
        var root = doc.RootElement;

        var tag = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() : null;
        var assets = new List<string>();
        if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assetsEl.EnumerateArray())
            {
                if (asset.TryGetProperty("browser_download_url", out var urlEl))
                    assets.Add(urlEl.GetString());
            }
        }

        string manifestUrl = null;
        foreach (var url in assets)
        {
            if (url.EndsWith("manifest.json", StringComparison.OrdinalIgnoreCase))
            {
                manifestUrl = url;
                break;
            }
        }

        return new GitHubReleaseInfo
        {
            Version = (tag ?? "").TrimStart('v', 'V'),
            Name = root.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : tag,
            Notes = root.TryGetProperty("body", out var bodyEl) ? bodyEl.GetString() : "",
            HtmlUrl = root.TryGetProperty("html_url", out var htmlEl) ? htmlEl.GetString() : RepoUrl + "/releases",
            ManifestUrl = manifestUrl,
            PublishedAt = root.TryGetProperty("published_at", out var pubEl) && pubEl.ValueKind == JsonValueKind.String
                ? pubEl.GetDateTimeOffset()
                : (DateTimeOffset?)null,
        };
    }
}
