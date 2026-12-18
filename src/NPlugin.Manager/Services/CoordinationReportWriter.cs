using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Xml.Linq;
using NPlugin.Core;
using NPlugin.Core.Coordination;

namespace NPlugin.Manager.Services;

internal static class CoordinationReportWriter
{
    internal static void CollectImages(NavisworksAdapterRequest request)
    {
        if (!request.SaveReportImages || string.IsNullOrWhiteSpace(request.ReportImageDirectory)) return;
        var xml = XDocument.Load(request.ExchangeXmlPath);
        var names = xml.Descendants().Attributes("href").Select(attribute => ImageName(attribute.Value))
            .Distinct(StringComparer.Ordinal).ToList();
        if (names.Count == 0) return;
        var directory = Path.Combine(Path.GetDirectoryName(request.ExchangeXmlPath), "Images");
        Directory.CreateDirectory(directory);
        foreach (var name in names)
        {
            var source = Path.Combine(request.ReportImageDirectory, name);
            var target = Path.Combine(directory, name);
            File.Copy(source, target, true);
            if (new FileInfo(target).Length == 0 || new FileInfo(target).Length != new FileInfo(source).Length)
                throw new IOException("Не удалось перенести изображение: " + name);
        }
        foreach (var name in names)
        {
            try { File.Delete(Path.Combine(request.ReportImageDirectory, name)); }
            catch (IOException ex) { Log.Warn("Не удалось удалить временное изображение: " + ex.Message); }
            catch (UnauthorizedAccessException ex) { Log.Warn("Не удалось удалить временное изображение: " + ex.Message); }
        }
        try { Directory.Delete(request.ReportImageDirectory, false); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string ImageName(string href)
    {
        var fileName = Path.GetFileName(href);
        if (href != "Images/" + fileName || !fileName.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Некорректная ссылка на изображение отчёта: " + href);
        return fileName;
    }

    internal static List<RunArtifact> Write(ClashReportOptions options, string exchangePath, string reportDirectory)
    {
        var artifacts = new List<RunArtifact>();
        if (options == null || !options.Xml && !options.Html && !options.HtmlTable && !options.Text) return artifacts;

        var exchange = XDocument.Load(exchangePath);
        var tests = exchange.Descendants("clashtest").ToList();
        if (!options.Images)
            foreach (var attribute in tests.SelectMany(test => test.Descendants().Attributes("href")).ToList())
                attribute.Remove();
        void Save(string kind, string name, IList<XElement> selected, Action<string> write)
        {
            var directory = Path.Combine(reportDirectory, kind);
            Directory.CreateDirectory(directory);
            foreach (var href in selected.SelectMany(test => test.Descendants().Attributes("href"))
                .Select(attribute => attribute.Value).Distinct(StringComparer.Ordinal))
            {
                var fileName = ImageName(href);
                var images = Path.Combine(directory, "Images");
                Directory.CreateDirectory(images);
                var target = Path.Combine(images, fileName);
                if (!File.Exists(target))
                    File.Copy(Path.Combine(Path.GetDirectoryName(exchangePath), "Images", fileName), target);
            }
            var path = Path.Combine(directory, name);
            write(path);
            artifacts.Add(new RunArtifact { Kind = kind, Path = path });
        }

        void WriteSet(string name, IList<XElement> selected)
        {
            if (options.Xml)
            {
                var xml = new XDocument(new XElement("exchange", exchange.Root.Attributes(),
                    new XElement("batchtest", new XElement("clashtests", selected))));
                Save("XML", name + ".xml", selected, path => xml.Save(path));
            }
            if (options.Html)
                Save("HTML", name + ".html", selected, path => File.WriteAllText(path, Html(selected, false), Encoding.UTF8));
            if (options.HtmlTable)
                Save("HTML (таблица)", name + ".table.html", selected, path => File.WriteAllText(path, Html(selected, true), Encoding.UTF8));
            if (options.Text)
                Save("TXT", name + ".txt", selected, path => File.WriteAllLines(path, Text(selected), Encoding.UTF8));
        }

        if (!options.SeparateByTest)
            WriteSet("Проверки", tests);
        else
            for (var index = 0; index < tests.Count; index++)
            {
                var name = FileNameTemplate.Sanitize((index + 1).ToString("D2") + "_" + (string)tests[index].Attribute("name"));
                if (name.Length > 64) name = name.Substring(0, 64).TrimEnd(' ', '.');
                WriteSet(name, new[] { tests[index] });
            }
        return artifacts;
    }

    private static string Html(IEnumerable<XElement> tests, bool tabular)
    {
        var html = new StringBuilder("<!doctype html><html lang='ru'><meta charset='utf-8'><title>Отчёт о коллизиях</title>" +
            "<style>body{font-family:Segoe UI;margin:24px}table{border-collapse:collapse}td,th{border:1px solid #bbc4ce;padding:6px}</style><h1>Отчёт о коллизиях</h1>");
        foreach (var test in tests)
        {
            var hasImages = test.Descendants("clashresult").Any(result => result.Attribute("href") != null);
            html.Append("<h2>").Append(WebUtility.HtmlEncode((string)test.Attribute("name"))).Append("</h2>");
            html.Append(tabular
                ? "<table><thead><tr><th>Коллизия</th><th>Группа</th><th>Статус</th><th>Расстояние, м</th><th>Элемент A</th><th>Элемент B</th><th>Описание</th>" + (hasImages ? "<th>Изображение</th>" : "") + "</tr></thead><tbody>"
                : "<ol>");
            foreach (var result in test.Descendants("clashresult"))
            {
                var values = Values(result).Select(WebUtility.HtmlEncode).ToArray();
                var groupImage = (string)result.Ancestors("clashgroup").FirstOrDefault()?.Attribute("href");
                if (!string.IsNullOrEmpty(groupImage)) values[1] += " <a href='" + WebUtility.HtmlEncode(groupImage) + "'>Вид группы</a>";
                var image = ImageMarkup((string)result.Attribute("href"));
                html.Append(tabular ? "<tr><td>" + string.Join("</td><td>", values) + "</td>" +
                    (hasImages ? "<td>" + image + "</td>" : "") + "</tr>"
                    : "<li><strong>" + values[0] + "</strong> · " + string.Join(" · ", values.Skip(1).Where(value => value.Length > 0)) + image + "</li>");
            }
            html.Append(tabular ? "</tbody></table>" : "</ol>");
        }
        return html.Append("</html>").ToString();
    }

    private static string ImageMarkup(string href)
    {
        if (string.IsNullOrEmpty(href)) return "";
        var url = WebUtility.HtmlEncode(href);
        return $"<a href='{url}'><img src='{url}' alt='Изображение коллизии' loading='lazy' width='320' /></a>";
    }

    private static IEnumerable<string> Text(IEnumerable<XElement> tests)
    {
        foreach (var test in tests)
        {
            yield return (string)test.Attribute("name") ?? "";
            var hasImages = test.Descendants("clashresult").Any(result => result.Attribute("href") != null);
            yield return "Коллизия\tГруппа\tСтатус\tРасстояние, м\tЭлемент A\tЭлемент B\tОписание" + (hasImages ? "\tИзображение\tИзображение группы" : "");
            foreach (var result in test.Descendants("clashresult"))
                yield return string.Join("\t", Values(result).Select(value => value.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '))) +
                    (hasImages ? "\t" + ((string)result.Attribute("href") ?? "") +
                        "\t" + ((string)result.Ancestors("clashgroup").FirstOrDefault()?.Attribute("href") ?? "") : "");
            yield return "";
        }
    }

    private static IEnumerable<string> Values(XElement result)
    {
        yield return (string)result.Attribute("name") ?? "";
        yield return (string)result.Ancestors("clashgroup").FirstOrDefault()?.Attribute("name") ?? "";
        yield return (string)result.Attribute("status") ?? "";
        yield return (string)result.Attribute("distance") ?? "";
        var objects = result.Element("clashobjects")?.Elements("clashobject").ToList() ?? new List<XElement>();
        for (var index = 0; index < 2; index++)
            yield return string.Join(" / ", objects.ElementAtOrDefault(index)?.Element("pathlink")?.Elements("node")
                .Select(node => node.Value) ?? Enumerable.Empty<string>());
        yield return (string)result.Element("description") ?? "";
    }
}
