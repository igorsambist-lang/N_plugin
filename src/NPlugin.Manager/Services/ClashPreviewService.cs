using System;
using System.IO;
using System.Linq;
using NPlugin.Core;
using NPlugin.Core.ClashAnalysis;
using NPlugin.Core.Coordination;

namespace NPlugin.Manager.Services;

public sealed class ClashPreviewService
{
    private readonly ClashAnalysisRunService _runs;

    public ClashPreviewService(ClashAnalysisRunService runs)
    {
        _runs = runs ?? throw new ArgumentNullException(nameof(runs));
    }

    public static string PreviewPath => ClashPreviewPath.Current();
    public string OwnerId { get; } = Guid.NewGuid().ToString("N");

    public void Show(CoordinationTask task, ClashAnalysisSnapshot snapshot, AnalyticalResult result, SolutionCandidate candidate)
    {
        if (candidate == null || candidate.Translation == null && candidate.ProposedCenterline.Count < 2)
            throw new InvalidOperationException("У кандидата нет проверяемого вектора или траектории.");
        var geometry = _runs.CachedGeometry(task, snapshot);
        var index = new GeometrySnapshotIndex(geometry);
        var target = new[] { result.Record.ElementA, result.Record.ElementB }.FirstOrDefault(element => SameIdentity(element.Identity, candidate.Target));
        var element = index.Find(target);
        if (element?.Bounds == null) throw new InvalidOperationException("Не найден исходный габарит цели в кэше геометрии.");
        var proposedBounds = candidate.ProposedBounds ?? (candidate.Translation == null ? null : element.Bounds.Translate(candidate.Translation));
        var preview = new ClashPreviewDocument
        {
            PreviewOwnerId = OwnerId,
            ProjectId = snapshot.Manifest.ProjectId,
            SourceRunId = snapshot.Manifest.SourceRunId,
            AnalysisRunId = snapshot.Manifest.AnalysisRunId,
            ResultId = result.ResultId,
            CandidateId = candidate.CandidateId,
            SourceSnapshotSha256 = snapshot.Manifest.SourceSnapshotSha256,
            ModelSha256 = snapshot.Manifest.SourceModelSha256.Values.Where(value => !string.IsNullOrWhiteSpace(value)).ToList(),
            Item = new ClashPreviewItem
            {
                Validation = candidate.GeometryValidation,
                OriginalBounds = element.Bounds,
                ProposedBounds = proposedBounds,
                ProposedCenterline = candidate.ProposedCenterline,
                Translation = candidate.Translation,
                Label = candidate.Translation == null
                    ? "СХЕМА · " + candidate.GeometryValidation + " · траектория, точек: " + candidate.ProposedCenterline.Count
                    : "СХЕМА · " + candidate.GeometryValidation + " · ΔX=" + candidate.Translation.X.ToString("0.###") +
                      " ΔY=" + candidate.Translation.Y.ToString("0.###") + " ΔZ=" + candidate.Translation.Z.ToString("0.###") + " мм",
            },
        };
        Directory.CreateDirectory(Path.GetDirectoryName(PreviewPath));
        var temporary = PreviewPath + "." + OwnerId + ".tmp";
        File.WriteAllText(temporary, Json.Serialize(preview));
        if (File.Exists(PreviewPath)) File.Replace(temporary, PreviewPath, null);
        else File.Move(temporary, PreviewPath);
    }

    public void Clear()
    {
        if (!File.Exists(PreviewPath)) return;
        var current = Json.Deserialize<ClashPreviewDocument>(File.ReadAllText(PreviewPath));
        if (current?.PreviewOwnerId != OwnerId) return;
        var clear = PreviewPath + "." + OwnerId + ".clear";
        File.Move(PreviewPath, clear);
        File.Delete(clear);
    }

    private static bool SameIdentity(ClashElementIdentity left, ClashElementIdentity right)
    {
        if (left == null || right == null || left.ModelId != right.ModelId) return false;
        if (!string.IsNullOrWhiteSpace(left.UniqueId) && left.UniqueId == right.UniqueId && left.LinkInstanceId == right.LinkInstanceId) return true;
        return !string.IsNullOrWhiteSpace(left.StableItemGuid) && left.StableItemGuid == right.StableItemGuid;
    }
}
