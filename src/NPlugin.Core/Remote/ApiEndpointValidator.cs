using System;

namespace NPlugin.Core.Remote;

public static class ApiEndpointValidator
{
    public static bool TryNormalize(string rawUrl, out string normalizedUrl, out string errorCode)
    {
        normalizedUrl = AccountSession.DefaultApiBaseUrl;
        errorCode = null;

        if (string.IsNullOrWhiteSpace(rawUrl))
            return true;

        var candidate = rawUrl.Trim();
        if (candidate.IndexOf("://", StringComparison.Ordinal) < 0)
            candidate = "https://" + candidate;

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(uri.Host) ||
            !uri.IsWellFormedOriginalString() ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            errorCode = "InvalidUrl";
            return false;
        }

        if (uri.Scheme == Uri.UriSchemeHttp && !IsLoopbackHost(uri.Host))
        {
            errorCode = "HttpsRequired";
            return false;
        }

        var path = uri.AbsolutePath.TrimEnd('/');
        var port = uri.IsDefaultPort ? "" : ":" + uri.Port;
        normalizedUrl = uri.Scheme + "://" + uri.Host.ToLowerInvariant() + port + path;
        return true;
    }

    public static string NormalizeOrDefault(string rawUrl) =>
        TryNormalize(rawUrl, out var normalized, out _) ? normalized : AccountSession.DefaultApiBaseUrl;

    public static bool IsLoopbackHost(string host) =>
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(host, "127.0.0.1", StringComparison.Ordinal) ||
        string.Equals(host, "[::1]", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(host, "::1", StringComparison.OrdinalIgnoreCase);

    public static bool IsSameServer(string url, string apiBaseUrl)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return false;

        var baseUri = new Uri(NormalizeOrDefault(apiBaseUrl));
        return uri.Scheme == baseUri.Scheme &&
               string.Equals(uri.Host, baseUri.Host, StringComparison.OrdinalIgnoreCase) &&
               uri.Port == baseUri.Port;
    }

    public static bool IsTrustedAuthPopup(string url, string apiBaseUrl)
    {
        if (IsSameServer(url, apiBaseUrl))
            return true;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return false;

        return IsHostOrSubdomain(uri.Host, "google.com") ||
               IsHostOrSubdomain(uri.Host, "googleusercontent.com");
    }

    private static bool IsHostOrSubdomain(string host, string domain) =>
        string.Equals(host, domain, StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);
}
