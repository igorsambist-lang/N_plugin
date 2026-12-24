using System;
using NPlugin.Core.Coordination;

namespace NPlugin.Core.ClashAnalysis;

public sealed class ExceptionReconciliationRecord
{
    public string SchemaVersion { get; set; } = "1.0";
    public string ProjectId { get; set; } = "";
    public string PreviousSourceRunId { get; set; } = "";
    public string PreviousAnalysisRunId { get; set; } = "";
    public string CurrentSourceRunId { get; set; } = "";
    public string CurrentAnalysisRunId { get; set; } = "";
    public string PreviousResultId { get; set; } = "";
    public string CurrentResultId { get; set; } = "";
    public string State { get; set; } = "";
    public string MatchMethod { get; set; } = "";
    public string Reason { get; set; } = "";
    public string PreviousClassification { get; set; } = "";
    public string PreviousReasonCode { get; set; } = "";
    public string PreviousEvidenceReference { get; set; } = "";
    public string PreviousAuthor { get; set; } = "";
    public DateTime? PreviousDecisionAtUtc { get; set; }
    public string PreviousPolicyVersion { get; set; } = "";
    public NativeClashStatus PreviousNativeStatus { get; set; }
    public NativeClashStatus CurrentNativeStatus { get; set; }
    public bool TestOrToleranceChanged { get; set; }
    public bool AutomaticApprovalInherited { get; set; }
}


public sealed class ResolutionReconciliationRecord
{
    public string SchemaVersion { get; set; } = "1.0";
    public string ProjectId { get; set; } = "";
    public string PreviousSourceRunId { get; set; } = "";
    public string PreviousAnalysisRunId { get; set; } = "";
    public string CurrentSourceRunId { get; set; } = "";
    public string CurrentAnalysisRunId { get; set; } = "";
    public string PreviousResultId { get; set; } = "";
    public string CurrentResultId { get; set; } = "";
    public string State { get; set; } = "";
    public string MatchMethod { get; set; } = "";
    public string Reason { get; set; } = "";
    public ResolutionState PreviousResolution { get; set; }
    public string PreviousCandidateId { get; set; } = "";
    public string PreviousAuthor { get; set; } = "";
    public DateTime? PreviousDecisionAtUtc { get; set; }
    public NativeClashStatus PreviousNativeStatus { get; set; }
    public NativeClashStatus CurrentNativeStatus { get; set; }
    public bool TestOrToleranceChanged { get; set; }
    public bool NativeResolvedConfirmed { get; set; }
}
