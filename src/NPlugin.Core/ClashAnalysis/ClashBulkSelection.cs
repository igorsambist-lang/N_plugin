using System.Collections.Generic;
using System.Linq;

namespace NPlugin.Core.ClashAnalysis;

public static class ClashBulkSelection
{
    public static List<AnalyticalResult> Editable(IEnumerable<AnalyticalResult> results) => (results ?? Enumerable.Empty<AnalyticalResult>())
        .Where(item => item != null && !item.IsStale && item.Review.State != ReviewState.Stale && item.Review.State != ReviewState.Conflict).ToList();

    public static List<AnalyticalResult> PendingPublication(IEnumerable<AnalyticalResult> results) => Editable(results)
        .Where(item => item.Review.Resolution == ResolutionState.AuthorizedException &&
            !(item.Review.SynchronizationState == "Synchronized" && item.NativeStatusAfter == Coordination.NativeClashStatus.Approved) &&
            ClashPublicationPlanner.EligibilityError(item) == null).ToList();
}
