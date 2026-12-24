using System;
using System.Collections.Generic;
using System.IO;

namespace NPlugin.Core.ClashAnalysis;

public static class ClashPreviewPath
{
    public static string Current()
    {
        var custom = Environment.GetEnvironmentVariable("NPLUGIN_PREVIEW_PATH");
        return !string.IsNullOrWhiteSpace(custom) ? Path.GetFullPath(custom) : Path.Combine(Paths.BaseDir, "navisworks-preview", "active.json");
    }
}

public sealed class ClashPreviewDocument
{
    public string SchemaVersion { get; set; } = "1.0";
    public string PreviewOwnerId { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string SourceRunId { get; set; } = "";
    public string AnalysisRunId { get; set; } = "";
    public string ResultId { get; set; } = "";
    public string CandidateId { get; set; } = "";
    public string SourceSnapshotSha256 { get; set; } = "";
    public List<string> ModelSha256 { get; set; } = new List<string>();
    public string CoordinateFrameId { get; set; } = "NavisworksDocumentWorld";
    public string Units { get; set; } = "mm";
    public string DisplayMode { get; set; } = "SchematicLines";
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public ClashPreviewItem Item { get; set; }
}

public sealed class ClashPreviewItem
{
    public ProposalValidation Validation { get; set; }
    public GeometryBoundingBox OriginalBounds { get; set; }
    public GeometryBoundingBox ProposedBounds { get; set; }
    public List<ClashPointMillimeters> ProposedCenterline { get; set; } = new List<ClashPointMillimeters>();
    public ClashVectorMillimeters Translation { get; set; }
    public string Label { get; set; } = "";
}
