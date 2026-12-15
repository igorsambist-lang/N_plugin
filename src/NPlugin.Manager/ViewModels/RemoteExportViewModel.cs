using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NPlugin.Core;
using NPlugin.Core.Exporting;
using NPlugin.Core.Remote;
using NPlugin.Manager.Services;
using NPlugin.UI.Infrastructure;
using NPlugin.UI.ViewModels;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Manager.ViewModels;

public sealed class ExportTemplateOption
{
    public string Id { get; set; } = "";
    public int Version { get; set; } = 1;
    public string Name { get; set; } = "";
    public ModelExportProjectSettings Settings { get; set; }
    public override string ToString() => $"{Name} (v{Version})";
}

public sealed class FormatToggleVm : ViewModelBase
{
    private bool _isAllowed = true;
    public string Code { get; set; } = "";
    public string Title { get; set; } = "";

    public bool IsAllowed
    {
        get => _isAllowed;
        set => SetProperty(ref _isAllowed, value);
    }
}

public sealed class RemoteJobRow
{
    public string JobId { get; set; } = "";
    public string ShortId => JobId.Length > 8 ? JobId.Substring(0, 8) : JobId;
    public string TemplateId { get; set; } = "";
    public string State { get; set; } = "";
    public string CreatedText { get; set; } = "";
    public string ExpiresText { get; set; } = "";
    public string ResultText { get; set; } = "";
}

public sealed class RemoteExportViewModel : ViewModelBase
{
    private readonly ManagerSettings _settings;
    private ExportTemplateOption _selectedTemplate;
    private string _status = "";
    private string _connectionStatus = "";
    private string _pairingCode = "";
    private string _pairingExpiresText = "";
    private string _apiBaseUrl = "";
    private ImageSource _qrImage;
    private bool _isBusy;

    public ObservableCollection<ExportTemplateOption> Templates { get; } = new ObservableCollection<ExportTemplateOption>();
    public ObservableCollection<FormatToggleVm> Formats { get; } = new ObservableCollection<FormatToggleVm>();
    public ObservableCollection<RemoteJobRow> Jobs { get; } = new ObservableCollection<RemoteJobRow>();

    public string MachineName => Environment.MachineName;

    public ExportTemplateOption SelectedTemplate
    {
        get => _selectedTemplate;
        set => SetProperty(ref _selectedTemplate, value);
    }

    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    public string ConnectionStatus
    {
        get => _connectionStatus;
        private set => SetProperty(ref _connectionStatus, value);
    }

    public string PairingCode
    {
        get => _pairingCode;
        private set
        {
            if (SetProperty(ref _pairingCode, value))
                OnPropertyChanged(nameof(HasPairingCode));
        }
    }

    public bool HasPairingCode => !string.IsNullOrEmpty(PairingCode);

    public string PairingExpiresText
    {
        get => _pairingExpiresText;
        private set => SetProperty(ref _pairingExpiresText, value);
    }

    public string EffectiveApiBaseUrl => AccountSessionService.Default.ActiveApiBaseUrl;

    public string ApiBaseUrl
    {
        get => _apiBaseUrl;
        set
        {
            if (SetProperty(ref _apiBaseUrl, value) && _settings.TrySetApiBaseUrl(value, out _))
            {
                OnPropertyChanged(nameof(EffectiveApiBaseUrl));
            }
        }
    }

    public ImageSource QrImage
    {
        get => _qrImage;
        private set => SetProperty(ref _qrImage, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanPair));
                PairCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool CanPair => AccountSessionService.Default.IsVerified && !IsBusy;
    public string PairingBlockedHint => CanPair ? "" : Loc.Get("Remote_PairingRequiresVerifiedAccount");
    public bool ShowPairingBlockedHint => !CanPair;

    public Action NavigateToAccount { get; set; }

    public RelayCommand RefreshCommand { get; }
    public RelayCommand SaveCatalogCommand { get; }
    public RelayCommand PairCommand { get; }
    public RelayCommand CopyPairingCodeCommand { get; }
    public RelayCommand GoToAccountCommand { get; }
    public RelayCommand OpenSiteCommand { get; }
    public RelayCommand RevokeCommand { get; }
    public RelayCommand SubmitDemoJobCommand { get; }

    public RemoteExportViewModel()
    {
        _settings = ManagerSettings.Load();
        _apiBaseUrl = _settings.ApiBaseUrl ?? "";

        Formats.Add(new FormatToggleVm { Code = ModelExportFormats.RvtDetached, Title = "RVT (отсоединённая копия)" });
        Formats.Add(new FormatToggleVm { Code = ModelExportFormats.RvtAudit, Title = "RVT + аудит (Excel)" });
        Formats.Add(new FormatToggleVm { Code = ModelExportFormats.RvtPackage, Title = "RVT + связи (пакет)" });
        Formats.Add(new FormatToggleVm { Code = ModelExportFormats.Nwc, Title = "NWC (Navisworks)" });
        Formats.Add(new FormatToggleVm { Code = ModelExportFormats.Ifc, Title = "IFC" });

        RefreshCommand = new RelayCommand(_ => Refresh());
        SaveCatalogCommand = new RelayCommand(_ => _ = SaveCatalogAsync(), _ => !IsBusy && SelectedTemplate != null);
        PairCommand = new RelayCommand(_ => StartPairing(), _ => CanPair);
        CopyPairingCodeCommand = new RelayCommand(_ => CopyPairingCode(), _ => HasPairingCode);
        GoToAccountCommand = new RelayCommand(_ => NavigateToAccount?.Invoke());
        OpenSiteCommand = new RelayCommand(_ => UpdatesViewModel.OpenUrl(AccountSessionService.Default.ActiveApiBaseUrl));
        RevokeCommand = new RelayCommand(_ => _ = RevokeAsync(), _ => !IsBusy);
        SubmitDemoJobCommand = new RelayCommand(_ => _ = SubmitDemoJobAsync(), _ => !IsBusy && SelectedTemplate != null);

        AccountSessionService.Default.Changed += () =>
        {
            OnPropertyChanged(nameof(CanPair));
            OnPropertyChanged(nameof(PairingBlockedHint));
            OnPropertyChanged(nameof(ShowPairingBlockedHint));
            OnPropertyChanged(nameof(EffectiveApiBaseUrl));
            PairCommand.RaiseCanExecuteChanged();
            UpdateConnectionStatus();
        };

        RemoteExportWorker.Default.Changed += () =>
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null)
                dispatcher.Invoke(RefreshJobs);
        };

        Refresh();
    }

    public void RefreshTexts()
    {
        UpdateConnectionStatus();
        RefreshJobs();
    }

    public void Refresh()
    {
        var currentId = SelectedTemplate?.Id;
        Templates.Clear();
        foreach (var job in LoadSavedTemplates().OrderBy(j => j.Name))
        {
            Templates.Add(new ExportTemplateOption
            {
                Id = job.Id,
                Version = job.TemplateVersion > 0 ? job.TemplateVersion : 1,
                Name = job.Name,
                Settings = job,
            });
        }

        var catalog = RemoteCatalogStore.Default.Load();
        SelectedTemplate = Templates.FirstOrDefault(t => t.Id == currentId)
                           ?? Templates.FirstOrDefault(t => catalog.Templates.Any(ct => ct.TemplateId == t.Id))
                           ?? Templates.FirstOrDefault();

        if (SelectedTemplate != null)
        {
            var published = catalog.Templates.FirstOrDefault(t => t.TemplateId == SelectedTemplate.Id);
            foreach (var format in Formats)
                format.IsAllowed = published == null || published.AllowedFormats.Contains(format.Code);
        }

        UpdateConnectionStatus();
        RefreshJobs();
    }

    private static System.Collections.Generic.List<ModelExportProjectSettings> LoadSavedTemplates()
    {
        try
        {
            if (!System.IO.File.Exists(Paths.ModelExportJobsPath))
                return new System.Collections.Generic.List<ModelExportProjectSettings>();
            return Json.Deserialize<System.Collections.Generic.List<ModelExportProjectSettings>>(
                       System.IO.File.ReadAllText(Paths.ModelExportJobsPath))
                   ?? new System.Collections.Generic.List<ModelExportProjectSettings>();
        }
        catch (Exception ex)
        {
            Log.Warn("Cannot read saved export templates: " + ex.Message);
            return new System.Collections.Generic.List<ModelExportProjectSettings>();
        }
    }

    private void UpdateConnectionStatus()
    {
        if (!AccountSessionService.Default.IsVerified)
        {
            DevicePairingService.Default.RevokeLocal();
            ConnectionStatus = Loc.Get("Remote_StatusUnpaired");
            return;
        }

        var creds = DevicePairingService.Default.LoadCredentials();
        ConnectionStatus = creds == null
            ? Loc.Get("Remote_StatusUnpaired")
            : Loc.Format("Remote_StatusPaired", creds.MachineName, creds.DeviceId.Substring(0, Math.Min(8, creds.DeviceId.Length)));
    }

    private void StartPairing()
    {
        if (!CanPair)
        {
            Status = Loc.Get("Remote_PairingRequiresVerifiedAccount");
            return;
        }

        var deviceId = Guid.NewGuid().ToString("N");
        var offer = DevicePairingService.Default.CreatePairingOffer(deviceId);
        PairingCode = offer.Code;
        PairingExpiresText = Loc.Format("Remote_CodeExpires", offer.ExpiresAtUtc.ToLocalTime().ToString("HH:mm:ss"));
        QrImage = RenderQrCode(offer.ToQrPayload());

        Status = Loc.Get("Remote_PairingQrReady");
    }

    private void CopyPairingCode()
    {
        if (!HasPairingCode)
            return;
        try
        {
            Clipboard.SetText(PairingCode);
            Status = Loc.Get("Remote_CodeCopied");
        }
        catch (Exception ex)
        {
            Log.Warn("Cannot copy pairing code: " + ex.Message);
        }
    }

    private static ImageSource RenderQrCode(string payload)
    {
        var modules = QrCodeGenerator.Encode(payload);
        var size = modules.GetLength(0);
        const int quiet = 4;
        const int scale = 8;
        var pixelsPerSide = (size + quiet * 2) * scale;
        var stride = pixelsPerSide * 4;
        var pixels = new byte[pixelsPerSide * stride];

        for (var y = 0; y < pixelsPerSide; y++)
            for (var x = 0; x < pixelsPerSide; x++)
            {
                var mx = x / scale - quiet;
                var my = y / scale - quiet;
                var dark = mx >= 0 && my >= 0 && mx < size && my < size && modules[my, mx];
                var offset = y * stride + x * 4;
                var value = dark ? (byte)0 : (byte)255;
                pixels[offset] = value;
                pixels[offset + 1] = value;
                pixels[offset + 2] = value;
                pixels[offset + 3] = 255;
            }

        var bitmap = BitmapSource.Create(pixelsPerSide, pixelsPerSide, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
        bitmap.Freeze();
        return bitmap;
    }

    private async System.Threading.Tasks.Task RevokeAsync()
    {
        IsBusy = true;
        try
        {
            await RemoteExportWorker.Default.Transport.RevokeAsync(System.Threading.CancellationToken.None);
            DevicePairingService.Default.RevokeLocal();
            PairingCode = "";
            PairingExpiresText = "";
            QrImage = null;
            UpdateConnectionStatus();
            Status = Loc.Get("Remote_Revoked");
        }
        catch (Exception ex)
        {
            Status = Loc.Get("Common_ErrorPrefix") + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async System.Threading.Tasks.Task SaveCatalogAsync()
    {
        if (SelectedTemplate?.Settings == null)
            return;

        IsBusy = true;
        try
        {
            var settings = SelectedTemplate.Settings;
            var allowedFormats = Formats.Where(f => f.IsAllowed).Select(f => f.Code).ToList();
            var models = settings.Models.Select(m => new RemoteModelDescriptor
            {
                ModelId = ModelIdentity.HashPath(m.Path),
                DisplayName = System.IO.Path.GetFileName(m.Path),
                Path = m.Path,
            }).ToList();

            var catalog = new RemoteCatalog
            {
                DeviceId = DevicePairingService.Default.LoadCredentials()?.DeviceId ?? "",
                PublishedAtUtc = DateTime.UtcNow,
                Models = models,
                Templates = new System.Collections.Generic.List<RemoteTemplateDescriptor>
                {
                    new RemoteTemplateDescriptor
                    {
                        TemplateId = settings.Id,
                        TemplateVersion = SelectedTemplate.Version,
                        Name = settings.Name,
                        RevitVersion = settings.RevitVersion ?? "",
                        AllowedFormats = allowedFormats,
                        AllowedModelIds = models.Select(m => m.ModelId).ToList(),
                        OutputDir = settings.OutputDir,
                    },
                },
            };

            RemoteCatalogStore.Default.Save(catalog);
            var creds = DevicePairingService.Default.LoadCredentials();
            if (creds != null && !string.IsNullOrEmpty(creds.AccessToken) &&
                !creds.ApiBaseUrl.StartsWith("loopback", StringComparison.OrdinalIgnoreCase))
            {
                RemoteExportWorker.Default.SetTransport(new HttpRemoteExportTransport(creds));
                await RemoteExportWorker.Default.Transport.PublishCatalogAsync(catalog.ToPublicCatalog(), System.Threading.CancellationToken.None);

                var preset = new NPlugin.Core.Catalog.ExportPreset
                {
                    Id = string.IsNullOrWhiteSpace(settings.PresetId) ? "default" : settings.PresetId,
                    Version = settings.PresetVersion > 0 ? settings.PresetVersion : 1,
                    NameTemplate = settings.NameTemplate ?? "{Модель}",
                };
                var manifest = NPlugin.Core.Catalog.SharedCatalogBuilder.Build(
                    creds.DeviceId,
                    1,
                    LocalVersion.Read(Paths.VersionPath) ?? "",
                    "",
                    models.Select(m => new NPlugin.Core.Catalog.CatalogProject
                    {
                        Id = m.ModelId,
                        DisplayName = NPlugin.Core.Catalog.ProjectDisplayNameService.Resolve(preset,
                            new NPlugin.Core.Catalog.ModelParameterSnapshot { ModelFileName = m.Path, RevitVersion = settings.RevitVersion ?? "" }),
                        ModelGuid = m.ModelId,
                        RevitVersion = settings.RevitVersion ?? "",
                        ExportPreset = new NPlugin.Core.Catalog.CatalogExportPreset
                        {
                            Id = preset.Id,
                            Version = preset.Version,
                            NameTemplate = preset.NameTemplate,
                        },
                    }));

                var sync = NPlugin.Core.Catalog.CatalogSyncService.CreateHttp(creds.ApiBaseUrl);
                var syncError = await sync.SyncAsync(manifest, creds.AccessToken, System.Threading.CancellationToken.None);
                Status = syncError != null
                    ? Loc.Get("Common_ErrorPrefix") + syncError.Error.Message
                    : Loc.Format("Remote_ManifestUploaded", manifest.Revision);
            }
            else
            {
                await RemoteExportWorker.Default.Transport.PublishCatalogAsync(catalog.ToPublicCatalog(), System.Threading.CancellationToken.None);
                Status = Loc.Format("Remote_CatalogSaved", models.Count, allowedFormats.Count);
            }
        }
        catch (Exception ex)
        {
            Status = Loc.Get("Common_ErrorPrefix") + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async System.Threading.Tasks.Task SubmitDemoJobAsync()
    {
        if (SelectedTemplate == null)
            return;

        IsBusy = true;
        try
        {
            var catalog = RemoteCatalogStore.Default.Load();
            var template = catalog.Templates.FirstOrDefault(t => t.TemplateId == SelectedTemplate.Id);
            if (template == null)
            {
                await SaveCatalogAsync();
                template = RemoteCatalogStore.Default.Load().Templates.FirstOrDefault(t => t.TemplateId == SelectedTemplate.Id);
            }

            if (template == null)
            {
                Status = Loc.Get("Remote_NoTemplate");
                return;
            }

            var key = Guid.NewGuid().ToString("N");
            var request = new RemoteExportJobRequest
            {
                JobId = Guid.NewGuid().ToString("N"),
                IdempotencyKey = key,
                DeviceId = template.TemplateId,
                TemplateId = template.TemplateId,
                TemplateVersion = template.TemplateVersion,
                ModelIds = template.AllowedModelIds.ToList(),
                Formats = template.AllowedFormats.ToList(),
                ExpiresAtUtc = DateTime.UtcNow.AddMinutes(10),
            };

            // Повторная отправка того же IdempotencyKey не создаст дубль в очереди.
            RemoteJobQueue.Default.Enqueue(request);
            var result = await RemoteExportWorker.Default.SubmitLocalAsync(request);
            RefreshJobs();
            Status = Loc.Format("Remote_DemoFinished", result.State, result.Items.Count(i => i.Outcome == ExportItemOutcome.Succeeded), result.Items.Count);
        }
        catch (Exception ex)
        {
            Status = Loc.Get("Common_ErrorPrefix") + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void RefreshJobs()
    {
        Jobs.Clear();
        foreach (var job in RemoteJobQueue.Default.GetAll().Take(30))
        {
            var ok = job.Items.Count(i => i.Outcome == ExportItemOutcome.Succeeded);
            var total = job.Items.Count;
            Jobs.Add(new RemoteJobRow
            {
                JobId = job.JobId,
                TemplateId = job.TemplateId,
                State = job.State.ToString(),
                CreatedText = job.CreatedAtUtc.ToLocalTime().ToString("dd.MM HH:mm:ss"),
                ExpiresText = job.ExpiresAtUtc.ToLocalTime().ToString("HH:mm:ss"),
                ResultText = total > 0 ? $"{ok}/{total}" : (string.IsNullOrEmpty(job.LastErrorMessage) ? "—" : job.LastErrorMessage),
            });
        }
    }
}
