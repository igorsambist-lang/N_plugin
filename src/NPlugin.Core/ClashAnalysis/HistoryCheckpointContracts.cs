using System.Collections.Generic;
using NPlugin.Core.Coordination;

namespace NPlugin.Core.ClashAnalysis;

public sealed class ClashAnalysisResultCheckpoint
{
    public string ResultId { get; set; } = "";
    public string AnalyticalGroupId { get; set; } = "";
    public CoordinatorReview Review { get; set; } = new CoordinatorReview();
    public List<SolutionCandidate> Candidates { get; set; } = new List<SolutionCandidate>();
    public NativeClashStatus NativeStatusBefore { get; set; }
    public NativeClashStatus NativeStatusAfter { get; set; }
    public int Revision { get; set; }
    public bool IsStale { get; set; }

    public static ClashAnalysisResultCheckpoint From(AnalyticalResult result) => new ClashAnalysisResultCheckpoint
    {
        ResultId = result.ResultId,
        AnalyticalGroupId = result.AnalyticalGroupId,
        Review = Json.Deserialize<CoordinatorReview>(Json.Serialize(result.Review)),
        Candidates = Json.Deserialize<List<SolutionCandidate>>(Json.Serialize(result.Candidates)),
        NativeStatusBefore = result.NativeStatusBefore,
        NativeStatusAfter = result.NativeStatusAfter,
        Revision = result.Revision,
        IsStale = result.IsStale,
    };
}

public sealed class UndoActionPayload
{
    public string TargetActionId { get; set; } = "";
}
