using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading.Tasks;
using NPlugin.Core.Localization;

namespace NPlugin.Core.Updates;

/// <summary>Загрузка manifest.json и пакетов обновления по HTTP.</summary>
public class ManifestClient
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("NPlugin-Updater/1.0");
        return client;
    }

    public async Task<UpdateManifest> GetManifestAsync(string baseUrl)
    {
        var url = baseUrl.TrimEnd('/') + "/manifest.json";
        var json = await Http.GetStringAsync(url);
        return ParseManifest(json);
    }

    public static UpdateManifest ParseManifest(string json)
    {
        var manifest = Json.Deserialize<UpdateManifest>(json)
                       ?? throw new InvalidDataException(Loc.Get("Upd_EmptyManifest"));
        if (!Versioning.TryParse(manifest.Version, out _))
            throw new InvalidDataException(Loc.Get("Upd_InvalidManifestVersion") + manifest.Version);
        if (manifest.Packages == null || manifest.Packages.Count == 0)
            throw new InvalidDataException(Loc.Get("Upd_NoPackagesInManifest"));
        return manifest;
    }

    public async Task DownloadAsync(string url, string destination)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        using var input = await response.Content.ReadAsStreamAsync();
        using var output = File.Create(destination);
        await input.CopyToAsync(output);
    }

    public static string Sha256File(string path)
    {
        using var sha = SHA256.Create();
        using var stream = File.OpenRead(path);
        var hash = sha.ComputeHash(stream);
        return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
    }
}
