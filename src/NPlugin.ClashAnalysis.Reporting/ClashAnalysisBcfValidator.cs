using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml;
using System.Xml.Schema;
using System.Xml.Linq;

namespace NPlugin.ClashAnalysis.Reporting;

public sealed class BcfValidationResult
{
    public string Path { get; set; } = "";
    public string SchemaDirectory { get; set; } = "";
    public int TopicCount { get; set; }
    public bool Valid => Errors.Count == 0;
    public List<string> Errors { get; } = new List<string>();
}

public static class ClashAnalysisBcfValidator
{
    public static BcfValidationResult Validate(string path, string schemaDirectory)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentNullException(nameof(path));
        if (string.IsNullOrWhiteSpace(schemaDirectory)) throw new ArgumentNullException(nameof(schemaDirectory));
        var result = new BcfValidationResult { Path = Path.GetFullPath(path), SchemaDirectory = Path.GetFullPath(schemaDirectory) };
        var versionSchema = Schema(Path.Combine(schemaDirectory, "version.xsd"));
        var markupSchema = Schema(Path.Combine(schemaDirectory, "markup.xsd"));
        var viewpointSchema = Schema(Path.Combine(schemaDirectory, "visinfo.xsd"));
        using (var archive = ZipFile.OpenRead(path))
        {
            var duplicates = archive.Entries.GroupBy(entry => entry.FullName, StringComparer.Ordinal).Where(group => group.Count() > 1);
            foreach (var group in duplicates) result.Errors.Add("ZIP entry повторяется: " + group.Key);
            var version = archive.GetEntry("bcf.version");
            if (version == null) result.Errors.Add("Отсутствует bcf.version.");
            else
            {
                ValidateDocument(version, versionSchema, "Version", result);
                CheckVersion(version, result);
            }
            var markupEntries = archive.Entries.Where(entry => entry.FullName.EndsWith("/markup.bcf", StringComparison.Ordinal)).ToList();
            result.TopicCount = markupEntries.Count;
            foreach (var markup in markupEntries)
            {
                ValidateDocument(markup, markupSchema, "Markup", result);
                var folder = markup.FullName.Substring(0, markup.FullName.Length - "markup.bcf".Length);
                var viewpoint = archive.GetEntry(folder + "viewpoint.bcfv");
                if (viewpoint == null) result.Errors.Add("Отсутствует viewpoint.bcfv: " + folder);
                else ValidateDocument(viewpoint, viewpointSchema, "VisualizationInfo", result);
            }
        }
        return result;
    }

    private static void CheckVersion(ZipArchiveEntry entry, BcfValidationResult result)
    {
        try
        {
            using (var stream = entry.Open())
            {
                var document = XDocument.Load(stream);
                if (document.Root?.Name.LocalName != "Version" || document.Root.Attribute("VersionId")?.Value != "2.1")
                    result.Errors.Add("bcf.version должен содержать Version VersionId=2.1.");
            }
        }
        catch (XmlException ex) { result.Errors.Add("bcf.version: " + ex.Message); }
    }

    private static XmlSchemaSet Schema(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Не найдена внешняя BCF XSD.", path);
        var schemas = new XmlSchemaSet();
        using (var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }))
            schemas.Add(null, reader);
        return schemas;
    }

    private static void ValidateDocument(ZipArchiveEntry entry, XmlSchemaSet schemas, string rootName, BcfValidationResult result)
    {
        try
        {
            using (var stream = entry.Open())
            using (var reader = XmlReader.Create(stream, Settings(schemas, rootName, result)))
                while (reader.Read()) { }
        }
        catch (XmlException ex) { result.Errors.Add(entry.FullName + ": " + ex.Message); }
        catch (XmlSchemaValidationException ex) { result.Errors.Add(entry.FullName + ": " + ex.Message); }
    }

    private static XmlReaderSettings Settings(XmlSchemaSet schemas, string rootName, BcfValidationResult result)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            ValidationType = ValidationType.Schema,
            ValidationFlags = XmlSchemaValidationFlags.ProcessIdentityConstraints | XmlSchemaValidationFlags.ReportValidationWarnings,
            Schemas = schemas,
        };
        settings.ValidationEventHandler += (_, args) => result.Errors.Add(rootName + ": " + args.Severity + ": " + args.Message);
        return settings;
    }
}
