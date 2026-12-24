using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NPlugin.Core.ClashAnalysis;
using Xunit;

namespace NPlugin.Core.Tests;

public class ClashAnalysisRerouteTests
{
    private readonly Xunit.Abstractions.ITestOutputHelper _output;
    public ClashAnalysisRerouteTests(Xunit.Abstractions.ITestOutputHelper output) { _output = output; }
    [Fact]
    public void Dogleg_PreservesEndpointsAndValidatesEverySweptSegment()
    {
        var scene = ClashAnalysisGeometryTests.Scene(false);
        var result = ClashAnalysisGeometryTests.Result(scene);
        var profile = ClashAnalysisGeometryTests.Profile();
        profile.MoveSearch.ClearanceMillimeters = 25;

        var candidates = new LocalRerouteCandidateGenerator().Generate(result, scene, profile, "revision", CancellationToken.None);

        foreach (var item in candidates) _output.WriteLine($"{item.CandidateId} {item.GeometryValidation} {string.Join(";", item.RejectionReasons)} path={item.ProposedCenterline.Count}");
        var valid = candidates.Where(item => item.GeometryValidation == ProposalValidation.Approximate).ToList();
        Assert.NotEmpty(valid);
        var candidate = valid.First();
        Assert.Equal(ClashDisposition.LocalReroute, candidate.Kind);
        Assert.Equal(6, candidate.ProposedCenterline.Count);
        Assert.InRange(Assert.Single(candidate.RequiredFittingAnglesDegrees), 0.000001, 90);
        Assert.Equal(2, candidate.FixedAnchors.Count);
        Assert.Equal(candidate.ProposedCenterline.First().X, candidate.FixedAnchors.First().X);
        Assert.Equal(candidate.ProposedCenterline.Last().X, candidate.FixedAnchors.Last().X);
        Assert.True(candidate.AddedLengthMillimeters > 0);
        Assert.Null(candidate.Translation);
        Assert.False(candidate.EligibleForExecutionHandoff);
        Assert.Contains(candidate.RequiredDisciplineChecks, item => item.Contains("фасонных"));
        Assert.Contains(candidate.ConstraintChecks, item => item.CheckId == "swept-segments" && item.State == "Passed");
        Assert.Contains(candidate.ConstraintChecks, item => item.CheckId == "fitting-angle" && item.State == "NeedsData");
        Assert.Equal(ClashDisposition.LocalReroute, result.Assessment.Disposition);
    }

    [Fact]
    public void Dogleg_ThirdElement_IsIncludedInClearanceValidation()
    {
        var scene = ClashAnalysisGeometryTests.Scene(true);
        var result = ClashAnalysisGeometryTests.Result(scene);
        var profile = ClashAnalysisGeometryTests.Profile();
        profile.MoveSearch.ClearanceMillimeters = 25;

        var candidates = new LocalRerouteCandidateGenerator().Generate(result, scene, profile, "revision", CancellationToken.None);

        Assert.All(candidates.Where(item => item.GeometryValidation == ProposalValidation.Approximate),
            item => Assert.Contains(item.ConstraintChecks, check => check.CheckId == "swept-segments"));
        Assert.NotEmpty(candidates);
        Assert.All(candidates.Where(item => item.GeometryValidation == ProposalValidation.Approximate), item => Assert.DoesNotContain(item.RejectionReasons, reason => reason.Contains("pipe")));
    }

    [Fact]
    public void Dogleg_NoSizeCompatibleRoutingRule_RejectsCandidate()
    {
        var scene = ClashAnalysisGeometryTests.Scene(false);
        var target = scene.Elements.Single(item => item.Identity.UniqueId == "duct");
        target.RoutingPreferencesVerified = true;
        target.NominalDiameterMillimeters = 200;
        target.RoutingPreferences = new List<RoutingPreferenceRecord>
        {
            new RoutingPreferenceRecord
            {
                GroupType = "Elbows",
                PartId = 42,
                PartName = "Small elbow",
                CriteriaVerified = true,
                Criteria = new List<RoutingCriterionRecord>
                {
                    new RoutingCriterionRecord { CriterionType = "PrimarySizeCriterion", RangeSemantics = "Explicit", MinimumSizeMillimeters = 50, MaximumSizeMillimeters = 150 },
                },
            },
        };
        var result = ClashAnalysisGeometryTests.Result(scene);

        var candidates = new LocalRerouteCandidateGenerator().Generate(result, scene, ClashAnalysisGeometryTests.Profile(), "revision", CancellationToken.None);

        Assert.NotEmpty(candidates);
        Assert.All(candidates, item => Assert.Equal(ProposalValidation.Invalid, item.GeometryValidation));
        Assert.Contains(candidates.SelectMany(item => item.RejectionReasons), item => item.Contains("номинальный диаметр"));
    }

    [Fact]
    public void Dogleg_ShortSegment_DoesNotInventPath()
    {
        var scene = ClashAnalysisGeometryTests.Scene(false);
        var target = scene.Elements.Single(item => item.Identity.UniqueId == "duct");
        target.Bounds.Max.X = 100;
        target.Bounds.Min.X = 0;
        target.SegmentStart.X = 0;
        target.SegmentEnd.X = 100;
        var result = ClashAnalysisGeometryTests.Result(scene);
        var profile = ClashAnalysisGeometryTests.Profile();
        profile.RerouteSearch.MinimumStraightMillimeters = 50;

        var candidates = new LocalRerouteCandidateGenerator().Generate(result, scene, profile, "revision", CancellationToken.None);

        Assert.Empty(candidates);
    }
}
