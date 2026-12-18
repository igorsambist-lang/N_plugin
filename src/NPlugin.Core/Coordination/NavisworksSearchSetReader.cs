using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace NPlugin.Core.Coordination;

public static class NavisworksSearchSetReader
{
    public static List<ExclusionRule> Read(string path, ICollection<string> warnings)
    {
        using var reader = XmlReader.Create(path, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
            MaxCharactersInDocument = 16 * 1024 * 1024,
        });
        var root = XDocument.Load(reader).Root;
        var sets = root?.DescendantsAndSelf().Where(node => node.Name.LocalName == "selectionset").ToList();
        if (sets == null || sets.Count == 0) throw new InvalidDataException("В XML нет наборов Navisworks.");
        var units = (string)root.Attribute("units");
        var result = new List<ExclusionRule>();
        foreach (var set in sets)
        {
            var name = (string)set.Attribute("name") ?? "Набор без имени";
            try
            {
                var search = Child(set, "findspec");
                if (search == null) throw new InvalidDataException("Набор не содержит условий поиска.");
                var locator = Child(search, "locator")?.Value.Trim();
                if ((!string.IsNullOrEmpty(locator) && locator != "/") ||
                    (string)search.Attribute("mode") != "all" || (string)search.Attribute("disjoint") == "1")
                    throw new InvalidDataException("Область или режим поиска требует настройки в Navisworks.");
                var groups = new List<ExclusionNode>();
                foreach (var condition in Child(search, "conditions")?.Elements() ?? Enumerable.Empty<XElement>())
                {
                    if (condition.Name.LocalName != "condition")
                        throw new InvalidDataException("Неизвестная структура условий.");
                    var flags = (int?)condition.Attribute("flags") ?? 0;
                    if ((flags & ~127) != 0) throw new InvalidDataException("Есть неподдерживаемые флаги сравнения.");
                    if (groups.Count == 0 || (flags & 64) != 0)
                        groups.Add(new ExclusionNode { LogicalOperator = "And" });
                    var node = new ExclusionNode { Condition = ReadCondition(condition, flags, units) };
                    groups.Last().Children.Add(node);
                }
                if (groups.Count == 0) throw new InvalidDataException("Условия поиска отсутствуют.");
                result.Add(new ExclusionRule
                {
                    Name = name, IsEnabled = false, SourceSetId = (string)set.Attribute("guid") ?? "",
                    TemplateFolder = string.Join(" / ", set.Ancestors().Where(item => item.Name.LocalName == "viewfolder")
                        .Reverse().Select(item => (string)item.Attribute("name")).Where(item => !string.IsNullOrWhiteSpace(item))),
                    Root = groups.Count == 1 ? groups[0] : new ExclusionNode { LogicalOperator = "Or", Children = groups },
                });
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is FormatException || ex is OverflowException)
            {
                warnings.Add(name + " — " + ex.Message);
            }
        }
        return result;
    }

    private static ExclusionCondition ReadCondition(XElement node, int flags, string units)
    {
        var category = Child(Child(node, "category"), "name");
        var property = Child(Child(node, "property"), "name");
        var data = Child(Child(node, "value"), "data");
        if (category == null || property == null) throw new InvalidDataException("Категория или свойство не указаны.");
        var test = (string)node.Attribute("test");
        if (data == null && test != "prop") throw new InvalidDataException("Не указано значение условия.");
        var type = (string)data?.Attribute("type");
        if (type != null && type != "wstring" && type != "string" && type != "linear" &&
            type != "double" && type != "int32" && type != "int64" && type != "bool")
            throw new InvalidDataException("Тип значения не поддерживается: " + type + ".");
        var operation = test switch
        {
            "equals" => ExclusionOperator.Equal, "not_equals" => ExclusionOperator.NotEqual,
            "contains" => ExclusionOperator.Contains, "starts_with" => ExclusionOperator.StartsWith,
            "less_than" => ExclusionOperator.LessThan, "less_or_equal" => ExclusionOperator.LessThanOrEqual,
            "greater_than" => ExclusionOperator.GreaterThan, "greater_or_equal" => ExclusionOperator.GreaterThanOrEqual,
            "prop" => ExclusionOperator.IsPresent,
            _ => throw new InvalidDataException("Оператор не поддерживается: " + test + "."),
        };
        var value = data?.Value ?? "";
        if (type == "linear")
        {
            var millimeters = units switch
            {
                "mm" => 1.0, "cm" => 10, "m" => 1000, "in" => 25.4, "ft" => 304.8,
                _ => throw new InvalidDataException("Единица длины не поддерживается: " + units + "."),
            };
            value = (double.Parse(value, CultureInfo.InvariantCulture) * millimeters).ToString("G17", CultureInfo.InvariantCulture);
        }
        return new ExclusionCondition
        {
            CategoryStableId = (string)category.Attribute("internal") ?? "", CategoryDisplayName = category.Value,
            PropertyStableId = (string)property.Attribute("internal") ?? "", PropertyDisplayName = property.Value,
            NavisworksMatchFlags = flags & 15, IgnoreCase = (flags & 16) != 0, Negate = (flags & 32) != 0,
            CompareNumeric = type == "linear" || type == "double" || type == "int32" || type == "int64",
            Operator = operation, Value = value,
        };
    }

    private static XElement Child(XElement element, string name) =>
        element?.Elements().FirstOrDefault(item => item.Name.LocalName == name);
}
