using System;
using System.Text.Json.Serialization;

namespace NPlugin.Core.Catalog;

public static class JobErrorCodes
{
    public const string ValidationFailed = "VALIDATION_FAILED";
    public const string UnknownTemplate = "UNKNOWN_TEMPLATE";
    public const string UnsupportedSchemaVersion = "UNSUPPORTED_SCHEMA_VERSION";
    public const string DeviceMismatch = "DEVICE_MISMATCH";
    public const string CatalogRevisionMismatch = "CATALOG_REVISION_MISMATCH";
    public const string ProjectNotFound = "PROJECT_NOT_FOUND";
    public const string ModelNotAvailable = "MODEL_NOT_AVAILABLE";
    public const string Unauthorized = "UNAUTHORIZED";
    public const string TimedOut = "TIMED_OUT";
    public const string Cancelled = "CANCELLED";
    public const string ExecutionFailed = "EXECUTION_FAILED";
}

public sealed class JobErrorBody
{
    [JsonPropertyName("code")]
    public string Code { get; set; } = "";

    [JsonPropertyName("message")]
    public string Message { get; set; } = "";

    [JsonPropertyName("retryable")]
    public bool Retryable { get; set; }
}

public sealed class ErrorEnvelope
{
    [JsonPropertyName("error")]
    public JobErrorBody Error { get; set; } = new JobErrorBody();

    public static ErrorEnvelope Of(string code, string message, bool retryable = false) => new ErrorEnvelope
    {
        Error = new JobErrorBody { Code = code, Message = message ?? "", Retryable = retryable },
    };
}

public sealed class ValidatedJob
{
    public string JobId { get; set; } = "";
    public string IdempotencyKey { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public long CatalogRevision { get; set; }
    public string ProjectId { get; set; } = "";
    public string ModelGuid { get; set; } = "";
    public string TemplateId { get; set; } = "";
    public int TemplateVersion { get; set; }
    public string ArgumentsJson { get; set; } = "{}";
    public string RetryOf { get; set; } = "";
}
