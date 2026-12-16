using System;
using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.Coordination;
using Xunit;

namespace NPlugin.Core.Tests;

public class NwcAnalysisAndExclusionTests
{
    [Fact]
    public void SharedParameters_DuplicateNamesRemainSeparateByGuid()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var lines = new[]
        {
            "*GROUP\tID\tNAME",
            "GROUP\t1\tОбщие",
            "*PARAM\tGUID\tNAME\tDATATYPE\tDESCRIPTION\tGROUP",
            $"PARAM\t{first:D}\tКод раздела\tTEXT\t\t1",
            $"PARAM\t{second:D}\tКод раздела\tTEXT\t\t1",
        };

        var parameters = SharedParameterFileReader.Parse(lines);

        Assert.Equal(2, parameters.Count);
        Assert.Equal(2, parameters.Select(parameter => parameter.Guid).Distinct().Count());
        Assert.Equal(2, parameters.Count(parameter => parameter.Name == "Код раздела"));
    }

    [Fact]
    public void ParameterValues_PreserveLeadingZerosAndSeparateEmptyMissingAmbiguous()
    {
        var guid = Guid.NewGuid();
        var analysis = new NwcModelAnalysis();
        analysis.Elements.Add(Element(guid, "001"));
        analysis.Elements.Add(Element(guid, "1"));
        analysis.Elements.Add(Element(guid, ""));
        analysis.Elements.Add(new NwcElementRecord { StableElementKey = "missing" });
        var ambiguous = Element(guid, "001");
        ambiguous.Properties.Add(new NwcPropertyValue { ParameterGuid = guid.ToString("D"), Value = "002" });
        analysis.Elements.Add(ambiguous);

        var rows = NwcCompositionAnalyzer.ParameterValues(analysis, guid, new ParameterNormalizationSettings());

        Assert.Equal(1, rows.Single(row => row.State == "Normal" && row.Value == "001").Count);
        Assert.Equal(1, rows.Single(row => row.State == "Normal" && row.Value == "1").Count);
        Assert.Equal(1, rows.Single(row => row.State == "Empty").Count);
        Assert.Equal(1, rows.Single(row => row.State == "Missing").Count);
        Assert.Equal(1, rows.Single(row => row.State == "Ambiguous").Count);
    }

    [Fact]
    public void Exclusion_DnLessThan25DoesNotMatch25OrMissingProperty()
    {
        var rule = new ExclusionRule
        {
            RuleId = "small-pipes",
            IsEnabled = true,
            Root = new ExclusionNode
            {
                Condition = new ExclusionCondition
                {
                    ParameterGuid = "dn-guid",
                    Operator = ExclusionOperator.LessThan,
                    Value = "25",
                    Unit = LengthUnit.Millimeters,
                },
            },
        };
        var elements = new[]
        {
            Element("dn-guid", "24"),
            Element("dn-guid", "25"),
            Element("dn-guid", "0.024 m"),
            Element("dn-guid", "0.025 m"),
            new NwcElementRecord { StableElementKey = "missing" },
        };

        var preview = ExclusionEvaluator.Preview(elements, new[] { rule });

        Assert.Equal(5, preview.Total);
        Assert.Equal(2, preview.Excluded);
        Assert.Equal(3, preview.Remaining);
        Assert.Equal(new[] { elements[0].StableElementKey, elements[2].StableElementKey }, preview.SampleElementIds);
    }

    [Fact]
    public void Exclusion_AndOrNotAndListAreTyped()
    {
        var node = new ExclusionNode
        {
            LogicalOperator = "And",
            Children = new List<ExclusionNode>
            {
                new ExclusionNode { Condition = new ExclusionCondition { ParameterGuid = "width", Operator = ExclusionOperator.LessThan, Value = "100" } },
                new ExclusionNode { Condition = new ExclusionCondition { ParameterGuid = "height", Operator = ExclusionOperator.LessThan, Value = "50" } },
                new ExclusionNode { Condition = new ExclusionCondition { ParameterGuid = "section", Operator = ExclusionOperator.InList, Values = new List<string> { "ОВ", "ВК" } } },
            },
        };

        var matching = Element("width", "99");
        matching.Properties.Add(new NwcPropertyValue { ParameterGuid = "height", Value = "49" });
        matching.Properties.Add(new NwcPropertyValue { ParameterGuid = "section", Value = "ОВ" });
        var notMatching = Element("width", "99");
        notMatching.Properties.Add(new NwcPropertyValue { ParameterGuid = "height", Value = "50" });
        notMatching.Properties.Add(new NwcPropertyValue { ParameterGuid = "section", Value = "ОВ" });

        Assert.True(ExclusionEvaluator.Matches(matching, node));
        Assert.False(ExclusionEvaluator.Matches(notMatching, node));
    }

    private static NwcElementRecord Element(Guid guid, string value) => Element(guid.ToString("D"), value);

    private static NwcElementRecord Element(string guid, string value)
    {
        return new NwcElementRecord
        {
            StableElementKey = Guid.NewGuid().ToString("N"),
            Properties = new List<NwcPropertyValue>
            {
                new NwcPropertyValue { ParameterGuid = guid, Value = value },
            },
        };
    }
}
