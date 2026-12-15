using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NPlugin.Core.Remote;

namespace NPlugin.Core.Catalog;

public sealed class CatalogUploadResponse
{
    public int StatusCode { get; set; }
    public string ETag { get; set; } = "";
    public string ErrorCode { get; set; } = "";
    public int RetryAfterSeconds { get; set; }

    public bool IsSuccess => StatusCode >= 200 && StatusCode < 300;
    public bool IsConflict => StatusCode == (int)HttpStatusCode.Conflict;
    public bool IsUnauthorized => StatusCode == 401 || StatusCode == 403;
    public bool IsRetryable => StatusCode == 429 || StatusCode >= 500;
}

public sealed class CatalogServerState
{
    public bool Exists { get; set; }
    public long Revision { get; set; }
    public string ETag { get; set; } = "";
}

public interface ICatalogTransport
{
    Task<CatalogUploadResponse> PutCatalogAsync(string deviceToken, string manifestJson, string ifMatch, CancellationToken cancellationToken);
    Task<CatalogServerState> GetCatalogStateAsync(string deviceToken, CancellationToken cancellationToken);
}

public sealed class PendingCatalogStore
{
    private readonly string _path;

    public static PendingCatalogStore Default { get; } = new PendingCatalogStore(
        Path.Combine(Paths.BaseDir, "remote", "pending-catalog.dat"));

    public PendingCatalogStore(string path)
    {
        _path = path;
    }

    public void Save(string manifestJson)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path));
        File.WriteAllBytes(_path, Dpapi.Protect(manifestJson));
    }

    public string Load()
    {
        try
        {
            return File.Exists(_path) ? Dpapi.UnprotectToString(File.ReadAllBytes(_path)) : null;
        }
        catch (Exception ex)
        {
            Log.Warn("Cannot read pending catalog: " + ex.Message);
            return null;
        }
    }

    public void Clear()
    {
        try { if (File.Exists(_path)) File.Delete(_path); } catch { }
    }
}

/// <summary>
/// Выгрузка манифеста каталога на backend: ETag/If-Match, разрешение 409 CATALOG_CONFLICT,
/// экспоненциальная задержка с jitter, остановка при 401/403 и offline-снимок в DPAPI.
/// </summary>
public sealed class CatalogSyncService
{
    private readonly ICatalogTransport _transport;
    private readonly PendingCatalogStore _pendingStore;
    private readonly Func<int, TimeSpan> _backoff;
    private bool _requiresRepairing;

    public static CatalogSyncService CreateHttp(string apiBaseUrl, PendingCatalogStore pendingStore = null) =>
        new CatalogSyncService(new HttpCatalogTransport(apiBaseUrl), pendingStore ?? PendingCatalogStore.Default, null);

    public CatalogSyncService(ICatalogTransport transport, PendingCatalogStore pendingStore, Func<int, TimeSpan> backoff = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _pendingStore = pendingStore;
        _backoff = backoff ?? DefaultBackoff;
    }

    public bool RequiresRepairing => _requiresRepairing;
    public long LastKnownRevision { get; private set; }
    public string LastETag { get; private set; } = "";

    public void ResetRepairState() => _requiresRepairing = false;

    public async Task<ErrorEnvelope> SyncAsync(SharedCatalogManifest manifest, string deviceToken, CancellationToken cancellationToken)
    {
        if (_requiresRepairing)
            return ErrorEnvelope.Of(JobErrorCodes.Unauthorized, "Требуется повторная привязка устройства.");

        if (!SharedCatalogBuilder.Validate(manifest, manifest.DeviceId, out var validationError))
            return validationError;

        var current = manifest;
        const int maxAttempts = 5;

        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CatalogUploadResponse response;
            try
            {
                var json = Json.SerializeCompact(current);
                response = await _transport.PutCatalogAsync(deviceToken, json, $"\"{current.Revision}\"", cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.Warn("Catalog upload network error: " + ex.Message);
                response = new CatalogUploadResponse { StatusCode = 0 };
            }

            if (response.IsSuccess)
            {
                LastKnownRevision = current.Revision;
                LastETag = response.ETag ?? "";
                _pendingStore?.Clear();
                return null;
            }

            if (response.IsUnauthorized)
            {
                _requiresRepairing = true;
                Log.Warn("Catalog upload stopped: device token rejected (401/403). Re-pairing required.");
                return ErrorEnvelope.Of(JobErrorCodes.Unauthorized, "Доступ устройства отозван или истёк. Требуется повторная привязка.");
            }

            if (response.IsConflict)
            {
                try
                {
                    var server = await _transport.GetCatalogStateAsync(deviceToken, cancellationToken);
                    if (server != null && server.Exists && server.Revision >= current.Revision)
                    {
                        current = current.NextRevision(server.Revision);
                        Log.Info($"Catalog conflict resolved: advancing to revision {current.Revision}.");
                        continue;
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn("Catalog state read after 409 failed: " + ex.Message);
                }
            }

            if (attempt < maxAttempts - 1)
            {
                if (response.StatusCode == 0 || response.IsRetryable || response.IsConflict)
                {
                    _pendingStore?.Save(Json.SerializeCompact(current));
                    var delay = response.RetryAfterSeconds > 0
                        ? TimeSpan.FromSeconds(Math.Min(60, response.RetryAfterSeconds))
                        : _backoff(attempt);
                    await Task.Delay(delay, cancellationToken);
                    continue;
                }
            }

            _pendingStore?.Save(Json.SerializeCompact(current));
            return ErrorEnvelope.Of(JobErrorCodes.ExecutionFailed,
                $"Не удалось выгрузить каталог (HTTP {response.StatusCode}). Снимок сохранён локально.", retryable: true);
        }

        return ErrorEnvelope.Of(JobErrorCodes.ExecutionFailed, "Исчерпаны попытки выгрузки каталога.", retryable: true);
    }

    [ThreadStatic]
    private static Random _rng;

    private static TimeSpan DefaultBackoff(int attempt)
    {
        var exponential = Math.Min(30.0, Math.Pow(2, attempt));
        var rng = _rng ?? (_rng = new Random(Guid.NewGuid().GetHashCode()));
        var jitterMs = rng.Next(0, 500);
        return TimeSpan.FromSeconds(exponential) + TimeSpan.FromMilliseconds(jitterMs);
    }

    private sealed class HttpCatalogTransport : ICatalogTransport
    {
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        private readonly string _baseUrl;

        public HttpCatalogTransport(string apiBaseUrl)
        {
            _baseUrl = (apiBaseUrl ?? "").Trim().TrimEnd('/');
        }

        public async Task<CatalogUploadResponse> PutCatalogAsync(string deviceToken, string manifestJson, string ifMatch, CancellationToken cancellationToken)
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, _baseUrl + "/api/device/catalog")
            {
                Content = new StringContent(manifestJson, Encoding.UTF8, "application/json"),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", deviceToken);
            if (!string.IsNullOrEmpty(ifMatch))
                request.Headers.TryAddWithoutValidation("If-Match", ifMatch);

            using var response = await Http.SendAsync(request, cancellationToken);
            var body = await response.Content.ReadAsStringAsync();
            return new CatalogUploadResponse
            {
                StatusCode = (int)response.StatusCode,
                ETag = response.Headers.ETag?.Tag ?? "",
                ErrorCode = ExtractErrorCode(body),
                RetryAfterSeconds = (int)(response.Headers.RetryAfter?.Delta?.TotalSeconds ?? 0),
            };
        }

        public async Task<CatalogServerState> GetCatalogStateAsync(string deviceToken, CancellationToken cancellationToken)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, _baseUrl + "/api/device/catalog/state");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", deviceToken);
            using var response = await Http.SendAsync(request, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return new CatalogServerState { Exists = false };
            if (!response.IsSuccessStatusCode)
                return null;

            var body = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            return new CatalogServerState
            {
                Exists = true,
                Revision = root.TryGetProperty("revision", out var rev) && rev.TryGetInt64(out var r) ? r : 0,
                ETag = response.Headers.ETag?.Tag ?? "",
            };
        }

        private static string ExtractErrorCode(string body)
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("error", out var err))
                {
                    if (err.ValueKind == JsonValueKind.String)
                        return err.GetString() ?? "";
                    if (err.ValueKind == JsonValueKind.Object && err.TryGetProperty("code", out var code))
                        return code.GetString() ?? "";
                }
            }
            catch { }
            return "";
        }
    }
}
