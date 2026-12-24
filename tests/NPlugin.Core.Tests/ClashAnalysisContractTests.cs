using System;
using System.IO;
using System.Linq;
using NPlugin.Core;
using NPlugin.Core.ClashAnalysis;
using Xunit;

namespace NPlugin.Core.Tests;

public class ClashAnalysisContractTests
{
    [Fact]
    public void GoldenExample_RoundTripsWithoutTurningApproximateCandidateIntoExecution()
    {
        var path = Locate("clash-analysis.example.json");
        var snapshot = Json.Deserialize<ClashAnalysisSnapshot>(File.ReadAllText(path));

        Assert.Equal("1.0", snapshot.Manifest.SchemaVersion);
        Assert.Equal("R202612210001", snapshot.Manifest.SourceRunId);
        var result = Assert.Single(snapshot.Results);
        Assert.Equal(ClashClassification.ActionableReal, result.EffectiveClassification);
        Assert.Equal(ClashSeverity.Critical, result.EffectiveSeverity);
        Assert.Equal("SOURCE-GROUP-UNCHANGED", result.Record.Source.GroupId);
        Assert.Equal(10000, result.Record.PointMillimeters.X);
        var candidate = Assert.Single(result.Candidates);
        Assert.Equal(ProposalValidation.Approximate, candidate.GeometryValidation);
        Assert.False(candidate.EligibleForExecutionHandoff);
        Assert.Null(result.Assessment.MlModelVersion);
        Assert.Null(result.Assessment.CalibratedConfidence);
        Assert.DoesNotContain("decision", result.Assessment.Features.Categorical.Keys, StringComparer.OrdinalIgnoreCase);

        var roundTrip = Json.Deserialize<ClashAnalysisSnapshot>(Json.Serialize(snapshot));
        Assert.Equal(candidate.Translation.X, roundTrip.Results[0].Candidates[0].Translation.X);
        Assert.False(roundTrip.Results[0].Candidates[0].EligibleForExecutionHandoff);
        Assert.Contains("draft/2020-12", File.ReadAllText(Locate("clash-analysis.schema.json")));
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
