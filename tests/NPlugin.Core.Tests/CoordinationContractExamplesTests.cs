using System;
using System.IO;
using System.Linq;
using NPlugin.Core.Clash;
using NPlugin.Core.Coordination;
using Xunit;

namespace NPlugin.Core.Tests;

public class CoordinationContractExamplesTests
{
    [Fact]
    public void TaskExample_ThreeSelectedModelsGenerateNineTests()
    {
        var task = Json.Deserialize<CoordinationTask>(File.ReadAllText(Locate("coordination-task.example.json")));

        var tests = ClashMatrixGenerator.Generate(task);

        Assert.Equal(3, task.Models.Count(model => model.Selected));
        Assert.Equal(9, tests.Count);
        Assert.Contains("\"unit\": \"Millimeters\"", Json.Serialize(task.DefaultHardTolerance));
    }

    [Fact]
    public void ResponseExample_PassesProductionValidation()
    {
        var package = Json.Deserialize<EngineerResponsePackage>(File.ReadAllText(Locate("engineer-response.example.json")));
        var errors = package.Responses.SelectMany(EngineerResponseService.Validate).ToList();
        Assert.Empty(errors);
        Assert.Equal("E9001", package.Responses.Single().ResponseId);
    }

    [Fact]
    public void ExchangeExample_ReadsGroupsAndComments()
    {
        var report = NavisworksClashReportReader.Load(Locate("clash-exchange.example.xml"));
        Assert.Equal(2, report.Tests.Single().Results.Count);
        Assert.Single(report.Tests.Single().Results.Where(result => result.GroupName == "ОВ_Приток"));
        Assert.Equal("approved", report.Tests.Single().Results.Single(result => result.Name == "Конфликт2").Status);
    }

    [Fact]
    public void NewEnums_ReadNumericLegacyValues()
    {
        var tolerance = Json.Deserialize<LinearTolerance>("{\"value\":0.02,\"unit\":0}");
        var kind = Json.Deserialize<ClashKind>("3");
        Assert.Equal(LengthUnit.Millimeters, tolerance.Unit);
        Assert.Equal(ClashKind.Duplicates, kind);
    }

    private static string Locate(string name)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            var candidate = Path.Combine(directory.FullName, "contracts", name);
            if (File.Exists(candidate)) return candidate;
            directory = directory.Parent;
        }
        throw new FileNotFoundException(name);
    }
}
