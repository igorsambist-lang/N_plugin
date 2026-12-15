using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NPlugin.Core.Exporting;

namespace NPlugin.Core.Remote;

public interface IRemoteExportTransport
{
    Task<bool> HeartbeatAsync(CancellationToken cancellationToken);
    Task PublishCatalogAsync(RemoteCatalog publicCatalog, CancellationToken cancellationToken);
    Task<RemoteExportJobRequest> PollNextJobAsync(CancellationToken cancellationToken);
    Task AckAsync(string jobId, CancellationToken cancellationToken);
    Task ReportProgressAsync(string jobId, RemoteJobState state, ExportItemResult item, CancellationToken cancellationToken);
    Task CompleteAsync(string jobId, ExportRunResult sanitizedResult, CancellationToken cancellationToken);
    Task RevokeAsync(CancellationToken cancellationToken);
}

/// <summary>Локальный транспорт для проверки очереди и исполнителя без сервера W1.</summary>
public sealed class LoopbackRemoteTransport : IRemoteExportTransport
{
    private readonly Queue<RemoteExportJobRequest> _incoming = new Queue<RemoteExportJobRequest>();

    public RemoteCatalog PublishedCatalog { get; private set; }
    public bool IsRevoked { get; private set; }
    public List<string> AckedJobIds { get; } = new List<string>();
    public List<string> ProgressLog { get; } = new List<string>();
    public ExportRunResult LastCompletedResult { get; private set; }

    public void Submit(RemoteExportJobRequest request) => _incoming.Enqueue(request);

    public Task<bool> HeartbeatAsync(CancellationToken cancellationToken) => Task.FromResult(!IsRevoked);

    public Task PublishCatalogAsync(RemoteCatalog publicCatalog, CancellationToken cancellationToken)
    {
        PublishedCatalog = publicCatalog;
        return Task.CompletedTask;
    }

    public Task<RemoteExportJobRequest> PollNextJobAsync(CancellationToken cancellationToken) =>
        Task.FromResult(_incoming.Count > 0 ? _incoming.Dequeue() : null);

    public Task AckAsync(string jobId, CancellationToken cancellationToken)
    {
        AckedJobIds.Add(jobId);
        return Task.CompletedTask;
    }

    public Task ReportProgressAsync(string jobId, RemoteJobState state, ExportItemResult item, CancellationToken cancellationToken)
    {
        ProgressLog.Add($"{jobId}:{state}:{item?.ModelId}:{item?.Format}");
        return Task.CompletedTask;
    }

    public Task CompleteAsync(string jobId, ExportRunResult sanitizedResult, CancellationToken cancellationToken)
    {
        LastCompletedResult = sanitizedResult;
        return Task.CompletedTask;
    }

    public Task RevokeAsync(CancellationToken cancellationToken)
    {
        IsRevoked = true;
        return Task.CompletedTask;
    }
}

/// <summary>HTTP-транспорт к API NBIM (W1). Базовый URL и токен берутся из локальных учётных данных устройства.</summary>
public sealed class HttpRemoteExportTransport : IRemoteExportTransport
{
    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly string _deviceId;

    public HttpRemoteExportTransport(DeviceCredentials credentials)
    {
        if (credentials == null)
            throw new ArgumentNullException(nameof(credentials));
        _baseUrl = (credentials.ApiBaseUrl ?? "").TrimEnd('/');
        _deviceId = credentials.DeviceId;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", credentials.AccessToken);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("NPlugin-Manager/1.0");
    }

    public async Task<bool> HeartbeatAsync(CancellationToken cancellationToken)
    {
        using var response = await _http.PostAsync($"{_baseUrl}/api/v1/devices/{_deviceId}/heartbeat", null, cancellationToken);
        return response.IsSuccessStatusCode;
    }

    public async Task PublishCatalogAsync(RemoteCatalog publicCatalog, CancellationToken cancellationToken)
    {
        using var content = new StringContent(Json.Serialize(publicCatalog), Encoding.UTF8, "application/json");
        using var response = await _http.PutAsync($"{_baseUrl}/api/v1/devices/{_deviceId}/catalog", content, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    public async Task<RemoteExportJobRequest> PollNextJobAsync(CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync($"{_baseUrl}/api/v1/devices/{_deviceId}/jobs/next", cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NoContent)
            return null;
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync();
        return Json.Deserialize<RemoteExportJobRequest>(json);
    }

    public Task AckAsync(string jobId, CancellationToken cancellationToken) =>
        PostAsync($"/api/v1/jobs/{jobId}/ack", new { }, cancellationToken);

    public Task ReportProgressAsync(string jobId, RemoteJobState state, ExportItemResult item, CancellationToken cancellationToken) =>
        PostAsync($"/api/v1/jobs/{jobId}/progress", new { state = state.ToString(), item }, cancellationToken);

    public Task CompleteAsync(string jobId, ExportRunResult sanitizedResult, CancellationToken cancellationToken) =>
        PostAsync($"/api/v1/jobs/{jobId}/complete", sanitizedResult, cancellationToken);

    public Task RevokeAsync(CancellationToken cancellationToken) =>
        PostAsync($"/api/v1/devices/{_deviceId}/revoke", new { }, cancellationToken);

    private async Task PostAsync(string path, object body, CancellationToken cancellationToken)
    {
        using var content = new StringContent(Json.Serialize(body), Encoding.UTF8, "application/json");
        using var response = await _http.PostAsync(_baseUrl + path, content, cancellationToken);
        response.EnsureSuccessStatusCode();
    }
}
