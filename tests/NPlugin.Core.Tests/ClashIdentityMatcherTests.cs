using NPlugin.Core.ClashAnalysis;
using NPlugin.Core.Coordination;
using Xunit;

namespace NPlugin.Core.Tests;

public class ClashIdentityMatcherTests
{
    [Fact]
    public void PathOnlyIdentity_IsNotTransferredBetweenRevisions()
    {
        var previous = Record("M1", "M2");
        previous.ElementA.UniqueId = "";
        previous.ElementA.InstancePath = "0.12.44";
        previous.ElementA.StableItemGuid = System.Guid.Empty.ToString();
        var current = Record("M1", "M2");
        current.ElementA.UniqueId = "";
        current.ElementA.InstancePath = previous.ElementA.InstancePath;
        current.ElementA.StableItemGuid = previous.ElementA.StableItemGuid;

        var match = ClashIdentityMatcher.Match(previous, new[] { current });

        Assert.Null(match.Current);
        Assert.Contains("index path", match.Reason);
    }

    [Fact]
    public void NativeGuid_RequiresPointMatchEvenWhenGuidPersists()
    {
        var previous = Record("M1", "M2");
        var current = Record("M1", "M2");
        current.Point = new ClashPointMeters { X = 0.01 };

        var match = ClashIdentityMatcher.Match(previous, new[] { current });

        Assert.Null(match.Current);
    }

    [Fact]
    public void NestedLinkInstancePath_IsPartOfCanonicalIdentity()
    {
        var nested = new ClashElementIdentity { ModelId = "M1", UniqueId = "A", LinkInstancePath = new System.Collections.Generic.List<string> { "outer", "inner" } };
        var other = new ClashElementIdentity { ModelId = "M1", UniqueId = "A", LinkInstancePath = new System.Collections.Generic.List<string> { "other", "inner" } };

        Assert.NotEqual(nested.StableKey(), other.StableKey());
        Assert.Contains("outer/inner", nested.StableKey());
    }

    private static ClashResultRecord Record(string modelA, string modelB) => new ClashResultRecord
    {
        TestId = "T1",
        NativeGuid = "native-1",
        ElementA = new ClashElementIdentity { ModelId = modelA, UniqueId = "A" },
        ElementB = new ClashElementIdentity { ModelId = modelB, UniqueId = "B" },
        Point = new ClashPointMeters(),
    };
}
