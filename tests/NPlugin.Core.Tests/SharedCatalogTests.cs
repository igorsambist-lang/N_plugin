using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NPlugin.Core.Catalog;
using NPlugin.Core.Remote;
using Xunit;

namespace NPlugin.Core.Tests;

public class SharedCatalogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nplugin_catalog_tests_" + Guid.NewGuid().ToString("N"));

    public SharedCatalogTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    private static SharedCatalogManifest SampleManifest(string deviceId = "dev-1", long revision = 3) =>
        SharedCatalogBuilder.Build(deviceId, revision, "0.17.0", "abc123", new[]
        {
            new CatalogProject
            {
                Id = "proj-1",
                DisplayName = "NBIM_ЖК-Лисино_П_Корпус1",
                ModelGuid = "guid-1",
                RevitVersion = "2024",
                ExportPreset = new CatalogExportPreset
                {
                    Id = "preset-1",
                    Version = 1,
                    NameTemplate = "{Организация}_{Проект}_{Стадия}_{Модель}",
                },
            },
        });

    [Fact]
    public void DisplayName_СовпадаетСРезультатомПресетаИModelJsonExporter()
    {
        var preset = new ExportPreset { Id = "preset-1", Version = 1, NameTemplate = "{Организация}_{Проект}_{Стадия}_{Модель}" };
        var snapshot = new ModelParameterSnapshot
        {
            ModelFileName = "Корпус1.rvt",
            Parameters =
            {
                ["Организация"] = "NBIM",
                ["Проект"] = "ЖК-Лисино",
                ["Стадия"] = "П",
            },
        };

        var fromService = ProjectDisplayNameService.Resolve(preset, snapshot);
        var fromJsonExport = ModelJsonExporter.Build("proj-1", preset, snapshot, includeParameters: false);

        Assert.Equal("NBIM_ЖК-Лисино_П_Корпус1", fromService);
        Assert.Equal(fromService, fromJsonExport.DisplayName);
        Assert.Empty(fromJsonExport.Parameters);
    }

    [Fact]
    public void Manifest_ВалидируетсяПоЧерновойJsonSchema_ИОтклоняетЛишниеПоля()
    {
        var schemaPath = LocateRepoFile("contracts", "shared-catalog.schema.json");
        using var schemaDoc = JsonDocument.Parse(File.ReadAllText(schemaPath));
        var manifest = SampleManifest();

        using var manifestDoc = JsonDocument.Parse(Json.SerializeCompact(manifest));
        Assert.Null(JobRequestValidator.ValidateAgainstSchema(manifestDoc.RootElement, schemaDoc.RootElement, "manifest"));

        using var extraDoc = JsonDocument.Parse("{\"command\":\"rm -rf\",\"path\":\"C:\\\\secret\"}");
        Assert.NotNull(JobRequestValidator.ValidateAgainstSchema(extraDoc.RootElement, schemaDoc.RootElement, "manifest"));
    }

    [Fact]
    public void JobValidator_ОтклоняетНевалидныйJsonНеизвестныйШаблонИПоляКомандыПути()
    {
        var catalog = SampleManifest();

        Assert.False(JobRequestValidator.Validate("{bad json", catalog, out _, out var e1));
        Assert.Equal(JobErrorCodes.ValidationFailed, e1.Error.Code);

        var unknown = ValidJobJson().Replace("model.export", "shell.exec");
        Assert.False(JobRequestValidator.Validate(unknown, catalog, out _, out var e2));
        Assert.Equal(JobErrorCodes.UnknownTemplate, e2.Error.Code);

        var withCommand = ValidJobJson().Replace("\"arguments\":", "\"command\":\"calc.exe\",\"arguments\":");
        Assert.False(JobRequestValidator.Validate(withCommand, catalog, out _, out var e3));
        Assert.Equal(JobErrorCodes.ValidationFailed, e3.Error.Code);

        var badFormat = ValidJobJson().Replace("\"RvtDetached\"", "\"C:\\\\evil.exe\"");
        Assert.False(JobRequestValidator.Validate(badFormat, catalog, out _, out var e4));
        Assert.Equal(JobErrorCodes.ValidationFailed, e4.Error.Code);

        var foreignDevice = ValidJobJson().Replace("dev-1", "dev-2");
        Assert.False(JobRequestValidator.Validate(foreignDevice, catalog, out _, out var e5));
        Assert.Equal(JobErrorCodes.DeviceMismatch, e5.Error.Code);

        var staleRevision = ValidJobJson().Replace("\"catalog_revision\":3", "\"catalog_revision\":2");
        Assert.False(JobRequestValidator.Validate(staleRevision, catalog, out _, out var e6));
        Assert.Equal(JobErrorCodes.CatalogRevisionMismatch, e6.Error.Code);
        Assert.True(e6.Error.Retryable);
    }

    [Fact]
    public void JobValidator_ПринимаетКорректныеЗаданияОбаТипа()
    {
        var catalog = SampleManifest();
        Assert.True(JobRequestValidator.Validate(ValidJobJson(), catalog, out var job1, out _));
        Assert.Equal("ModelExportExecutor", JobTemplateRegistry.Find(job1.TemplateId, job1.TemplateVersion).ExecutorKey);

        var jsonJob = ValidJobJson()
            .Replace("model.export", "model.export.json")
            .Replace("\"arguments\":{\"formats\":[\"RvtDetached\"]}", "\"arguments\":{\"include_parameters\":true,\"parameter_names\":[\"Комментарии\"]}");
        Assert.True(JobRequestValidator.Validate(jsonJob, catalog, out var job2, out _));
        Assert.Equal("ModelExportJsonExecutor", JobTemplateRegistry.Find(job2.TemplateId, job2.TemplateVersion).ExecutorKey);
    }

    [Fact]
    public async Task Sync_Конфликт409ПовышаетRevisionИНеЗатираетНовуюВерсию()
    {
        var transport = new FakeCatalogTransport();
        transport.PutResponses.Enqueue(new CatalogUploadResponse { StatusCode = 409, ErrorCode = "CATALOG_CONFLICT" });
        transport.ServerState = new CatalogServerState { Exists = true, Revision = 10, ETag = "\"10\"" };
        transport.PutResponses.Enqueue(new CatalogUploadResponse { StatusCode = 200, ETag = "\"11\"" });

        var sync = new CatalogSyncService(transport, null, _ => TimeSpan.Zero);
        var error = await sync.SyncAsync(SampleManifest(revision: 3), "token", CancellationToken.None);

        Assert.Null(error);
        Assert.Equal(2, transport.PutCalls.Count);
        Assert.Equal("\"3\"", transport.PutCalls[0].IfMatch);
        Assert.Equal("\"11\"", transport.PutCalls[1].IfMatch);
        Assert.Contains("\"revision\":11", transport.PutCalls[1].Json);
        Assert.Equal(11, sync.LastKnownRevision);
    }

    [Fact]
    public async Task Sync_OfflineОграничиваетЧислоПопытокИСохраняетСнимокВDpapi()
    {
        var transport = new FakeCatalogTransport { ThrowNetwork = true };
        var pendingPath = Path.Combine(_dir, "pending.dat");
        var store = new PendingCatalogStore(pendingPath);
        var sync = new CatalogSyncService(transport, store, _ => TimeSpan.Zero);

        var error = await sync.SyncAsync(SampleManifest(), "token", CancellationToken.None);

        Assert.NotNull(error);
        Assert.True(error.Error.Retryable);
        Assert.Equal(5, transport.PutCalls.Count);
        Assert.NotNull(store.Load());
        Assert.DoesNotContain("NBIM_ЖК-Лисино", File.ReadAllText(pendingPath));
    }

    [Fact]
    public async Task Sync_При401ОстанавливаетОперацииИТребуетПовторнойПривязки()
    {
        var transport = new FakeCatalogTransport();
        transport.PutResponses.Enqueue(new CatalogUploadResponse { StatusCode = 401 });
        var sync = new CatalogSyncService(transport, null, _ => TimeSpan.Zero);

        var first = await sync.SyncAsync(SampleManifest(), "revoked-token", CancellationToken.None);
        Assert.Equal(JobErrorCodes.Unauthorized, first.Error.Code);
        Assert.True(sync.RequiresRepairing);

        var second = await sync.SyncAsync(SampleManifest(), "revoked-token", CancellationToken.None);
        Assert.Equal(JobErrorCodes.Unauthorized, second.Error.Code);
        Assert.Single(transport.PutCalls);
    }

    [Fact]
    public void Manifest_ОтклоняетЧужойDeviceIdИНеСодержитСекретовИПутей()
    {
        var manifest = SampleManifest("dev-1");
        Assert.False(SharedCatalogBuilder.Validate(manifest, "dev-other", out var error));
        Assert.Equal(JobErrorCodes.DeviceMismatch, error.Error.Code);

        Assert.True(SharedCatalogBuilder.Validate(manifest, "dev-1", out _));
        var json = Json.SerializeCompact(manifest);
        Assert.DoesNotContain(":\\\\", json);
        Assert.DoesNotContain("access_token", json);
    }

    private static string ValidJobJson() =>
        "{\"job_id\":\"job-1\",\"device_id\":\"dev-1\",\"catalog_revision\":3,\"project_id\":\"proj-1\",\"model_guid\":\"guid-1\",\"template_id\":\"model.export\",\"template_version\":1,\"arguments\":{\"formats\":[\"RvtDetached\"]}}";

    private static string LocateRepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray());
            if (File.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        throw new FileNotFoundException("Cannot locate " + string.Join("/", parts));
    }

    private sealed class FakeCatalogTransport : ICatalogTransport
    {
        public Queue<CatalogUploadResponse> PutResponses { get; } = new Queue<CatalogUploadResponse>();
        public CatalogServerState ServerState { get; set; } = new CatalogServerState();
        public bool ThrowNetwork { get; set; }
        public List<(string Json, string IfMatch)> PutCalls { get; } = new List<(string, string)>();

        public Task<CatalogUploadResponse> PutCatalogAsync(string deviceToken, string manifestJson, string ifMatch, CancellationToken cancellationToken)
        {
            PutCalls.Add((manifestJson, ifMatch));
            if (ThrowNetwork)
                throw new IOException("offline");
            return Task.FromResult(PutResponses.Count > 0 ? PutResponses.Dequeue() : new CatalogUploadResponse { StatusCode = 200 });
        }

        public Task<CatalogServerState> GetCatalogStateAsync(string deviceToken, CancellationToken cancellationToken) =>
            Task.FromResult(ServerState);
    }
}
