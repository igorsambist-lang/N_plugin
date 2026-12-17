using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace NPlugin.Core.Exporting;

public enum ExportJobSource
{
    Manual,
    Scheduled,
    Remote,
    Loopback
}

public enum ExportRunStatus
{
    Succeeded,
    PartiallySucceeded,
    Failed,
    Canceled
}

public enum ExportItemOutcome
{
    Succeeded,
    Failed,
    Skipped,
    Canceled
}

public enum ExportErrorCode
{
    None,
    FileNotFound,
    OutputPathUnavailable,
    InvalidFormat,
    ViewNotFound,
    RevitBusy,
    RevitUnavailable,
    StartupTimeout,
    TemplateVersionMismatch,
    UnauthorizedModel,
    JobExpired,
    Canceled,
    ExportFailed
}

public sealed class ExportJobView
{
    public bool IsExport { get; set; } = true;
    public string ViewName { get; set; } = "";
    public string OutputName { get; set; } = "";
}

public sealed class ExportJobModel
{
    public string ModelId { get; set; } = "";
    public string Path { get; set; } = "";
    public string OutputName { get; set; } = "";
    public string NwcOutputDir { get; set; } = "";
    public string IfcOutputDir { get; set; } = "";
    public string RvtOutputFile { get; set; } = "";
    public List<string> Formats { get; set; } = new List<string>();
    public List<ExportJobView> Views { get; set; } = new List<ExportJobView>();
    public ExportOptionsSettings Options { get; set; } = new ExportOptionsSettings();
}

/// <summary>Явный вход выполнения экспорта: шаблон и его версия, модели, форматы и ID задания.</summary>
public sealed class ExportJobRequest
{
    public string JobId { get; set; } = Guid.NewGuid().ToString("N");
    public string TemplateId { get; set; } = "";
    public int TemplateVersion { get; set; } = 1;
    public ExportJobSource Source { get; set; } = ExportJobSource.Manual;
    public Catalog.ExportPreset Preset { get; set; }
    public string OutputDir { get; set; } = "";
    public List<ExportJobModel> Models { get; set; } = new List<ExportJobModel>();
    public DateTime RequestedAtUtc { get; set; } = DateTime.UtcNow;
    public int TimeoutSeconds { get; set; } = 1800;
    public string HeavyWorkOwnerToken { get; set; } = "";
}

public sealed class ExportItemResult
{
    public string ModelId { get; set; } = "";
    public string ModelPath { get; set; } = "";
    public string Format { get; set; } = "";
    public ExportItemOutcome Outcome { get; set; }
    public ExportErrorCode ErrorCode { get; set; } = ExportErrorCode.None;
    public string ErrorMessage { get; set; } = "";
    public List<string> OutputFiles { get; set; } = new List<string>();
    public long DurationMs { get; set; }
}

public sealed class ExportRunResult
{
    public string JobId { get; set; } = "";
    public string TemplateId { get; set; } = "";
    public int TemplateVersion { get; set; } = 1;
    public ExportJobSource Source { get; set; }
    public DateTime StartedAtUtc { get; set; }
    public DateTime FinishedAtUtc { get; set; }
    public ExportRunStatus Status { get; set; }
    public List<ExportItemResult> Items { get; set; } = new List<ExportItemResult>();

    public int TotalCount => Items.Count;
    public int SucceededCount => Items.Count(i => i.Outcome == ExportItemOutcome.Succeeded);
    public int FailedCount => Items.Count(i => i.Outcome == ExportItemOutcome.Failed);
    public int SkippedCount => Items.Count(i => i.Outcome == ExportItemOutcome.Skipped);
    public int CanceledCount => Items.Count(i => i.Outcome == ExportItemOutcome.Canceled);

    public ExportRunStatus ComputeStatus()
    {
        if (Items.Count == 0 || (SucceededCount == 0 && FailedCount == 0 && (CanceledCount > 0 ||
            Items.All(item => item.Outcome == ExportItemOutcome.Skipped && item.ErrorCode == ExportErrorCode.Canceled))))
            return ExportRunStatus.Canceled;
        if (SucceededCount == 0 && FailedCount == 0 && SkippedCount > 0 && Items.All(item => item.ErrorCode == ExportErrorCode.Canceled))
            return ExportRunStatus.Canceled;
        if (FailedCount == 0 && CanceledCount == 0)
            return ExportRunStatus.Succeeded;
        return SucceededCount > 0 ? ExportRunStatus.PartiallySucceeded : ExportRunStatus.Failed;
    }

    /// <summary>Копия результата без локальных путей — для передачи удалённому клиенту.</summary>
    public ExportRunResult ToSanitized()
    {
        return new ExportRunResult
        {
            JobId = JobId,
            TemplateId = TemplateId,
            TemplateVersion = TemplateVersion,
            Source = Source,
            StartedAtUtc = StartedAtUtc,
            FinishedAtUtc = FinishedAtUtc,
            Status = Status,
            Items = Items.Select(i => new ExportItemResult
            {
                ModelId = i.ModelId,
                ModelPath = "",
                Format = i.Format,
                Outcome = i.Outcome,
                ErrorCode = i.ErrorCode,
                ErrorMessage = SanitizeMessage(i.ErrorMessage, i.ModelPath),
                OutputFiles = i.OutputFiles.Select(f => System.IO.Path.GetFileName(f)).ToList(),
                DurationMs = i.DurationMs,
            }).ToList(),
        };
    }

    private static string SanitizeMessage(string message, string path)
    {
        if (string.IsNullOrEmpty(message))
            return "";
        return string.IsNullOrEmpty(path) ? message : message.Replace(path, "<model>");
    }
}

public static class ModelIdentity
{
    public static string HashPath(string path)
    {
        var normalized = (path ?? "").Trim().Replace('/', '\\').ToUpperInvariant();
        using (var sha = SHA256.Create())
        {
            var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(normalized));
            var hex = BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
            return hex.Substring(0, 16);
        }
    }
}
