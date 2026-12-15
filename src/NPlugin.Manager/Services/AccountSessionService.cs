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
using Loc = NPlugin.Core.Localization.Loc;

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

    public string ActiveApiBaseUrl =>
        !string.IsNullOrWhiteSpace(Current?.ApiBaseUrl)
            ? ApiEndpointValidator.NormalizeOrDefault(Current.ApiBaseUrl)
            : ManagerSettings.Load().GetEffectiveApiBaseUrl();

    public bool IsSignedIn => Current != null &&
        (!string.IsNullOrEmpty(Current.AccessToken) || !string.IsNullOrEmpty(Current.SessionCookie));
    public bool IsVerified => IsSignedIn && Current.Profile?.IsVerified == true;

    public event Action Changed;

    public async Task SignInAsync(string apiBaseUrl, IProgress<string> progress, CancellationToken cancellationToken)
    {
        if (!ApiEndpointValidator.TryNormalize(apiBaseUrl, out var baseUrl, out var errorCode))
            throw new InvalidOperationException(Loc.Get("Account_ApiUrlInvalid") + " (" + errorCode + ")");

        progress?.Report("Проверка способа входа на " + baseUrl + "…");
        if (!await IsNativeAuthAvailableAsync(baseUrl, cancellationToken))
        {
            progress?.Report("Открытие окна входа " + baseUrl + "…");
            SignInWithWebView(baseUrl);
            return;
        }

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
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(90));
            var contextTask = listener.GetContextAsync();
            var completed = await Task.WhenAny(contextTask, Task.Delay(Timeout.Infinite, timeoutCts.Token));
            if (completed != contextTask)
                throw new OperationCanceledException("Время ожидания входа истекло (90 с). Повторите вход.");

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
        var session = Current;
        if (session != null)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Post, session.ApiBaseUrl.TrimEnd('/') + "/logout")
                    {
                        Content = new StringContent("{}", Encoding.UTF8, "application/json"),
                    };
                    if (!string.IsNullOrEmpty(session.SessionCookie))
                        request.Headers.TryAddWithoutValidation("Cookie", session.SessionCookie);
                    using var _ = await Http.SendAsync(request);
                }
                catch
                {
                    // локальный выход не зависит от доступности сервера
                }
            });
        }

        _store.Clear();
        Current = null;
        Changed?.Invoke();
    }

    public static bool ApplyAuthHeader(HttpRequestMessage request, AccountSession session)
    {
        if (session == null || request?.RequestUri == null)
            return false;
        if (!ApiEndpointValidator.IsSameServer(request.RequestUri.AbsoluteUri, session.ApiBaseUrl))
            return false;
        if (request.RequestUri.Scheme != Uri.UriSchemeHttps && !ApiEndpointValidator.IsLoopbackHost(request.RequestUri.Host))
            return false;

        if (!string.IsNullOrEmpty(session.AccessToken))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        else if (!string.IsNullOrEmpty(session.SessionCookie))
            request.Headers.TryAddWithoutValidation("Cookie", session.SessionCookie);
        return true;
    }

    private static async Task<bool> IsNativeAuthAvailableAsync(string baseUrl, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/auth/native?client_id=nbim-windows&response_type=code");
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            return response.StatusCode != HttpStatusCode.NotFound && response.StatusCode != HttpStatusCode.MethodNotAllowed;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Warn("Native auth probe failed: " + ex.Message);
            return false;
        }
    }

    private void SignInWithWebView(string baseUrl)
    {
        var window = new Views.NlibLoginWindow(baseUrl);
        if (window.ShowDialog() == true && window.Session != null)
        {
            _store.Save(window.Session);
            Current = window.Session;
            Changed?.Invoke();
            return;
        }

        throw new OperationCanceledException("Вход отменён.");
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
