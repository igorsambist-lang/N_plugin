using System;
using System.IO;
using NPlugin.Core.Exporting;
using NPlugin.Core.Remote;
using Xunit;

namespace NPlugin.Core.Tests;

public class RemoteExportTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nplugin_remote_tests_" + Guid.NewGuid().ToString("N"));

    public RemoteExportTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void Dpapi_ШифруетИРасшифровываетДанныеТекущегоПользователя()
    {
        var plain = "secret-token-12345";
        var encrypted = Dpapi.Protect(plain);
        Assert.NotEqual(plain, System.Text.Encoding.UTF8.GetString(encrypted));
        Assert.Equal(plain, Dpapi.UnprotectToString(encrypted));
    }

    [Fact]
    public void Pairing_ГенерируетPkceИКод_ИХранитТокеныВЗашифрованномВиде()
    {
        var pkce = DevicePairingService.CreatePkce();
        Assert.True(pkce.CodeVerifier.Length >= 40);
        Assert.NotEqual(pkce.CodeVerifier, pkce.CodeChallenge);

        var service = new DevicePairingService(Path.Combine(_dir, "device.dat"));
        var offer = service.CreatePairingOffer("dev-1");
        Assert.Equal(9, offer.Code.Length);
        Assert.Contains("code=", offer.ToQrPayload());

        service.SaveCredentials(new DeviceCredentials
        {
            DeviceId = "dev-1",
            MachineName = "PC-1",
            AccessToken = "plain-access-token",
            ApiBaseUrl = "https://api.example.test",
        });

        var rawBytes = File.ReadAllBytes(Path.Combine(_dir, "device.dat"));
        Assert.DoesNotContain("plain-access-token", System.Text.Encoding.UTF8.GetString(rawBytes));
        Assert.Equal("plain-access-token", service.LoadCredentials().AccessToken);

        service.RevokeLocal();
        Assert.Null(service.LoadCredentials());
    }

    [Fact]
    public void Catalog_ПроверяетВерсиюШаблонаМоделиИФорматы_ИНеРаскрываетПути()
    {
        var store = new RemoteCatalogStore(Path.Combine(_dir, "catalog.json"));
        store.Save(new RemoteCatalog
        {
            Templates =
            {
                new RemoteTemplateDescriptor
                {
                    TemplateId = "tpl-1",
                    TemplateVersion = 2,
                    Name = "Object export",
                    RevitVersion = "2024",
                    AllowedFormats = { "NWC" },
                    AllowedModelIds = { "m-1" },
                    OutputDir = @"D:\Secret\Out",
                },
            },
            Models =
            {
                new RemoteModelDescriptor { ModelId = "m-1", DisplayName = "House.rvt", Path = @"D:\Secret\House.rvt" },
            },
        });

        var pub = store.Load().ToPublicCatalog();
        Assert.Equal("", pub.Templates[0].OutputDir);
        Assert.Equal("", pub.Models[0].Path);

        var mismatch = Assert.Throws<RemoteApiException>(() => store.BuildJobRequest(new RemoteExportJobRequest
        {
            TemplateId = "tpl-1", TemplateVersion = 1, ModelIds = { "m-1" }, Formats = { "NWC" },
        }));
        Assert.Equal(ExportErrorCode.TemplateVersionMismatch, mismatch.Code);

        var badModel = Assert.Throws<RemoteApiException>(() => store.BuildJobRequest(new RemoteExportJobRequest
        {
            TemplateId = "tpl-1", TemplateVersion = 2, ModelIds = { "m-2" }, Formats = { "NWC" },
        }));
        Assert.Equal(ExportErrorCode.UnauthorizedModel, badModel.Code);

        var badFormat = Assert.Throws<RemoteApiException>(() => store.BuildJobRequest(new RemoteExportJobRequest
        {
            TemplateId = "tpl-1", TemplateVersion = 2, ModelIds = { "m-1" }, Formats = { "IFC" },
        }));
        Assert.Equal(ExportErrorCode.InvalidFormat, badFormat.Code);

        var valid = store.BuildJobRequest(new RemoteExportJobRequest
        {
            TemplateId = "tpl-1", TemplateVersion = 2, ModelIds = { "m-1" }, Formats = { "NWC" },
        });
        Assert.Equal(@"D:\Secret\House.rvt", valid.Models[0].Path);
        Assert.Equal(@"D:\Secret\Out", valid.OutputDir);
    }

    [Fact]
    public void Queue_ДедуплицируетПовторыИстекаетПоСрокуИПрерываетПриПерезапуске()
    {
        var queue = new RemoteJobQueue(Path.Combine(_dir, "jobs.json"));
        var request = new RemoteExportJobRequest
        {
            JobId = "job-1",
            IdempotencyKey = "idem-1",
            TemplateId = "tpl-1",
            TemplateVersion = 1,
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(5),
        };

        var first = queue.Enqueue(request);
        var duplicate = queue.Enqueue(request);
        Assert.False(first.IsDuplicate);
        Assert.True(duplicate.IsDuplicate);
        Assert.Single(queue.GetAll());

        var expired = queue.Enqueue(new RemoteExportJobRequest
        {
            JobId = "job-expired",
            IdempotencyKey = "idem-expired",
            ExpiresAtUtc = DateTime.UtcNow.AddSeconds(-1),
        });
        Assert.Equal(RemoteJobState.Expired, expired.State);

        Assert.True(queue.TryClaimNext(out var claimed));
        Assert.Equal("job-1", claimed.JobId);
        Assert.Equal(RemoteJobState.Acknowledged, claimed.State);

        var recovered = new RemoteJobQueue(Path.Combine(_dir, "jobs.json"));
        Assert.Equal(1, recovered.RecoverAfterRestart());
        Assert.Equal(RemoteJobState.Interrupted, recovered.Get("job-1").State);
        Assert.False(recovered.TryClaimNext(out _));

        var partial = new ExportRunResult { JobId = "job-2" };
        partial.Items.Add(new ExportItemResult { Outcome = ExportItemOutcome.Succeeded });
        partial.Items.Add(new ExportItemResult { Outcome = ExportItemOutcome.Failed, ErrorCode = ExportErrorCode.FileNotFound });
        partial.Status = partial.ComputeStatus();
        recovered.Complete("job-1", partial);
        Assert.Equal(RemoteJobState.PartiallySucceeded, recovered.Get("job-1").State);
    }
}
