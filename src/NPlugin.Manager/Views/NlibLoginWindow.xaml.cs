using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using NPlugin.Core;
using NPlugin.Core.Remote;
using NPlugin.UI.Infrastructure;

namespace NPlugin.Manager.Views;

public partial class NlibLoginWindow : NPluginWindow
{
    private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    private readonly DispatcherTimer _pollTimer;
    private bool _completed;
    private bool _polling;
    private int _guestPollCount;

    public AccountSession Session { get; private set; }

    public NlibLoginWindow()
    {
        InitializeComponent();
        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _pollTimer.Tick += async (s, e) => await PollSessionAsync();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var userDataDir = Path.Combine(Paths.BaseDir, "webview2");
            Directory.CreateDirectory(userDataDir);
            var environment = await CoreWebView2Environment.CreateAsync(null, userDataDir);
            await Browser.EnsureCoreWebView2Async(environment);

            Browser.CoreWebView2.NewWindowRequested += (s, args) =>
            {
                // Всплывающие окна Google и nbim.pro должны открываться штатно (window.opener нужен для GSI).
                if (args.Uri.Contains("google.com", StringComparison.OrdinalIgnoreCase) ||
                    args.Uri.Contains("googleusercontent.com", StringComparison.OrdinalIgnoreCase) ||
                    args.Uri.Contains("nbim.pro", StringComparison.OrdinalIgnoreCase))
                {
                    args.Handled = false;
                    return;
                }

                args.Handled = true;
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(args.Uri) { UseShellExecute = true }); }
                catch { }
            };

            Browser.CoreWebView2.Settings.UserAgent =
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0";
            Browser.CoreWebView2.Navigate(AccountSession.DefaultApiBaseUrl + "/");
            _pollTimer.Start();
        }
        catch (Exception ex)
        {
            Log.Error("WebView2 init failed: " + ex.Message);
            MessageBox.Show(this, ex.Message, "N Plugin", MessageBoxButton.OK, MessageBoxImage.Error);
            Close();
        }
    }

    private async Task PollSessionAsync()
    {
        if (_completed || _polling || Browser.CoreWebView2 == null)
            return;

        _polling = true;
        try
        {
            var cookies = await Browser.CoreWebView2.CookieManager.GetCookiesAsync(AccountSession.DefaultApiBaseUrl + "/");
            var cookieHeader = string.Join("; ", cookies.Select(c => $"{c.Name}={c.Value}"));

            using var request = new HttpRequestMessage(HttpMethod.Get, AccountSession.DefaultApiBaseUrl + "/index?lang=ru");
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0");
            if (!string.IsNullOrEmpty(cookieHeader))
                request.Headers.TryAddWithoutValidation("Cookie", cookieHeader);

            using var response = await Http.SendAsync(request);
            if (!response.IsSuccessStatusCode)
                return;

            var rawJson = await response.Content.ReadAsStringAsync();
            if (string.IsNullOrWhiteSpace(rawJson))
                return;

            var profile = NlibSessionParser.ParseUser(rawJson, out _);
            if (profile == null)
            {
                if (cookieHeader.Length > 0 && ++_guestPollCount % 8 == 1)
                    Log.Info($"Nlib poll: cookies present ({cookies.Count}), user is null. Payload: {rawJson.Substring(0, Math.Min(300, rawJson.Length))}");
                return;
            }

            _completed = true;
            _pollTimer.Stop();

            Session = new AccountSession
            {
                ApiBaseUrl = AccountSession.DefaultApiBaseUrl,
                AuthKind = "NlibCookie",
                SessionCookie = cookieHeader,
                ExpiresAtUtc = DateTime.UtcNow.AddDays(30),
                Profile = profile,
            };

            Log.Info("Nlib sign-in detected for " + profile.Email + " (verified=" + profile.IsVerified + ")");
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            Log.Warn("Nlib session poll: " + ex.Message);
        }
        finally
        {
            _polling = false;
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void OnClosed(object sender, EventArgs e)
    {
        _pollTimer.Stop();
        Browser?.Dispose();
    }
}
