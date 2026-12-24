using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;
using NPlugin.ClashAnalysis.Reporting;
using NPlugin.Core.ClashAnalysis;
using NPlugin.Core.Coordination;
using Xunit;

namespace NPlugin.Core.Tests;

public class ClashAnalysisBcfTests
{
    [Fact]
    public void Bcf21_WritesStableActiveTopicWithMetersComponentsAndSelectedVector()
    {
        var root = Path.Combine(Path.GetTempPath(), "NPluginBcf_" + Guid.NewGuid().ToString("N"));
        try
        {
            var active = Result("C1");
            active.Record.Source.NativeGuid = Guid.NewGuid().ToString();
            active.Record.PointMillimeters = new ClashPointMillimeters { X = 1000, Y = 2000, Z = 3000 };
            active.Record.ElementA.IfcGuid = new string('A', 22);
            active.Record.ElementA.Identity.DisplayName = "Duct <A>";
            active.Assessment.Classification = ClashClassification.SuspectedFalsePositive;
            active.Review.State = ReviewState.Pending;
            active.Review.Author = "coordinator@example.test";
            active.Review.AtUtc = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);
            active.Review.SelectedCandidateId = "MOVE-1";
            active.Candidates.Add(new SolutionCandidate
            {
                CandidateId = "MOVE-1",
                Kind = ClashDisposition.Move,
                Translation = new ClashVectorMillimeters { X = 1000 },
                GeometryValidation = ProposalValidation.Approximate,
            });
            var authorized = Result("C2");
            authorized.Review.Resolution = ResolutionState.AuthorizedException;
            authorized.Review.SynchronizationState = "Synchronized";
            authorized.NativeStatusAfter = NativeClashStatus.Approved;
            var snapshot = Snapshot(active, authorized);

            var export = ClashAnalysisBcfWriter.Write(snapshot, root);
            var firstNames = Names(export.Path);
            ClashAnalysisBcfWriter.Write(snapshot, root);

            Assert.Equal(firstNames, Names(export.Path));
            Assert.Equal(1, export.TopicCount);
            Assert.Equal(2, export.ComponentReferences);
            Assert.True(File.Exists(Path.Combine(root, "bcf-export.json")));
            using (var archive = ZipFile.OpenRead(export.Path))
            {
                Assert.Contains(archive.Entries, item => item.FullName == "bcf.version");
                var markupEntry = Assert.Single(archive.Entries, item => item.FullName.EndsWith("/markup.bcf", StringComparison.Ordinal));
                var topicId = markupEntry.FullName.Split('/')[0];
                Assert.True(Guid.TryParse(topicId, out _));
                Assert.Contains(archive.Entries, item => item.FullName == topicId + "/");
                Assert.DoesNotContain(archive.Entries, item => item.FullName.Contains("C2"));
                var markup = Read(markupEntry);
                var topic = markup.Root.Element("Topic");
                Assert.Equal(topicId, topic.Attribute("Guid").Value);
                Assert.Equal("Pending", topic.Attribute("TopicStatus").Value);
                Assert.Equal("SuspectedFalsePositive", topic.Elements("Labels").First().Value);
                Assert.Equal(new[] { "ReferenceLink", "Title", "Priority", "Index", "Labels", "Labels", "Labels", "CreationDate", "CreationAuthor", "ModifiedDate", "ModifiedAuthor", "Description" },
                    topic.Elements().Select(item => item.Name.LocalName).ToArray());
                Assert.Equal("Description", topic.Elements().Last().Name.LocalName);
                Assert.Equal("C1 · Duct <A> / C1-B", topic.Element("Title").Value);

                var viewpoint = Read(archive.GetEntry(topicId + "/viewpoint.bcfv"));
                var camera = viewpoint.Root.Element("PerspectiveCamera");
                Assert.Equal("1", camera.Element("CameraViewPoint").Element("X").Value);
                Assert.Equal("-3", camera.Element("CameraViewPoint").Element("Y").Value);
                Assert.Equal("5", camera.Element("CameraViewPoint").Element("Z").Value);
                Assert.Equal("50", camera.Element("FieldOfView").Value);
                Assert.Equal(new string('A', 22), viewpoint.Root.Element("Components").Element("Selection").Elements("Component").First().Attribute("IfcGuid").Value);
                Assert.Equal("2", viewpoint.Root.Element("Lines").Element("Line").Element("EndPoint").Element("X").Value);
            }
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void Bcf21_WithoutPointOrIfcGuid_KeepsTraceableComponentWithoutInventingCamera()
    {
        var root = Path.Combine(Path.GetTempPath(), "NPluginBcf_" + Guid.NewGuid().ToString("N"));
        try
        {
            var result = Result("C1");
            result.Record.ElementA.IfcGuid = "not-an-ifc-guid";
            var export = ClashAnalysisBcfWriter.Write(Snapshot(result), root);
            Assert.Equal(1, export.TopicsWithoutPoint);
            using (var archive = ZipFile.OpenRead(export.Path))
            {
                var entry = Assert.Single(archive.Entries, item => item.FullName.EndsWith("/viewpoint.bcfv", StringComparison.Ordinal));
                var viewpoint = Read(entry);
                Assert.Null(viewpoint.Root.Element("PerspectiveCamera"));
                var component = viewpoint.Root.Element("Components").Element("Selection").Elements("Component").First();
                Assert.Null(component.Attribute("IfcGuid"));
                Assert.Contains("M1", component.Element("AuthoringToolId").Value);
                Assert.Contains("C1-A", component.Element("AuthoringToolId").Value);
            }
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void Bcf21_MissingIdentity_OmitsComponentInsteadOfCreatingEmptyAuthoringId()
    {
        var root = Path.Combine(Path.GetTempPath(), "NPluginBcf_" + Guid.NewGuid().ToString("N"));
        try
        {
            var result = Result("C1");
            result.Record.ElementA = new ClashElementAnalysis();
            result.Record.ElementA.Identity.StableItemGuid = Guid.Empty.ToString();

            var export = ClashAnalysisBcfWriter.Write(Snapshot(result), root);

            Assert.Equal(1, export.ComponentReferences);
            Assert.Equal(1, export.ComponentsWithoutIdentity);
            using (var archive = ZipFile.OpenRead(export.Path))
            {
                var entry = Assert.Single(archive.Entries, item => item.FullName.EndsWith("/viewpoint.bcfv", StringComparison.Ordinal));
                var components = Read(entry).Root.Element("Components").Element("Selection").Elements("Component").ToList();
                var component = Assert.Single(components);
                Assert.Contains("C1-B", component.Element("AuthoringToolId").Value);
                Assert.DoesNotContain("e3b0c44298fc1c14", component.Element("AuthoringToolId").Value);
            }
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private static ClashAnalysisSnapshot Snapshot(params AnalyticalResult[] results) => new ClashAnalysisSnapshot
    {
        Manifest = new ClashAnalysisRunManifest
        {
            ProjectId = "P 1",
            SourceRunId = "R1",
            AnalysisRunId = "A1",
            ResultCount = results.Length,
            CreatedAtUtc = new DateTime(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc),
        },
        Results = results.ToList(),
    };

    private static AnalyticalResult Result(string id) => new AnalyticalResult
    {
        ResultId = id,
        Record = new ClashRecord
        {
            Source = new ClashResultRecord { ResultId = id, ProjectId = "P 1", RunId = "R1", TestId = "T1", Kind = ClashKind.Hard },
            ElementA = new ClashElementAnalysis { Identity = new ClashElementIdentity { ModelId = "M1", UniqueId = id + "-A", DisplayName = id + "-A" } },
            ElementB = new ClashElementAnalysis { Identity = new ClashElementIdentity { ModelId = "M2", UniqueId = id + "-B", DisplayName = id + "-B" } },
        },
    };

    private static List<string> Names(string path)
    {
        using (var archive = ZipFile.OpenRead(path)) return archive.Entries.Select(item => item.FullName).OrderBy(item => item, StringComparer.Ordinal).ToList();
    }

    private static XDocument Read(ZipArchiveEntry entry)
    {
        using (var stream = entry.Open()) return XDocument.Load(stream);
    }
}
