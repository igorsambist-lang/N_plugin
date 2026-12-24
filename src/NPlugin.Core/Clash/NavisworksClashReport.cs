using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace NPlugin.Core.Clash;

public class NavisworksClashReport
{
    public string Units { get; set; } = "m";
    public string ProjectId { get; set; } = "";
    public string RunId { get; set; } = "";
    public string SourceRevision { get; set; } = "";
    public List<NavisworksClashTest> Tests { get; set; } = new List<NavisworksClashTest>();
}

public class NavisworksClashTest
{
    public string Name { get; set; } = "";
    public string TestId { get; set; } = "";
    public string Kind { get; set; } = "Hard";
    public string SourcePath { get; set; } = "";
    public List<NavisworksClashResult> Results { get; set; } = new List<NavisworksClashResult>();
}

public class NavisworksClashResult
{
    public string Name { get; set; } = "";
    public string Guid { get; set; } = "";
    public string Status { get; set; } = "";
    public string GroupName { get; set; } = "";
    public string Description { get; set; } = "";
    public double Distance { get; set; }
    public double? PointXFeet { get; set; }
    public double? PointYFeet { get; set; }
    public double? PointZFeet { get; set; }
    public List<NavisworksClashObject> Objects { get; set; } = new List<NavisworksClashObject>();
    public List<NavisworksClashComment> Comments { get; set; } = new List<NavisworksClashComment>();
}

public class NavisworksClashComment
{
    public string Author { get; set; } = "";
    public string Body { get; set; } = "";
    public DateTime? CreatedAt { get; set; }
}

public class NavisworksClashObject
{
    public long? ElementId { get; set; }
    public string UniqueId { get; set; } = "";
    public string LinkInstanceId { get; set; } = "";
    public List<string> LinkInstancePath { get; set; } = new List<string>();
    public string ModelId { get; set; } = "";
    public string InstancePath { get; set; } = "";
    public string ItemName { get; set; } = "";
    public string Category { get; set; } = "";
    public string ModelName { get; set; } = "";
    public string ModelPath { get; set; } = "";
    public string Layer { get; set; } = "";
    public List<string> Path { get; set; } = new List<string>();
}

public static class NavisworksClashReportReader
{
    public static NavisworksClashReport Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Не указан путь к XML-отчёту.", nameof(path));

        using var stream = File.OpenRead(path);
        var report = Read(stream);
        foreach (var test in report.Tests)
            test.SourcePath = path;
        ApplyMetadata(path, report);
        return report;
    }

    private static void ApplyMetadata(string path, NavisworksClashReport report)
    {
        var metadataPath = path + ".nplugin.json";
        if (!File.Exists(metadataPath)) return;
        var metadata = Json.Deserialize<ClashExchangeMetadata>(File.ReadAllText(metadataPath));
        if (metadata == null || metadata.SchemaVersion != 1) return;
        report.ProjectId = metadata.ProjectId ?? "";
        report.RunId = metadata.RunId ?? "";
        report.SourceRevision = metadata.SourceRevision ?? "";
        foreach (var test in report.Tests)
        {
            var testMetadata = metadata.Tests.FirstOrDefault(item => item.Name == test.Name);
            if (testMetadata == null) continue;
            test.TestId = testMetadata.TestId ?? "";
            test.Kind = testMetadata.Kind ?? "Hard";
            foreach (var result in test.Results)
            {
                var resultMetadata = testMetadata.Results.FirstOrDefault(item => item.NativeGuid == result.Guid);
                if (resultMetadata == null) continue;
                for (var index = 0; index < result.Objects.Count && index < resultMetadata.Objects.Count; index++)
                {
                    var source = resultMetadata.Objects[index];
                    var target = result.Objects[index];
                    target.UniqueId = source.UniqueId ?? target.UniqueId;
                    target.LinkInstanceId = source.LinkInstanceId ?? target.LinkInstanceId;
                    target.LinkInstancePath = source.LinkInstancePath ?? target.LinkInstancePath;
                    target.ElementId = source.ElementId ?? target.ElementId;
                    target.ModelId = source.ModelId ?? target.ModelId;
                    target.InstancePath = source.InstancePath ?? target.InstancePath;
                }
            }
        }
    }

    public static NavisworksClashReport Read(Stream stream)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null
        };
        using var reader = XmlReader.Create(stream, settings);
        var root = XDocument.Load(reader, LoadOptions.None).Root;
        if (root == null)
            throw new InvalidDataException("XML-отчёт пуст.");

        var units = Attribute(root, "units")
                    ?? root.Elements().FirstOrDefault(e => LocalName(e) == "batchtest")?.Attribute("units")?.Value
                    ?? "m";
        var report = new NavisworksClashReport { Units = units };
        foreach (var testElement in root.Descendants().Where(e => LocalName(e) == "clashtest"))
        {
            var test = new NavisworksClashTest { Name = Attribute(testElement, "name") ?? "" };
            foreach (var resultElement in testElement.Elements().Where(e => LocalName(e) == "clashresults")
                         .SelectMany(e => e.Elements()))
            {
                if (LocalName(resultElement) == "clashresult")
                    test.Results.Add(ReadResult(resultElement, units, ""));
                else if (LocalName(resultElement) == "clashgroup")
                    ReadGroup(resultElement, units, test.Results);
            }

            report.Tests.Add(test);
        }

        if (report.Tests.Count == 0)
            throw new InvalidDataException("В XML не найдены проверки Clash Detective (<clashtest>).");
        return report;
    }

    private static void ReadGroup(XElement group, string units, List<NavisworksClashResult> results)
    {
        var groupName = Attribute(group, "name") ?? "";
        foreach (var container in group.Elements().Where(e => LocalName(e) == "clashresults"))
        {
            foreach (var child in container.Elements())
            {
                if (LocalName(child) == "clashresult")
                    results.Add(ReadResult(child, units, groupName));
                else if (LocalName(child) == "clashgroup")
                    ReadGroup(child, units, results);
            }
        }
    }

    private static NavisworksClashResult ReadResult(XElement element, string units, string groupName)
    {
        var result = new NavisworksClashResult
        {
            Name = Attribute(element, "name") ?? "",
            Guid = Attribute(element, "guid") ?? "",
            Status = Attribute(element, "status") ?? ChildText(element, "resultstatus") ?? "",
            Description = ChildText(element, "description") ?? "",
            GroupName = groupName,
            Distance = ParseDouble(Attribute(element, "distance")) ?? 0.0
        };

        var point = Child(element, "clashpoint")?.Elements().FirstOrDefault(e => LocalName(e) == "pos3f");
        if (point != null)
        {
            var factor = FeetFactor(units);
            result.PointXFeet = (ParseDouble(Attribute(point, "x")) * factor);
            result.PointYFeet = (ParseDouble(Attribute(point, "y")) * factor);
            result.PointZFeet = (ParseDouble(Attribute(point, "z")) * factor);
        }

        var objects = Child(element, "clashobjects");
        if (objects != null)
        {
            foreach (var item in objects.Elements().Where(e => LocalName(e) == "clashobject"))
                result.Objects.Add(ReadObject(item));
        }

        var comments = Child(element, "comments");
        if (comments != null)
        {
            foreach (var comment in comments.Elements().Where(e => LocalName(e) == "comment"))
            {
                DateTime created;
                result.Comments.Add(new NavisworksClashComment
                {
                    Author = Attribute(comment, "author") ?? ChildText(comment, "author") ?? "",
                    Body = Attribute(comment, "body") ?? ChildText(comment, "body") ?? comment.Value.Trim(),
                    CreatedAt = DateTime.TryParse(Attribute(comment, "createdAt") ?? ChildText(comment, "createdAt"), CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out created) ? created : (DateTime?)null,
                });
            }
        }

        return result;
    }

    private static NavisworksClashObject ReadObject(XElement element)
    {
        var attributes = ReadNamedValues(element.Elements().Where(e => LocalName(e) == "objectattribute"));
        var smartTags = Child(element, "smarttags")?.Elements()
            .Where(e => LocalName(e) == "smarttag").ToList() ?? new List<XElement>();
        foreach (var pair in ReadNamedValues(smartTags))
            attributes[pair.Key] = pair.Value;

        var path = Child(element, "pathlink")?.Elements()
            .Where(e => LocalName(e) == "node")
            .Select(e => e.Value.Trim())
            .Where(v => v.Length > 0)
            .ToList() ?? new List<string>();

        var idText = FindValue(attributes, "element id", "elementid", "element_id", "id элемента");
        long id;
        var result = new NavisworksClashObject
        {
            ElementId = long.TryParse(idText, NumberStyles.Integer, CultureInfo.InvariantCulture, out id) && id > 0
                ? id
                : (long?)null,
            UniqueId = FindValue(attributes, "unique id", "uniqueid", "unique_id", "revit unique id") ?? "",
            LinkInstanceId = FindValue(attributes, "link instance id", "linkinstanceid", "revit link instance id") ?? "",
            ItemName = FindValue(attributes, "item name", "name") ?? path.LastOrDefault() ?? "",
            Category = FindValue(attributes, "category", "item type") ?? "",
            ModelName = FindValue(attributes, "file name", "model name")
                        ?? path.FirstOrDefault(p => p.IndexOf('.') >= 0)
                        ?? path.FirstOrDefault() ?? "",
            ModelPath = attributes.FirstOrDefault(p => p.Key.IndexOf("path", StringComparison.OrdinalIgnoreCase) >= 0
                                                       || p.Key.IndexOf("source file", StringComparison.OrdinalIgnoreCase) >= 0).Value ?? "",
            Layer = ChildText(element, "layer") ?? "",
            Path = path
        };
        return result;
    }

    private static Dictionary<string, string> ReadNamedValues(IEnumerable<XElement> elements)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var element in elements)
        {
            var name = ChildText(element, "name");
            var value = ChildText(element, "value");
            if (!string.IsNullOrWhiteSpace(name) && value != null)
                result[name.Trim()] = value.Trim();
        }

        return result;
    }

    private static string FindValue(Dictionary<string, string> values, params string[] names)
    {
        foreach (var name in names)
            if (values.TryGetValue(name, out var value))
                return value;
        return null;
    }

    private static double? ParseDouble(string value)
    {
        double result;
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result)
            ? result
            : (double?)null;
    }

    private static double FeetFactor(string units)
    {
        switch ((units ?? "m").Trim().ToLowerInvariant())
        {
            case "mm": return 1.0 / 304.8;
            case "cm": return 1.0 / 30.48;
            case "m": return 1.0 / 0.3048;
            case "km": return 1000.0 / 0.3048;
            case "in": return 1.0 / 12.0;
            case "ft": return 1.0;
            case "yrd": return 3.0;
            case "mi": return 5280.0;
            case "um": return 1.0 / 304800.0;
            case "mils": return 1.0 / 12000.0;
            case "uin": return 1.0 / 12000000.0;
            default: return 1.0 / 0.3048;
        }
    }

    private static XElement Child(XElement element, string name)
    {
        return element.Elements().FirstOrDefault(e => LocalName(e) == name);
    }

    private static string ChildText(XElement element, string name)
    {
        return Child(element, name)?.Value.Trim();
    }

    private static string Attribute(XElement element, string name)
    {
        return element.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value;
    }

    private static string LocalName(XElement element)
    {
        return element.Name.LocalName;
    }
}
