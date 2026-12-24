using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using NPlugin.Core;
using NPlugin.Core.ClashAnalysis;

namespace NPlugin.ClashAnalysis.Reporting;

public sealed class BcfExportResult
{
    public string SchemaVersion { get; set; } = "1.0";
    public string BcfVersion { get; set; } = "2.1";
    public string ProjectId { get; set; } = "";
    public string SourceRunId { get; set; } = "";
    public string AnalysisRunId { get; set; } = "";
    public string Path { get; set; } = "";
    public string FileSha256 { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public int TopicCount { get; set; }
    public int TopicsWithoutPoint { get; set; }
    public int ComponentReferences { get; set; }
    public int ComponentsWithoutIdentity { get; set; }
    public string Scope { get; set; } = "Active results only; authorized exceptions excluded; unconfirmed false-positive candidates retained.";
    public string ViewpointBasis { get; set; } = "Synthetic perspective camera from clash point; no Navisworks saved view or snapshot.";
}

public static class ClashAnalysisBcfWriter
{
    public static BcfExportResult Write(ClashAnalysisSnapshot snapshot, string directory)
    {
        if (snapshot?.Manifest == null) throw new ArgumentNullException(nameof(snapshot));
        if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentNullException(nameof(directory));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "analysis.bcf");
        var temporary = Path.Combine(directory, "analysis." + Guid.NewGuid().ToString("N") + ".tmp.bcf");
        var active = snapshot.Results.Where(ClashAnalysisReportWriter.IsActive).ToList();
        var result = new BcfExportResult
        {
            ProjectId = snapshot.Manifest.ProjectId,
            SourceRunId = snapshot.Manifest.SourceRunId,
            AnalysisRunId = snapshot.Manifest.AnalysisRunId,
            Path = path,
            TopicCount = active.Count,
            TopicsWithoutPoint = active.Count(item => item.Record.PointMillimeters == null),
            ComponentReferences = active.Sum(item => ComponentIdentityCount(item.Record.ElementA) + ComponentIdentityCount(item.Record.ElementB)),
            ComponentsWithoutIdentity = active.Count * 2 - active.Sum(item => ComponentIdentityCount(item.Record.ElementA) + ComponentIdentityCount(item.Record.ElementB)),
        };
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, false, new UTF8Encoding(false)))
            {
                XmlEntry(archive, "bcf.version", new XDocument(new XDeclaration("1.0", "utf-8", null),
                    new XElement("Version", new XAttribute("VersionId", "2.1"), new XElement("DetailedVersion", "2.1"))));
                for (var index = 0; index < active.Count; index++) Topic(archive, snapshot, active[index], index);
            }
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        result.FileSha256 = ClashAnalysisHash.File(path);
        File.WriteAllText(Path.Combine(directory, "bcf-export.json"), Json.Serialize(result), new UTF8Encoding(false));
        return result;
    }

    private static void Topic(ZipArchive archive, ClashAnalysisSnapshot snapshot, AnalyticalResult result, int index)
    {
        var id = StableGuid(snapshot.Manifest.AnalysisRunId + "|" + result.ResultId);
        var viewpointId = StableGuid(id + "|viewpoint");
        var folder = id + "/";
        archive.CreateEntry(folder);
        XmlEntry(archive, folder + "markup.bcf", Markup(snapshot, result, id, viewpointId, index));
        XmlEntry(archive, folder + "viewpoint.bcfv", Viewpoint(snapshot, result, viewpointId));
    }

    private static XDocument Markup(ClashAnalysisSnapshot snapshot, AnalyticalResult result, string id, string viewpointId, int index)
    {
        var record = result.Record;
        var manifest = snapshot.Manifest;
        var created = manifest.CompletedAtUtc ?? manifest.CreatedAtUtc;
        var topic = new XElement("Topic",
            new XAttribute("Guid", id),
            new XAttribute("TopicType", record.Source.Kind.ToString()),
            new XAttribute("TopicStatus", result.Review.State.ToString()));
        topic.Add(new XElement("ReferenceLink", "nplugin://clash-analysis/" + EscapeUri(manifest.ProjectId) + "/" + EscapeUri(manifest.SourceRunId) + "/" +
            EscapeUri(manifest.AnalysisRunId) + "/" + EscapeUri(result.ResultId)));
        topic.Add(new XElement("Title", result.ResultId + " · " + Name(record.ElementA) + " / " + Name(record.ElementB)));
        topic.Add(new XElement("Priority", result.EffectiveSeverity.ToString()));
        topic.Add(new XElement("Index", index));
        topic.Add(new XElement("Labels", result.EffectiveClassification.ToString()));
        topic.Add(new XElement("Labels", result.Assessment.Disposition.ToString()));
        topic.Add(new XElement("Labels", record.Source.Kind.ToString()));
        if (!string.IsNullOrWhiteSpace(result.AnalyticalGroupId)) topic.Add(new XElement("Labels", "Group:" + result.AnalyticalGroupId));
        topic.Add(new XElement("CreationDate", Date(created)));
        topic.Add(new XElement("CreationAuthor", "N Plugin Clash Analysis"));
        if (result.Review.AtUtc.HasValue && !string.IsNullOrWhiteSpace(result.Review.Author))
        {
            topic.Add(new XElement("ModifiedDate", Date(result.Review.AtUtc.Value)));
            topic.Add(new XElement("ModifiedAuthor", result.Review.Author));
        }
        topic.Add(new XElement("Description", Description(snapshot, result)));
        var comments = Comments(result, viewpointId, created).ToList();
        var markup = new XElement("Markup", topic, comments,
            new XElement("Viewpoints", new XAttribute("Guid", viewpointId), new XElement("Viewpoint", "viewpoint.bcfv"), new XElement("Index", 0)));
        return Document(markup);
    }

    private static IEnumerable<XElement> Comments(AnalyticalResult result, string viewpointId, DateTime created)
    {
        var evidence = string.Join(" | ", result.Assessment.Evidence.Select(item => item.RuleId + ": " + item.Message));
        var text = "Classification=" + result.EffectiveClassification + "; Severity=" + result.EffectiveSeverity +
            "; Disposition=" + result.Assessment.Disposition + ".\n" + evidence;
        if (!string.IsNullOrWhiteSpace(result.Review.Comment))
            text += "\nCoordinator: " + result.Review.Comment + "\nReasonCode: " + result.Review.ReasonCode + "\nEvidence: " + result.Review.EvidenceReference;
        var author = string.IsNullOrWhiteSpace(result.Review.Author) ? "N Plugin Clash Analysis" : result.Review.Author;
        var date = result.Review.AtUtc ?? created;
        yield return new XElement("Comment", new XAttribute("Guid", StableGuid(result.ResultId + "|comment")),
            new XElement("Date", Date(date)), new XElement("Author", author), new XElement("Comment", text),
            new XElement("Viewpoint", new XAttribute("Guid", viewpointId)));
    }

    private static XDocument Viewpoint(ClashAnalysisSnapshot snapshot, AnalyticalResult result, string viewpointId)
    {
        var components = new XElement("Components",
            new XElement("Selection", Component(result.Record.ElementA, snapshot.Manifest.SourceRunId), Component(result.Record.ElementB, snapshot.Manifest.SourceRunId)),
            new XElement("Visibility", new XAttribute("DefaultVisibility", true)));
        var root = new XElement("VisualizationInfo", new XAttribute("Guid", viewpointId), components);
        var point = result.Record.PointMillimeters;
        if (point != null)
        {
            var camera = Meters(point.X, point.Y - 5000, point.Z + 2000);
            var direction = Normalize(0, 5000, -2000);
            root.Add(new XElement("PerspectiveCamera",
                PointElement("CameraViewPoint", camera), DirectionElement("CameraDirection", direction), DirectionElement("CameraUpVector", new[] { 0.0, 0.0, 1.0 }),
                new XElement("FieldOfView", "50")));
            var lines = CandidateLines(result).ToList();
            if (lines.Count > 0) root.Add(new XElement("Lines", lines));
        }
        return Document(root);
    }

    private static IEnumerable<XElement> CandidateLines(AnalyticalResult result)
    {
        var candidate = result.Candidates.SingleOrDefault(item => item.CandidateId == result.Review.SelectedCandidateId);
        var point = result.Record.PointMillimeters;
        if (candidate == null || point == null) yield break;
        if (candidate.ProposedCenterline != null && candidate.ProposedCenterline.Count > 1)
        {
            for (var index = 1; index < candidate.ProposedCenterline.Count; index++)
                yield return Line(candidate.ProposedCenterline[index - 1], candidate.ProposedCenterline[index]);
        }
        else if (candidate.Translation != null)
            yield return Line(point, new ClashPointMillimeters
            {
                X = point.X + candidate.Translation.X,
                Y = point.Y + candidate.Translation.Y,
                Z = point.Z + candidate.Translation.Z,
            });
    }

    private static XElement Line(ClashPointMillimeters start, ClashPointMillimeters end) => new XElement("Line",
        PointElement("StartPoint", Meters(start.X, start.Y, start.Z)), PointElement("EndPoint", Meters(end.X, end.Y, end.Z)));

    private static XElement Component(ClashElementAnalysis element, string runId)
    {
        if (!HasComponentIdentity(element)) return null;
        var identity = element.Identity;
        var localId = !string.IsNullOrWhiteSpace(identity?.UniqueId) ? identity.UniqueId :
            !string.IsNullOrWhiteSpace(identity?.StableItemGuid) && identity.StableItemGuid != Guid.Empty.ToString() ? identity.StableItemGuid : identity?.InstancePath ?? "";
        var component = new XElement("Component");
        if (IsIfcGuid(element.IfcGuid)) component.Add(new XAttribute("IfcGuid", element.IfcGuid));
        component.Add(new XElement("OriginatingSystem", "N Plugin Navisworks " + runId));
        if (!string.IsNullOrWhiteSpace(identity?.ModelId) && !string.IsNullOrWhiteSpace(localId))
            component.Add(new XElement("AuthoringToolId", identity.ModelId + ":" + string.Join("/", element.LinkInstancePath ?? new List<string>()) + ":" + localId));
        return component;
    }

    private static int ComponentIdentityCount(ClashElementAnalysis element) => HasComponentIdentity(element) ? 1 : 0;

    private static bool HasComponentIdentity(ClashElementAnalysis element)
    {
        if (element == null) return false;
        if (IsIfcGuid(element.IfcGuid)) return true;
        if (element.Identity == null || string.IsNullOrWhiteSpace(element.Identity.ModelId)) return false;
        return !string.IsNullOrWhiteSpace(element.Identity.UniqueId) ||
            !string.IsNullOrWhiteSpace(element.Identity.StableItemGuid) && element.Identity.StableItemGuid != Guid.Empty.ToString() ||
            !string.IsNullOrWhiteSpace(element.Identity.InstancePath);
    }

    private static string Description(ClashAnalysisSnapshot snapshot, AnalyticalResult result)
    {
        var record = result.Record;
        return "ProjectId=" + snapshot.Manifest.ProjectId + "; SourceRunId=" + snapshot.Manifest.SourceRunId + "; AnalysisRunId=" + snapshot.Manifest.AnalysisRunId +
            "; ResultId=" + result.ResultId + "; TestId=" + record.Source.TestId + "; NativeGuid=" + record.Source.NativeGuid + ".\nA=" + Identity(record.ElementA) +
            "\nB=" + Identity(record.ElementB) + "\nPointMm=" + PointText(record.PointMillimeters) + "; WorldFrame=" + record.WorldCoordinateFrameId +
            "; ToleranceMm=" + Number(record.ToleranceMillimeters) + ".\nReview=" + result.Review.State + "; Resolution=" + result.Review.Resolution +
            "; Native=" + result.NativeStatusBefore + " -> " + result.NativeStatusAfter + "; Sync=" + result.Review.SynchronizationState +
            ".\nGeometry candidates: " + string.Join(" | ", result.Candidates.Select(item => item.CandidateId + "=" + item.GeometryValidation)) +
            ".\nWarnings: " + string.Join(" | ", record.DataWarnings.Concat(result.Assessment.Warnings).Distinct());
    }

    private static string Identity(ClashElementAnalysis element) => (element.Identity?.ModelId ?? "") + ":" +
        string.Join("/", element.LinkInstancePath ?? new List<string>()) + ":" + (element.Identity?.UniqueId ?? "") + " (" + Name(element) + ")";

    private static string Name(ClashElementAnalysis element) => element?.Identity?.DisplayName ?? element?.Identity?.UniqueId ?? "unknown";

    private static string PointText(ClashPointMillimeters point) => point == null ? "unknown" :
        Number(point.X) + "," + Number(point.Y) + "," + Number(point.Z);

    private static XElement PointElement(string name, double[] value) => Vector(name, value);

    private static XElement DirectionElement(string name, double[] value) => Vector(name, value);

    private static XElement Vector(string name, double[] value) => new XElement(name,
        new XElement("X", Number(value[0])), new XElement("Y", Number(value[1])), new XElement("Z", Number(value[2])));

    private static double[] Meters(double x, double y, double z) => new[] { x / 1000.0, y / 1000.0, z / 1000.0 };

    private static double[] Normalize(double x, double y, double z)
    {
        var length = Math.Sqrt(x * x + y * y + z * z);
        return new[] { x / length, y / length, z / length };
    }

    private static bool IsIfcGuid(string value) => !string.IsNullOrWhiteSpace(value) && value.Length == 22 &&
        value.All(character => char.IsLetterOrDigit(character) || character == '_' || character == '$');

    private static string Date(DateTime value) => value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static string EscapeUri(string value) => Uri.EscapeDataString(value ?? "");

    private static XDocument Document(XElement root) => new XDocument(new XDeclaration("1.0", "utf-8", null), root);

    private static void XmlEntry(ZipArchive archive, string path, XDocument document)
    {
        using (var stream = archive.CreateEntry(path, CompressionLevel.Optimal).Open())
        using (var writer = new StreamWriter(stream, new UTF8Encoding(false))) document.Save(writer);
    }

    private static string StableGuid(string value)
    {
        using (var sha = System.Security.Cryptography.SHA256.Create())
        {
            var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(value ?? ""));
            Array.Resize(ref bytes, 16);
            bytes[7] = (byte)((bytes[7] & 0x0F) | 0x50);
            bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
            return new Guid(bytes).ToString();
        }
    }
}
