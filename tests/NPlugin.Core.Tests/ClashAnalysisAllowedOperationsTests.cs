using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NPlugin.Core.ClashAnalysis;
using Xunit;

namespace NPlugin.Core.Tests;

public class ClashAnalysisAllowedOperationsTests
{
    [Fact]
    public void RerouteOnlyRule_BlocksMoveButAllowsDogleg()
    {
        var scene = ClashAnalysisGeometryTests.Scene(false);
        var profile = Profile(ClashDisposition.LocalReroute);
        var result = ClashAnalysisGeometryTests.Result(scene);

        Assert.Empty(new MoveCandidateGenerator().Generate(result, scene, profile, "revision", CancellationToken.None));
        Assert.Contains(new LocalRerouteCandidateGenerator().Generate(result, scene, profile, "revision", CancellationToken.None),
            item => item.GeometryValidation == ProposalValidation.Approximate);
    }

    [Fact]
    public void MoveOnlyRule_AllowsMoveAndBlocksDoglegAndAStar()
    {
        var scene = ClashAnalysisGeometryTests.Scene(false);
        var profile = Profile(ClashDisposition.Move);
        var result = ClashAnalysisGeometryTests.Result(scene);

        Assert.Contains(new MoveCandidateGenerator().Generate(result, scene, profile, "revision", CancellationToken.None),
            item => item.GeometryValidation == ProposalValidation.Approximate);
        Assert.Empty(new LocalRerouteCandidateGenerator().Generate(result, scene, profile, "revision", CancellationToken.None));
        Assert.Empty(new GridRerouteCandidateGenerator().Generate(result, scene, profile, "revision", CancellationToken.None));
    }

    private static ClashAnalysisProfile Profile(ClashDisposition operation)
    {
        var profile = ClashAnalysisGeometryTests.Profile();
        profile.MoveSearch.ClearanceMillimeters = 25;
        profile.PriorityPolicy.Rules.Single(item => item.RuleId == "small-branches").AllowedOperations = new List<ClashDisposition> { operation };
        return profile;
    }
}
