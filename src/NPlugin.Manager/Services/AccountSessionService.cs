using System;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NPlugin.Core;
using NPlugin.Core.Remote;

namespace NPlugin.Manager.Services;

/// <summary>
/// Вход в личный кабинет NBIM через системный браузер (PKCE + loopback callback на 127.0.0.1).
/// Профиль пользователя совпадает с веб-сессией и хранится локально в зашифрованном виде (DPAPI).
/// </summary>
public sealed class AccountSessionService
{
    private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };

    public static AccountSessionService Default { get; } = new AccountSessionService(AccountSessionStore.Default);

    private readonly AccountSessionStore _store;

    public AccountSessionService(AccountSessionStore store)
    {
        _store = store;
        Current = _store.Load();
    }

    public AccountSession Current { get; private set; }
    public bool IsSignedIn => Current != null && !string.IsNullOrEmpty(Current.AccessToken);
    public bool IsVerified => IsSignedIn && Current.Profile?.IsVerified == true;

    public event Action Changed;

    public async Task SignInAsync(string apiBaseUrl, IProgress<string> progress, CancellationToken cancellationToken)
    {
        var baseUrl = (string.IsNullOrWhiteSpace(apiBaseUrl) ? AccountSession.DefaultApiBaseUrl : apiBaseUrl).Trim().TrimEnd('/');
        var pkce = DevicePairingService.CreatePkce();
        var port = GetFreeLoopbackPort();
        var redirectUri = $"http://127.0.0.1:{port}/nbim-auth/";

        using var listener = new HttpListener();
        listener.Prefixes.Add(redirectUri);
        listener.Start();

        try
        {
            var loginUrl = DevicePairingService.BuildBrowserLoginUrl(baseUrl, "nbim-windows", pkce, redirectUri);
            progress?.Report("Открыт браузер для входа на " + baseUrl + "…");
            Process.Start(new ProcessStartInfo { FileName = loginUrl, UseShellExecute = true });

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromMinutes(3));
            var contextTask = listener.GetContextAsync();
            var completed = await Task.WhenAny(contextTask, Task.Delay(Timeout.Infinite, timeoutCts.Token));
            if (completed != contextTask)
                throw new OperationCanceledException("Время ожидания входа в браузере истекло.");

            var context = await contextTask;
            var query = ParseQuery(context.Request.Url?.Query);
            query.TryGetValue("code", out var code);
            query.TryGetValue("state", out var state);
            query.TryGetValue("error", out var error);

            var html = error == null && !string.IsNullOrEmpty(code) && state == pkce.State
                ? "<html><body style='font-family:Segoe UI;padding:32px'><h2>Вход выполнен</h2><p>Вернитесь в окно NPlugin Manager — профиль уже загружен.</p></body></html>"
                : "<html><body style='font-family:Segoe UI;padding:32px'><h2>Не удалось войти</h2><p>Закройте вкладку и повторите вход в NPlugin Manager.</p></body></html>";
            var buffer = Encoding.UTF8.GetBytes(html);
            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.ContentLength64 = buffer.Length;
            await context.Response.OutputStream.WriteAsync(buffer, 0, buffer.Length, cancellationToken);
            context.Response.Close();

            if (!string.IsNullOrEmpty(error))
                throw new InvalidOperationException("Сайт вернул ошибку входа: " + error);
            if (string.IsNullOrEmpty(code) || state != pkce.State)
                throw new InvalidOperationException("Некорректный ответ авторизации (несовпадение state или пустой код).");

            progress?.Report("Подтверждение кода и загрузка профиля…");
            var session = await ExchangeCodeAsync(baseUrl, code, pkce.CodeVerifier, redirectUri, cancellationToken);
            _store.Save(session);
            Current = session;
            Changed?.Invoke();
        }
        finally
        {
            try { listener.Stop(); } catch { }
        }
    }

    public void SignOut()
    {
        _store.Clear();
        Current = null;
        Changed?.Invoke();
    }

    private static async Task<AccountSession> ExchangeCodeAsync(
        string baseUrl,
        string code,
        string codeVerifier,
        string redirectUri,
        CancellationToken cancellationToken)
    {
        var payload = Json.SerializeCompact(new
        {
            grantType = "authorization_code",
            code,
            codeVerifier,
            redirectUri,
            clientId = "nbim-windows",
        });

        using var tokenResponse = await Http.PostAsync(
            baseUrl + "/api/v1/auth/device/token",
            new StringContent(payload, Encoding.UTF8, "application/json"),
            cancellationToken);
        var tokenJson = await tokenResponse.Content.ReadAsStringAsync();
        if (!tokenResponse.IsSuccessStatusCode)
            throw new InvalidOperationException($"Сервер {baseUrl} отклонил обмен кода ({(int)tokenResponse.StatusCode}). Убедитесь, что нативный вход W1 развёрнут.");

        var tokens = Json.Deserialize<DeviceCredentials>(tokenJson);
        if (tokens == null || string.IsNullOrEmpty(tokens.AccessToken))
            throw new InvalidOperationException("Сервер не вернул токен доступа.");

        using var profileRequest = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/api/v1/me");
        profileRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        using var profileResponse = await Http.SendAsync(profileRequest, cancellationToken);
        var profileJson = await profileResponse.Content.ReadAsStringAsync();
        if (!profileResponse.IsSuccessStatusCode)
            throw new InvalidOperationException("Не удалось загрузить профиль пользователя (/api/v1/me).");

        var profile = Json.Deserialize<UserProfile>(profileJson) ?? new UserProfile();
        return new AccountSession
        {
            ApiBaseUrl = baseUrl,
            AccessToken = tokens.AccessToken,
            RefreshToken = tokens.RefreshToken,
            ExpiresAtUtc = tokens.ExpiresAtUtc,
            Profile = profile,
        };
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in (query ?? "").TrimStart('?').Split('&'))
        {
            if (string.IsNullOrWhiteSpace(part))
                continue;
            var idx = part.IndexOf('=');
            var key = idx >= 0 ? part.Substring(0, idx) : part;
            var value = idx >= 0 ? part.Substring(idx + 1) : "";
            result[Uri.UnescapeDataString(key)] = Uri.UnescapeDataString(value.Replace('+', ' '));
        }
        return result;
    }

    private static int GetFreeLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
