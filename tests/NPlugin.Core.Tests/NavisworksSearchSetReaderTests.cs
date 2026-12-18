using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NPlugin.Core.Coordination;
using Xunit;

namespace NPlugin.Core.Tests;

public sealed class NavisworksSearchSetReaderTests
{
    [Fact]
    public void Read_PreservesOrGroupsDisplayNamesAndLinearUnits()
    {
        var path = Path.GetTempFileName();
        try
        {
            string Condition(string test, int flags, string property, string type, string value) =>
                $"<condition test='{test}' flags='{flags}'><category><name internal='oldCategory'>Объект</name></category>" +
                $"<property><name internal='oldProperty'>{property}</name></property><value><data type='{type}'>{value}</data></value></condition>";
            File.WriteAllText(path, "<exchange units='ft'><selectionsets><viewfolder name='Сети'><selectionset name='Отбор' guid='qa'>" +
                "<findspec mode='all' disjoint='0'><conditions>" +
                Condition("equals", 10, "Категория", "wstring", "Трубы") +
                Condition("less_than", 10, "Диаметр", "linear", "0.082021") +
                Condition("equals", 74, "Категория", "wstring", "Фитинги") +
                "</conditions><locator>/</locator></findspec></selectionset></viewfolder>" +
                "<selectionset name='Статический набор'/></selectionsets></exchange>");

            var warnings = new List<string>();
            var rule = Assert.Single(NavisworksSearchSetReader.Read(path, warnings));
            Assert.False(rule.IsEnabled);
            Assert.Equal("Сети", rule.TemplateFolder);
            Assert.Equal("Or", rule.Root.LogicalOperator);
            Assert.Single(warnings);
            var groups = rule.Root.Children;
            Assert.Equal(new[] { 2, 1 }, groups.Select(group => group.Children.Count));
            var element = new NwcElementRecord
            {
                Properties = new List<NwcPropertyValue>
                {
                    new() { CategoryDisplayName="Объект", PropertyDisplayName="Категория", Value="Трубы" },
                    new() { CategoryDisplayName="Объект", PropertyDisplayName="Диаметр", Value="0.024", ValueKind="DoubleLength" },
                },
            };
            Assert.True(ExclusionEvaluator.Matches(element, rule.Root));
            element.Properties[1].Value = "0.026";
            Assert.False(ExclusionEvaluator.Matches(element, rule.Root));
            element.Properties[0].Value = "Фитинги";
            Assert.True(ExclusionEvaluator.Matches(element, rule.Root));
        }
        finally { File.Delete(path); }
    }
}
