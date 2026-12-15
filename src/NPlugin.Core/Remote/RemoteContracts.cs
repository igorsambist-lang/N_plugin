using System;
using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.Exporting;

namespace NPlugin.Core.Remote;

public enum RemoteDeviceStatus
{
    Unpaired,
    Pairing,
    Online,
    Offline,
    Revoked
}

public enum RemoteJobState
{
    Queued,
    Acknowledged,
    StartingRevit,
    Running,
    Succeeded,
    PartiallySucceeded,
    Failed,
    Canceled,
    Expired,
    Interrupted
}

public sealed class DeviceCredentials
{
    public string DeviceId { get; set; } = "";
    public string MachineName { get; set; } = "";
    public string AccessToken { get; set; } = "";
    public string RefreshToken { get; set; } = "";
    public DateTime ExpiresAtUtc { get; set; }
    public string ApiBaseUrl { get; set; } = "";
}

public sealed class RemoteModelDescriptor
{
    public string ModelId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Path { get; set; } = "";
}

public sealed class RemoteTemplateDescriptor
{
    public string TemplateId { get; set; } = "";
    public int TemplateVersion { get; set; } = 1;
    public string Name { get; set; } = "";
    public string RevitVersion { get; set; } = "";
    public List<string> AllowedFormats { get; set; } = new List<string>();
    public List<string> AllowedModelIds { get; set; } = new List<string>();
    public string OutputDir { get; set; } = "";
}

public sealed class RemoteCatalog
{
    public string DeviceId { get; set; } = "";
    public DateTime PublishedAtUtc { get; set; } = DateTime.UtcNow;
    public List<RemoteTemplateDescriptor> Templates { get; set; } = new List<RemoteTemplateDescriptor>();
    public List<RemoteModelDescriptor> Models { get; set; } = new List<RemoteModelDescriptor>();

    /// <summary>Публичное представление каталога без локальных путей к файлам и папкам вывода.</summary>
    public RemoteCatalog ToPublicCatalog()
    {
        return new RemoteCatalog
        {
            DeviceId = DeviceId,
            PublishedAtUtc = PublishedAtUtc,
            Templates = Templates.Select(t => new RemoteTemplateDescriptor
            {
                TemplateId = t.TemplateId,
                TemplateVersion = t.TemplateVersion,
                Name = t.Name,
                RevitVersion = t.RevitVersion,
                AllowedFormats = t.AllowedFormats.ToList(),
                AllowedModelIds = t.AllowedModelIds.ToList(),
                OutputDir = "",
            }).ToList(),
            Models = Models.Select(m => new RemoteModelDescriptor
            {
                ModelId = m.ModelId,
                DisplayName = m.DisplayName,
                Path = "",
            }).ToList(),
        };
    }
}

public sealed class RemoteExportJobRequest
{
    public string JobId { get; set; } = Guid.NewGuid().ToString("N");
    public string IdempotencyKey { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string TemplateId { get; set; } = "";
    public int TemplateVersion { get; set; }
    public List<string> ModelIds { get; set; } = new List<string>();
    public List<string> Formats { get; set; } = new List<string>();
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAtUtc { get; set; } = DateTime.UtcNow.AddMinutes(15);
}

public sealed class RemoteJobRecord
{
    public string JobId { get; set; } = "";
    public string IdempotencyKey { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string TemplateId { get; set; } = "";
    public int TemplateVersion { get; set; } = 1;
    public List<string> ModelIds { get; set; } = new List<string>();
    public List<string> Formats { get; set; } = new List<string>();
    public RemoteJobState State { get; set; } = RemoteJobState.Queued;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAtUtc { get; set; }
    public DateTime? StartedAtUtc { get; set; }
    public DateTime? FinishedAtUtc { get; set; }
    public List<ExportItemResult> Items { get; set; } = new List<ExportItemResult>();
    public ExportErrorCode LastErrorCode { get; set; } = ExportErrorCode.None;
    public string LastErrorMessage { get; set; } = "";
    public bool IsDuplicate { get; set; }

    public RemoteJobRecord Clone() => new RemoteJobRecord
    {
        JobId = JobId,
        IdempotencyKey = IdempotencyKey,
        DeviceId = DeviceId,
        TemplateId = TemplateId,
        TemplateVersion = TemplateVersion,
        ModelIds = ModelIds.ToList(),
        Formats = Formats.ToList(),
        State = State,
        CreatedAtUtc = CreatedAtUtc,
        ExpiresAtUtc = ExpiresAtUtc,
        StartedAtUtc = StartedAtUtc,
        FinishedAtUtc = FinishedAtUtc,
        Items = Items.ToList(),
        LastErrorCode = LastErrorCode,
        LastErrorMessage = LastErrorMessage,
        IsDuplicate = IsDuplicate,
    };
}

public sealed class RemoteApiException : Exception
{
    public ExportErrorCode Code { get; }

    public RemoteApiException(ExportErrorCode code, string message) : base(message)
    {
        Code = code;
    }
}
