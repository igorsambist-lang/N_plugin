using NPlugin.Core.Coordination;
using Xunit;

namespace NPlugin.Core.Tests;

public class NavisworksResponseUpdatePolicyTests
{
    [Theory]
    [InlineData("New", "New", "Approved", false, "Validated")]
    [InlineData("New", "Reviewed", "Approved", false, "Conflict")]
    [InlineData("Approved", "Reviewed", "Approved", true, "Synchronized")]
    [InlineData("Reviewed", "Reviewed", "Approved", true, "Conflict")]
    [InlineData("new", "", "Approved", false, "Validated")]
    public void Evaluate_ChecksIdempotencyBeforeExpectedStatus(string current, string expected, string requested,
        bool responseCommentExists, string state)
    {
        Assert.Equal(state, NavisworksResponseUpdatePolicy.Evaluate(current, expected, requested, responseCommentExists));
    }
}
