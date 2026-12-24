using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using NPlugin.ClashAnalysis.Reporting;
using NPlugin.Core.ClashAnalysis;
using NPlugin.Core.Coordination;
using Xunit;

namespace NPlugin.Core.Tests;

public class ClashAnalysisBcfValidatorTests
{
    [Fact]
    public void Validator_AcceptsStructurallyValidArchiveAndRejectsWrongVersion()
    {
        var root = Path.Combine(Path.GetTempPath(), "NPluginBcfValidation_" + Guid.NewGuid().ToString("N"));
        try
        {
            var schemas = WriteSchemas(root);
            var output = Path.Combine(root, "out");
            ClashAnalysisBcfWriter.Write(new ClashAnalysisSnapshot(), output);
            Assert.True(ClashAnalysisBcfValidator.Validate(Path.Combine(output, "analysis.bcf"), schemas).Valid);

            var path = Path.Combine(output, "analysis.bcf");
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Update))
            {
                var stream = archive.GetEntry("bcf.version").Open();
                stream.SetLength(0);
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                    writer.Write("<Version VersionId=\"2.0\"><DetailedVersion>2.0</DetailedVersion></Version>");
            }
            var invalid = ClashAnalysisBcfValidator.Validate(path, schemas);
            Assert.False(invalid.Valid);
            Assert.Contains(invalid.Errors, item => item.Contains("VersionId=2.1"));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void Validator_ReportsMissingViewpoint()
    {
        var root = Path.Combine(Path.GetTempPath(), "NPluginBcfValidation_" + Guid.NewGuid().ToString("N"));
        try
        {
            var schemas = WriteSchemas(root);
            var snapshot = new ClashAnalysisSnapshot();
            snapshot.Results.Add(new AnalyticalResult
            {
                ResultId = "C1",
                Record = new ClashRecord
                {
                    Source = new ClashResultRecord { ResultId = "C1", Kind = ClashKind.Hard },
                    ElementA = new ClashElementAnalysis(),
                    ElementB = new ClashElementAnalysis(),
                },
            });
            var output = Path.Combine(root, "out");
            ClashAnalysisBcfWriter.Write(snapshot, output);
            var path = Path.Combine(output, "analysis.bcf");
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Update))
                archive.Entries.Single(item => item.FullName.EndsWith("/viewpoint.bcfv", StringComparison.Ordinal)).Delete();

            var result = ClashAnalysisBcfValidator.Validate(path, schemas);

            Assert.False(result.Valid);
            Assert.Contains(result.Errors, item => item.Contains("Отсутствует viewpoint.bcfv"));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private static string WriteSchemas(string root)
    {
        var directory = Path.Combine(root, "schemas");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "version.xsd"), "<?xml version=\"1.0\"?><xs:schema xmlns:xs=\"http://www.w3.org/2001/XMLSchema\"><xs:element name=\"Version\"><xs:complexType><xs:sequence><xs:element name=\"DetailedVersion\" type=\"xs:string\" minOccurs=\"0\"/></xs:sequence><xs:attribute name=\"VersionId\" type=\"xs:string\"/></xs:complexType></xs:element></xs:schema>");
        File.WriteAllText(Path.Combine(directory, "markup.xsd"), "<?xml version=\"1.0\"?><xs:schema xmlns:xs=\"http://www.w3.org/2001/XMLSchema\"><xs:element name=\"Markup\"><xs:complexType><xs:sequence><xs:any minOccurs=\"0\" maxOccurs=\"unbounded\" processContents=\"lax\"/></xs:sequence></xs:complexType></xs:element></xs:schema>");
        File.WriteAllText(Path.Combine(directory, "visinfo.xsd"), "<?xml version=\"1.0\"?><xs:schema xmlns:xs=\"http://www.w3.org/2001/XMLSchema\"><xs:element name=\"VisualizationInfo\"><xs:complexType><xs:sequence><xs:any minOccurs=\"0\" maxOccurs=\"unbounded\" processContents=\"lax\"/></xs:sequence></xs:complexType></xs:element></xs:schema>");
        return directory;
    }
}
