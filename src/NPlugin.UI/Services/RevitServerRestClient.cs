using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NPlugin.Core.Exporting;

namespace NPlugin.UI.Services;

public static class RevitServerRestClient
{
    public static async Task<RevitServerContent> GetContentsAsync(string host, string relativePath, string revitVersion)
    {
        if (string.IsNullOrWhiteSpace(host) || !Regex.IsMatch(host, @"^[A-Za-z0-9._-]+$"))
            throw new InvalidDataException("Укажите имя или IP Revit Server без http:// и пути.");
        var suffixes = new[] { revitVersion ?? "", "" }.Distinct().ToList();
        Exception last = null;
        foreach (var suffix in suffixes)
        {
            try
            {
                var service = "RevitServerAdminRestService" + suffix;
                var encodedPath = Uri.EscapeDataString("|" + (relativePath ?? "").Trim('/').Replace('/', '|'));
                var url = "http://" + host + "/" + service + "/AdminRestService.svc/" + encodedPath + "/contents";
                using (var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) })
                using (var request = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    request.Headers.TryAddWithoutValidation("User-Name", Environment.UserName);
                    request.Headers.TryAddWithoutValidation("User-Machine-Name", Environment.MachineName);
                    request.Headers.TryAddWithoutValidation("Operation-GUID", Guid.NewGuid().ToString());
                    using (var response = await client.SendAsync(request))
                    {
                        if (response.StatusCode == HttpStatusCode.NotFound) continue;
                        response.EnsureSuccessStatusCode();
                        return RevitServerContentReader.Read(await response.Content.ReadAsStringAsync());
                    }
                }
            }
            catch (HttpRequestException ex)
            {
                last = ex;
            }
        }
        throw new InvalidOperationException("Revit Server не вернул содержимое папки. Проверьте имя сервера, версию и доступность REST-службы.", last);
    }
}
