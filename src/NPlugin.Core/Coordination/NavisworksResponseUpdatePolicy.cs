using System;

namespace NPlugin.Core.Coordination;

public static class NavisworksResponseUpdatePolicy
{
    public static string Evaluate(string currentStatus, string expectedStatus, string requestedStatus, bool responseCommentExists)
    {
        if (responseCommentExists)
            return string.Equals(currentStatus, requestedStatus, StringComparison.OrdinalIgnoreCase) ? "Synchronized" : "Conflict";
        if (!string.IsNullOrWhiteSpace(expectedStatus) &&
            !string.Equals(currentStatus, expectedStatus, StringComparison.OrdinalIgnoreCase))
            return "Conflict";
        return "Validated";
    }
}
