using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NPlugin.Core;
using NPlugin.Core.Localization;
using NPlugin.Core.Manager;
using NPlugin.Core.Remote;
using NPlugin.Core.Updates;
using NPlugin.Manager.Services;
using NPlugin.UI.Infrastructure;

namespace NPlugin.Manager.ViewModels;

public sealed class NavItemVm : ViewModelBase
{
    public string Key { get; }
    public string TitleKey { get; }
    public string IconData { get; }
    public string Title => Loc.Get(TitleKey);

    public NavItemVm(string key, string titleKey, string iconData)
    {
        Key = key;
        TitleKey = titleKey;
        IconData = iconData;
    }

    public void Refresh() => OnPropertyChanged(nameof(Title));
}

public sealed class AccountPageVm : ViewModelBase
{
    private readonly ManagerSettings _settings;
    private bool _isBusy;
    private string _status = "";
    private string _apiBaseUrl;
    private System.Threading.CancellationTokenSource _signInCts;

    public string Title => Loc.Get("Manager_AccountTitle");
    public string SiteUrl => AccountSessionService.Default.ActiveApiBaseUrl;
    public string DefaultApiUrlHint => Loc.Format("Account_ApiUrlHint", AccountSession.DefaultApiBaseUrl);

    public string ApiBaseUrl
    {
        get => _apiBaseUrl;
        set => SetProperty(ref _apiBaseUrl, value);
    }

    public bool IsSignedIn => AccountSessionService.Default.IsSignedIn;
    public bool IsVerified => AccountSessionService.Default.IsVerified;
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                SignInCommand.RaiseCanExecuteChanged();
                CancelSignInCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    public string UserName => IsSignedIn ? AccountSessionService.Default.Current.Profile.FullName : Loc.Get("Account_Guest");
    public string UserEmail => IsSignedIn ? AccountSessionService.Default.Current.Profile.Email : Loc.Get("Account_SignInHint");
    public string Initials => IsSignedIn ? AccountSessionService.Default.Current.Profile.Initials : "N";

    public string VerificationBadge => IsVerified
        ? Loc.Get("Account_Verified")
        : IsSignedIn && AccountSessionService.Default.Current?.Profile?.Status == "pending"
            ? Loc.Get("Account_Pending")
            : IsSignedIn ? Loc.Get("Account_NotVerified") : Loc.Get("Account_GuestBadge");

    public string Description => Loc.Get("Manager_AccountDescription");
    public string PairingRuleHint => Loc.Get("Account_PairingRuleHint");

    public RelayCommand SignInCommand { get; }
    public RelayCommand CancelSignInCommand { get; }
    public RelayCommand SignOutCommand { get; }
    public RelayCommand OpenSiteCommand { get; }
    public RelayCommand OpenGitHubCommand { get; }
    public RelayCommand SaveApiUrlCommand { get; }
    public RelayCommand ResetApiUrlCommand { get; }

    public AccountPageVm()
    {
        _settings = ManagerSettings.Load();
        _apiBaseUrl = _settings.ApiBaseUrl ?? "";
        SignInCommand = new RelayCommand(_ => _ = SignInAsync(), _ => !IsBusy && !IsSignedIn);
        CancelSignInCommand = new RelayCommand(_ => _signInCts?.Cancel(), _ => IsBusy);
        SignOutCommand = new RelayCommand(_ => SignOut(), _ => !IsBusy && IsSignedIn);
        OpenSiteCommand = new RelayCommand(_ => UpdatesViewModel.OpenUrl(SiteUrl));
        OpenGitHubCommand = new RelayCommand(_ => UpdatesViewModel.OpenUrl(GitHubReleaseService.RepoUrl));
        SaveApiUrlCommand = new RelayCommand(_ => SaveApiBaseUrl(showConfirmation: true), _ => !IsBusy);
        ResetApiUrlCommand = new RelayCommand(_ => ResetApiBaseUrl(), _ => !IsBusy);
        AccountSessionService.Default.Changed += Refresh;
    }

    public void Refresh()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(SiteUrl));
        OnPropertyChanged(nameof(IsSignedIn));
        OnPropertyChanged(nameof(IsVerified));
        OnPropertyChanged(nameof(UserName));
        OnPropertyChanged(nameof(UserEmail));
        OnPropertyChanged(nameof(Initials));
        OnPropertyChanged(nameof(VerificationBadge));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(PairingRuleHint));
        OnPropertyChanged(nameof(DefaultApiUrlHint));
        SignInCommand.RaiseCanExecuteChanged();
        SignOutCommand.RaiseCanExecuteChanged();
    }

    private bool SaveApiBaseUrl(bool showConfirmation)
    {
        if (!_settings.TrySetApiBaseUrl(ApiBaseUrl, out _))
        {
            Status = Loc.Get("Account_ApiUrlInvalid");
            return false;
        }

        ApiBaseUrl = _settings.ApiBaseUrl;
        OnPropertyChanged(nameof(SiteUrl));
        if (showConfirmation)
            Status = Loc.Get("Account_ApiUrlSaved");
        return true;
    }

    private void ResetApiBaseUrl()
    {
        _settings.ApiBaseUrl = "";
        _settings.Save();
        ApiBaseUrl = "";
        OnPropertyChanged(nameof(SiteUrl));
        Status = Loc.Get("Account_ApiUrlSaved");
    }

    private async System.Threading.Tasks.Task SignInAsync()
    {
        if (!SaveApiBaseUrl(showConfirmation: false))
            return;

        IsBusy = true;
        Status = "";
        _signInCts = new System.Threading.CancellationTokenSource();
        try
        {
            var progress = new System.Progress<string>(msg => Status = msg);
            await AccountSessionService.Default.SignInAsync(SiteUrl, progress, _signInCts.Token);
            Status = Loc.Get("Account_SignInSuccess");
        }
        catch (OperationCanceledException)
        {
            Status = Loc.Get("Account_SignInCanceled");
        }
        catch (Exception ex)
        {
            Status = Loc.Get("Common_ErrorPrefix") + ex.Message;
        }
        finally
        {
            _signInCts?.Dispose();
            _signInCts = null;
            IsBusy = false;
            Refresh();
        }
    }

    private void SignOut()
    {
        AccountSessionService.Default.SignOut();
        Status = Loc.Get("Account_SignedOut");
        Refresh();
    }
}

public sealed class RevitVersionRowVm : ViewModelBase
{
    private readonly ManagerMainViewModel _owner;
    private RevitVersionStatus _status;
    private bool _suppressToggle;
    private bool _isBusy;

    public string Year => _status.Year;
    public string InstallPath => _status.InstallPath ?? "";
    public bool IsRevitInstalled => _status.IsRevitInstalled;
    public bool IsDeployed => _status.IsPluginDeployed;
    public PluginInstallState State => _status.State;

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanInstall));
                OnPropertyChanged(nameof(CanToggle));
            }
        }
    }

    public bool CanInstall => !IsDeployed && IsRevitInstalled && !IsBusy;
    public bool CanToggle => IsDeployed && !IsBusy;
    public bool IsNwcExporterInstalled => NPlugin.Manager.Services.NavisworksDetector.HasExporterPackage(Year);
    public bool CanInstallNwcExporter => IsRevitInstalled && !IsNwcExporterInstalled;
    public string NwcExporterText => IsNwcExporterInstalled ? "NWC установлен" :
        IsRevitInstalled ? "NWC отсутствует" : "NWC —";

    public string RevitPresenceText => IsRevitInstalled ? Loc.Get("Manager_RevitFound") : Loc.Get("Manager_RevitNotFound");

    public string StatusText
    {
        get
        {
            switch (State)
            {
                case PluginInstallState.Active: return Loc.Get("Manager_StateActive");
                case PluginInstallState.Disabled: return Loc.Get("Manager_StateDisabled");
                default: return Loc.Get("Manager_StateNotInstalled");
            }
        }
    }

    public bool IsEnabled
    {
        get => State == PluginInstallState.Active;
        set
        {
            if (_suppressToggle || !CanToggle)
                return;

            try
            {
                PluginDeploymentService.SetEnabled(Year, value);
                _owner.Log(Loc.Format(value ? "Manager_LogEnabled" : "Manager_LogDisabled", Year));
                RefreshFromDisk();
                _owner.NotifyDeploymentChanged();
            }
            catch (Exception ex)
            {
                _owner.Log(Loc.Get("Common_ErrorPrefix") + ex.Message);
                RefreshFromDisk();
            }
        }
    }

    public RelayCommand InstallCommand { get; }
    public RelayCommand UninstallCommand { get; }

    public RevitVersionRowVm(RevitVersionStatus status, ManagerMainViewModel owner)
    {
        _status = status;
        _owner = owner;
        InstallCommand = new RelayCommand(_ => _owner.InstallVersion(this), _ => CanInstall);
        UninstallCommand = new RelayCommand(_ => _owner.UninstallVersion(this), _ => IsDeployed && !IsBusy);
    }

    public void RefreshFromDisk()
    {
        _status = RevitVersionDetector.Detect(Year);
        _suppressToggle = true;
        OnPropertyChanged(nameof(IsEnabled));
        _suppressToggle = false;
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(IsDeployed));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(IsRevitInstalled));
        OnPropertyChanged(nameof(RevitPresenceText));
        OnPropertyChanged(nameof(InstallPath));
        OnPropertyChanged(nameof(NwcExporterText));
        OnPropertyChanged(nameof(CanInstallNwcExporter));
        OnPropertyChanged(nameof(CanInstall));
        OnPropertyChanged(nameof(CanToggle));
        InstallCommand.RaiseCanExecuteChanged();
        UninstallCommand.RaiseCanExecuteChanged();
    }

    public void RefreshTexts()
    {
        OnPropertyChanged(nameof(RevitPresenceText));
        OnPropertyChanged(nameof(StatusText));
    }
}

public sealed class UpdatesViewModel : ViewModelBase
{
    private readonly ManagerMainViewModel _owner;
    private readonly GitHubReleaseService _gitHub = new GitHubReleaseService();
    private UpdateManifest _pendingManifest;
    private string _pendingBaseUrl;
    private string _releasePageUrl = GitHubReleaseService.RepoUrl + "/releases";
    private bool _isBusy;
    private bool _canInstall;
    private string _statusText = "";
    private string _latestVersion = "—";
    private string _releaseNotes = "";

    public ObservableCollection<string> LogLines { get; } = new ObservableCollection<string>();

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
                UpdateCanInstall();
        }
    }

    public bool CanInstallUpdate
    {
        get => _canInstall;
        private set => SetProperty(ref _canInstall, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string LatestVersion
    {
        get => _latestVersion;
        private set => SetProperty(ref _latestVersion, value);
    }

    public string ReleaseNotes
    {
        get => _releaseNotes;
        private set
        {
            if (SetProperty(ref _releaseNotes, value))
                OnPropertyChanged(nameof(HasReleaseNotes));
        }
    }

    public bool HasReleaseNotes => !string.IsNullOrWhiteSpace(ReleaseNotes);
    public string LocalVersionText => _owner.LocalVersionText;

    public RelayCommand CheckCommand { get; }
    public RelayCommand InstallCommand { get; }

    public UpdatesViewModel(ManagerMainViewModel owner)
    {
        _owner = owner;
        CheckCommand = new RelayCommand(_ => _ = CheckAsync(), _ => !IsBusy);
        InstallCommand = new RelayCommand(_ => _ = InstallAsync(), _ => CanInstallUpdate && !IsBusy);
    }

    public void AppendLog(string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss}  {message}";
        LogLines.Insert(0, line);
        Log.Info(message);
    }

    public async Task CheckAsync()
    {
        if (IsBusy)
            return;

        IsBusy = true;
        StatusText = Loc.Get("Upd_Checking");
        _pendingManifest = null;
        _pendingBaseUrl = null;
        ReleaseNotes = "";

        try
        {
            var config = UpdaterConfig.Load(Paths.ConfigPath);
            var hasCustomServer = !string.IsNullOrWhiteSpace(config.ServerUrl) &&
                                  config.ServerUrl.IndexOf("example.com", StringComparison.OrdinalIgnoreCase) < 0;

            if (hasCustomServer)
            {
                var serverResult = await new UpdateExecutor().CheckAndInstallAsync(false);
                if (!string.IsNullOrEmpty(serverResult.ServerVersion))
                {
                    LatestVersion = serverResult.ServerVersion;
                    StatusText = serverResult.Message;
                }
                if (serverResult.UpdateAvailable)
                {
                    _pendingManifest = await new ManifestClient().GetManifestAsync(config.ServerUrl);
                    _pendingBaseUrl = config.ServerUrl;
                }
            }

            AppendLog(Loc.Get("Manager_CheckingGitHub"));
            var release = await _gitHub.GetLatestReleaseAsync();
            if (release == null)
            {
                if (!hasCustomServer)
                {
                    LatestVersion = _owner.LocalVersionText;
                    StatusText = Loc.Get("Manager_NoGitHubReleases");
                }
                AppendLog(Loc.Get("Manager_NoGitHubReleases"));
            }
            else
            {
                LatestVersion = string.IsNullOrEmpty(release.Version) ? release.Name : release.Version;
                ReleaseNotes = StripMarkdown(release.Notes);
                _releasePageUrl = release.HtmlUrl;
                AppendLog(Loc.Format("Manager_GitHubLatest", LatestVersion));

                if (Versioning.IsNewer(LatestVersion, _owner.LocalVersionText))
                {
                    StatusText = Loc.Get("Upd_NewVersionAvailable") + LatestVersion;
                    if (!string.IsNullOrEmpty(release.ManifestUrl))
                    {
                        var json = await new System.Net.Http.HttpClient().GetStringAsync(release.ManifestUrl);
                        _pendingManifest = ManifestClient.ParseManifest(json);
                        _pendingBaseUrl = release.ManifestUrl.Substring(0, release.ManifestUrl.Length - "manifest.json".Length);
                    }
                }
                else if (!hasCustomServer)
                {
                    StatusText = Loc.Get("Upd_UpToDate");
                }
            }
        }
        catch (Exception ex)
        {
            StatusText = Loc.Get("Common_ErrorPrefix") + ex.Message;
            AppendLog(StatusText);
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(LocalVersionText));
        }
    }

    private async Task InstallAsync()
    {
        if (IsBusy || !CanInstallUpdate)
            return;

        if (_pendingManifest == null)
        {
            OpenUrl(_releasePageUrl);
            return;
        }

        IsBusy = true;
        try
        {
            var executor = new UpdateExecutor();
            executor.LogLine += AppendLog;
            var result = await executor.CheckAndInstallAsync(true, _pendingManifest, _pendingBaseUrl);
            StatusText = result.Message;
            if (result.Updated)
                _owner.RefreshAll();
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(LocalVersionText));
        }
    }

    private void UpdateCanInstall()
    {
        var hasPackageUpdate = _pendingManifest != null &&
                               Versioning.IsNewer(_pendingManifest.Version, _owner.LocalVersionText) &&
                               !RevitVersionDetector.IsRevitRunning();
        CanInstallUpdate = !IsBusy && (hasPackageUpdate || (!string.IsNullOrEmpty(LatestVersion) && LatestVersion != "—" && Versioning.IsNewer(LatestVersion, _owner.LocalVersionText)));
    }

    private static string StripMarkdown(string text)
    {
        if (string.IsNullOrEmpty(text))
            return "";

        var lines = text.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimStart();
            var hashes = 0;
            while (hashes < line.Length && line[hashes] == '#')
                hashes++;
            if (hashes > 0 && hashes < line.Length && line[hashes] == ' ')
                lines[i] = line.Substring(hashes + 1);
        }

        return string.Join("\n", lines)
            .Replace("**", "")
            .Replace("__", "")
            .Replace("`", "")
            .Trim();
    }

    internal static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn("Cannot open URL: " + ex.Message);
        }
    }
}

public sealed class LanguageOptionVm
{
    public string Code { get; }
    public string DisplayName { get; }

    public LanguageOptionVm(string code, string displayName)
    {
        Code = code;
        DisplayName = displayName;
    }

    public override string ToString() => DisplayName;
}

public sealed class ManagerMainViewModel : ViewModelBase
{
    private NavItemVm _selectedNav;
    private bool _isSetupMode;
    private bool _suppressLanguageChange;

    public ObservableCollection<NavItemVm> NavItems { get; } = new ObservableCollection<NavItemVm>
    {
        new NavItemVm("plugins", "Manager_NavPlugins", "M4 4h6v6H4zM14 4h6v6h-6zM4 14h6v6H4zM14 14h6v6h-6z"),
        new NavItemVm("tasks", "Manager_NavTasks", "M9 11l3 3L22 4M21 12v7a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h11"),
        new NavItemVm("updates", "Manager_NavUpdates", "M20 11a8 8 0 0 0-14.9-3M4 13a8 8 0 0 0 14.9 3M4 4v4h4M20 20v-4h-4"),
        new NavItemVm("analytics", "Manager_NavAnalytics", "M4 20v-9M10 20V4M16 20v-6M2 20h20"),
        new NavItemVm("remote", "Manager_NavRemote", "M6 18a4 4 0 0 1 0-8 5.5 5.5 0 0 1 10.6-1.5A3.8 3.8 0 0 1 18 18H6ZM12 12v7M9 15l3-3 3 3"),
        new NavItemVm("account", "Manager_NavAccount", "M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8ZM4 21c0-4 3.6-6 8-6s8 2 8 6"),
    };

    public ObservableCollection<LanguageOptionVm> LanguageOptions { get; } = new ObservableCollection<LanguageOptionVm>();

    public LanguageOptionVm SelectedLanguageOption
    {
        get => LanguageOptions.FirstOrDefault(o => o.Code == LocalizationManager.Instance.SelectedLanguage) ?? LanguageOptions[0];
        set
        {
            if (value == null || _suppressLanguageChange)
                return;
            if (LocalizationManager.Instance.SelectedLanguage != value.Code)
                LocalizationManager.Instance.SetLanguage(value.Code);
            OnPropertyChanged(nameof(SelectedLanguageOption));
        }
    }

    public string LanguageLabel => Loc.Get("Language_Title");

    public ObservableCollection<RevitVersionRowVm> RevitRows { get; } = new ObservableCollection<RevitVersionRowVm>();

    public UpdatesViewModel Updates { get; }
    public AnalyticsViewModel AnalyticsPage { get; }
    public CoordinationTasksViewModel TasksPage { get; }
    public RemoteExportViewModel RemotePage { get; }
    public AccountPageVm AccountPage { get; }

    public NavItemVm SelectedNav
    {
        get => _selectedNav;
        set
        {
            if (SetProperty(ref _selectedNav, value))
                OnPropertyChanged(nameof(CurrentPage));
        }
    }

    public object CurrentPage
    {
        get
        {
            switch (SelectedNav?.Key)
            {
                case "tasks": return TasksPage;
                case "updates": return Updates;
                case "analytics": return AnalyticsPage;
                case "remote": return RemotePage;
                case "account": return AccountPage;
                default: return this;
            }
        }
    }

    public bool IsSetupMode
    {
        get => _isSetupMode;
        private set
        {
            if (SetProperty(ref _isSetupMode, value))
                OnPropertyChanged(nameof(ShowSetupBanner));
        }
    }

    public bool ShowSetupBanner => !RevitRows.Any(r => r.IsDeployed);
    public string LocalVersionText => LocalVersion.Read(Paths.VersionPath) ?? Loc.Get("Upd_NotInstalled");
    public string LatestVersionText => Updates.LatestVersion;
    public string GitHubUrl => GitHubReleaseService.RepoUrl;
    public string WebsiteUrl => AccountSessionService.Default.ActiveApiBaseUrl;
    public string ManagerVersionText => typeof(ManagerMainViewModel).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
    public string UserDisplayName => AccountSessionService.Default.IsSignedIn
        ? AccountSessionService.Default.Current.Profile.FullName
        : "N Plugin Manager";

    public RelayCommand OpenGitHubCommand { get; }
    public RelayCommand OpenWebsiteCommand { get; }
    public RelayCommand InstallAllCommand { get; }
    public RelayCommand RefreshCommand { get; }

    public ManagerMainViewModel()
    {
        AccountPage = new AccountPageVm();
        AnalyticsPage = new AnalyticsViewModel();
        TasksPage = new CoordinationTasksViewModel();
        RemotePage = new RemoteExportViewModel
        {
            NavigateToAccount = () => SelectedNav = NavItems.FirstOrDefault(n => n.Key == "account"),
        };
        Updates = new UpdatesViewModel(this);
        AccountSessionService.Default.Changed += () =>
        {
            OnPropertyChanged(nameof(UserDisplayName));
            OnPropertyChanged(nameof(WebsiteUrl));
        };

        foreach (var status in RevitVersionDetector.DetectAll())
            RevitRows.Add(new RevitVersionRowVm(status, this));

        OpenGitHubCommand = new RelayCommand(_ => UpdatesViewModel.OpenUrl(GitHubUrl));
        OpenWebsiteCommand = new RelayCommand(_ => UpdatesViewModel.OpenUrl(WebsiteUrl));
        InstallAllCommand = new RelayCommand(_ => InstallAllDetected(), _ => RevitRows.Any(r => r.CanInstall));
        RefreshCommand = new RelayCommand(_ => RefreshAll());

        RebuildLanguageOptions();
        SelectedNav = NavItems[0];
        Updates.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(UpdatesViewModel.LatestVersion))
                OnPropertyChanged(nameof(LatestVersionText));
        };
        LocalizationManager.Instance.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(LocalizationManager.CurrentLanguage))
                RefreshTexts();
        };
    }

    public void Initialize(bool isSetupMode)
    {
        IsSetupMode = isSetupMode;
        if (isSetupMode)
            SelectedNav = NavItems[0];
    }

    public void SelectPage(string key)
    {
        var item = NavItems.FirstOrDefault(n => n.Key == key);
        if (item != null)
            SelectedNav = item;
    }

    public void Log(string message) => Updates.AppendLog(message);

    public void NotifyDeploymentChanged()
    {
        OnPropertyChanged(nameof(LocalVersionText));
        OnPropertyChanged(nameof(ShowSetupBanner));
        InstallAllCommand.RaiseCanExecuteChanged();
        Updates.CheckCommand.RaiseCanExecuteChanged();
    }

    public void RefreshAll()
    {
        foreach (var row in RevitRows)
            row.RefreshFromDisk();
        NotifyDeploymentChanged();
        OnPropertyChanged(nameof(ManagerVersionText));
    }

    private void RebuildLanguageOptions()
    {
        _suppressLanguageChange = true;
        var current = LocalizationManager.Instance.SelectedLanguage;
        LanguageOptions.Clear();
        LanguageOptions.Add(new LanguageOptionVm("auto", Loc.Get("Language_AutoShort")));
        foreach (var lang in PluginLanguage.All)
            LanguageOptions.Add(new LanguageOptionVm(lang.Code, lang.NativeName));
        _suppressLanguageChange = false;
        OnPropertyChanged(nameof(SelectedLanguageOption));
        if (LanguageOptions.All(o => o.Code != current))
            OnPropertyChanged(nameof(SelectedLanguageOption));
    }

    private void RefreshTexts()
    {
        foreach (var nav in NavItems)
            nav.Refresh();
        foreach (var row in RevitRows)
            row.RefreshTexts();
        AccountPage.Refresh();
        AnalyticsPage.RefreshTexts();
        RemotePage.RefreshTexts();
        RebuildLanguageOptions();
        OnPropertyChanged(nameof(LanguageLabel));
        OnPropertyChanged(nameof(LocalVersionText));
        OnPropertyChanged(nameof(LatestVersionText));
    }

    private string FindPayloadZip(string year)
    {
        var baseDir = AppDomain.CurrentDomain.BaseDirectory;
        var version = LocalVersion.Read(Paths.VersionPath) ?? ManagerVersionText;
        var payloadDir = Path.Combine(baseDir, "payload");
        if (!Directory.Exists(payloadDir))
            return null;

        var exact = Path.Combine(payloadDir, $"NPlugin-{version}-revit{year}.zip");
        if (File.Exists(exact))
            return exact;

        var manifestPath = Path.Combine(payloadDir, "manifest.json");
        if (File.Exists(manifestPath))
        {
            var manifest = ManifestClient.ParseManifest(File.ReadAllText(manifestPath));
            var pkg = manifest.Packages.FirstOrDefault(p => p.RevitVersion == year);
            if (pkg != null && File.Exists(Path.Combine(payloadDir, pkg.FileName)))
                return Path.Combine(payloadDir, pkg.FileName);
        }

        return Directory.GetFiles(payloadDir, $"*revit{year}.zip").FirstOrDefault();
    }

    internal void InstallVersion(RevitVersionRowVm row)
    {
        if (row.IsBusy)
            return;

        row.IsBusy = true;
        try
        {
            var zip = FindPayloadZip(row.Year);
            if (zip != null)
            {
                PluginDeploymentService.InstallFromZip(row.Year, zip);
                Log(Loc.Format("Manager_LogInstalled", row.Year));
            }
            else if (File.Exists(Path.Combine(Paths.PluginDirFor(row.Year), "NPlugin.dll")))
            {
                PluginDeploymentService.InstallFromDirectory(row.Year, Paths.PluginDirFor(row.Year));
                Log(Loc.Format("Manager_LogInstalled", row.Year));
            }
            else
            {
                Log(Loc.Get("Manager_PayloadMissing") + row.Year);
            }

            NotifyDeploymentChanged();
        }
        catch (Exception ex)
        {
            Log(Loc.Get("Common_ErrorPrefix") + ex.Message);
        }
        finally
        {
            row.IsBusy = false;
            row.RefreshFromDisk();
        }
    }

    internal void UninstallVersion(RevitVersionRowVm row)
    {
        try
        {
            PluginDeploymentService.Uninstall(row.Year);
            Log(Loc.Format("Manager_LogUninstalled", row.Year));
            row.RefreshFromDisk();
            NotifyDeploymentChanged();
        }
        catch (Exception ex)
        {
            Log(Loc.Get("Common_ErrorPrefix") + ex.Message);
        }
    }

    private void InstallAllDetected()
    {
        foreach (var row in RevitRows.Where(r => r.CanInstall).ToList())
            InstallVersion(row);
    }
}
