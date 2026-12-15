using System;
using System.IO;
using System.Linq;
using System.Text.Json;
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
    private readonly DispatcherTimer _pollTimer;
    private bool _completed;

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
                args.Handled = true;
                if (args.Uri.Contains("nbim.pro", StringComparison.OrdinalIgnoreCase) ||
                    args.Uri.Contains("google.com", StringComparison.OrdinalIgnoreCase))
                {
                    Browser.CoreWebView2.Navigate(args.Uri);
                }
                else
                {
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(args.Uri) { UseShellExecute = true }); }
                    catch { }
                }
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
        if (_completed || Browser.CoreWebView2 == null)
            return;

        try
        {
            var scriptResult = await Browser.CoreWebView2.ExecuteScriptAsync(
                "fetch('/index?lang=ru',{credentials:'same-origin'}).then(r=>r.text()).catch(()=>'')");
            if (string.IsNullOrWhiteSpace(scriptResult) || scriptResult == "null" || scriptResult == "\"\"")
                return;

            string rawJson;
            try
            {
                rawJson = JsonSerializer.Deserialize<string>(scriptResult);
            }
            catch (JsonException)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(rawJson))
                return;

            var profile = NlibSessionParser.ParseUser(rawJson, out _);
            if (profile == null)
                return;

            _completed = true;
            _pollTimer.Stop();

            var cookies = await Browser.CoreWebView2.CookieManager.GetCookiesAsync(AccountSession.DefaultApiBaseUrl + "/");
            var cookieHeader = string.Join("; ", cookies.Select(c => $"{c.Name}={c.Value}"));

            Session = new AccountSession
            {
                ApiBaseUrl = AccountSession.DefaultApiBaseUrl,
                AuthKind = "NlibCookie",
                SessionCookie = cookieHeader,
                ExpiresAtUtc = DateTime.UtcNow.AddDays(30),
                Profile = profile,
            };

            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            Log.Warn("Nlib session poll: " + ex.Message);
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
