using NPlugin.Core.Coordination;

namespace NPlugin.Core.ClashAnalysis;

public sealed class ClashAnalysisIndexRecord
{
    public string ResultId { get; set; } = "";
    public string AnalyticalGroupId { get; set; } = "";
    public ClashClassification Classification { get; set; }
    public ClashSeverity Severity { get; set; }
    public ClashDisposition Disposition { get; set; }
    public ReviewState ReviewState { get; set; }
    public ResolutionState Resolution { get; set; }
    public NativeClashStatus NativeStatusBefore { get; set; }
    public NativeClashStatus NativeStatusAfter { get; set; }
    public string SynchronizationState { get; set; } = "";
    public int Revision { get; set; }
    public bool IsStale { get; set; }
    public int MissingFeatureCount { get; set; }
    public bool HasWarnings { get; set; }
    public bool IsActive => Resolution != ResolutionState.VerifiedResolved && !(Resolution == ResolutionState.AuthorizedException &&
        SynchronizationState == "Synchronized" && NativeStatusAfter == NativeClashStatus.Approved);
    public bool IsAuthorized => Resolution == ResolutionState.AuthorizedException && SynchronizationState == "Synchronized" && NativeStatusAfter == NativeClashStatus.Approved;
    public bool IsResolved => Resolution == ResolutionState.VerifiedResolved && NativeStatusAfter == NativeClashStatus.Resolved;

    public static ClashAnalysisIndexRecord From(AnalyticalResult result) => new ClashAnalysisIndexRecord
    {
        ResultId = result.ResultId,
        AnalyticalGroupId = result.AnalyticalGroupId,
        Classification = result.EffectiveClassification,
        Severity = result.EffectiveSeverity,
        Disposition = result.Assessment.Disposition,
        ReviewState = result.Review.State,
        Resolution = result.Review.Resolution,
        NativeStatusBefore = result.NativeStatusBefore,
        NativeStatusAfter = result.NativeStatusAfter,
        SynchronizationState = result.Review.SynchronizationState,
        Revision = result.Revision,
        IsStale = result.IsStale,
        MissingFeatureCount = result.Assessment.Features.Missing.Count,
        HasWarnings = result.Assessment.Warnings.Count > 0 || result.Record.DataWarnings.Count > 0,
    };
}
