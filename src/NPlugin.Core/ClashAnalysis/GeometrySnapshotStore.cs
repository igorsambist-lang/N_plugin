using System;
using System.IO;
using System.Text;

namespace NPlugin.Core.ClashAnalysis;

public sealed class GeometrySnapshotStore
{
    private readonly string _root;

    public GeometrySnapshotStore(string reportsRoot)
    {
        if (string.IsNullOrWhiteSpace(reportsRoot)) throw new ArgumentNullException(nameof(reportsRoot));
        _root = reportsRoot;
    }

    public string RelativePath(string projectId, string sourceRunId, string snapshotId) =>
        "_History/" + projectId + "/" + sourceRunId + "/Analysis/geometry-cache/" + snapshotId + ".json";

    public string PathFor(string projectId, string sourceRunId, string snapshotId) => Path.Combine(_root,
        "_History", projectId, sourceRunId, "Analysis", "geometry-cache", snapshotId + ".json");

    public AnalysisGeometrySnapshot Load(string projectId, string sourceRunId, string snapshotId, string expectedNwfHash)
    {
        var path = PathFor(projectId, sourceRunId, snapshotId);
        if (!File.Exists(path)) return null;
        var snapshot = Json.Deserialize<AnalysisGeometrySnapshot>(File.ReadAllText(path));
        if (snapshot == null || snapshot.SnapshotId != snapshotId || snapshot.SourceNwfSha256 != expectedNwfHash)
            throw new InvalidDataException("Снимок геометрии не соответствует SnapshotId или NWF SHA-256.");
        return snapshot;
    }

    public void Save(AnalysisGeometrySnapshot snapshot, string projectId, string sourceRunId)
    {
        if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
        if (string.IsNullOrWhiteSpace(snapshot.SnapshotId) || string.IsNullOrWhiteSpace(snapshot.SourceNwfSha256))
            throw new InvalidDataException("SnapshotId и SourceNwfSha256 обязательны для кэша геометрии.");
        var path = PathFor(projectId, sourceRunId, snapshot.SnapshotId);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        if (File.Exists(path))
        {
            var existing = Load(projectId, sourceRunId, snapshot.SnapshotId, snapshot.SourceNwfSha256);
            if (existing.CoverageComplete != snapshot.CoverageComplete || existing.Elements.Count != snapshot.Elements.Count)
                throw new InvalidDataException("Кэш геометрии с тем же SnapshotId имеет другое содержимое.");
            return;
        }
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                System.Text.Json.JsonSerializer.Serialize(stream, snapshot, new System.Text.Json.JsonSerializerOptions { WriteIndented = false });
                stream.Flush(true);
            }
            File.Move(temporary, path);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public static string CreateSnapshotId(string nwfHash, string extractorVersion, int triangleLimitPerElement = 250000, int triangleLimitTotal = 1000000)
    {
        var bytes = Convert.FromBase64String(ClashAnalysisHash.Text((nwfHash ?? "") + "|" + (extractorVersion ?? "") + "|" + triangleLimitPerElement + "|" + triangleLimitTotal));
        return "GEO-" + BitConverter.ToString(bytes, 0, 16).Replace("-", "").ToLowerInvariant();
    }
}
