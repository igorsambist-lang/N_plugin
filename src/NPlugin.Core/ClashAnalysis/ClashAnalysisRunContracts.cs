using System;
using System.Collections.Generic;
using NPlugin.Core.Coordination;

namespace NPlugin.Core.ClashAnalysis;

public sealed class ClashAnalysisRunManifest
{
    public string SchemaVersion { get; set; } = "1.0";
    public string ProjectId { get; set; } = "";
    public string ClashTaskId { get; set; } = "";
    public string SourceRunId { get; set; } = "";
    public string AnalysisRunId { get; set; } = "";
    public string AnalysisProfileId { get; set; } = "";
    public int AnalysisProfileVersion { get; set; }
    public string PriorityPolicyId { get; set; } = "";
    public int PriorityPolicyVersion { get; set; }
    public string FeatureSchemaVersion { get; set; } = "1.0";
    public string MlModelVersion { get; set; }
    public string DecisionBasis { get; set; } = "Rules; ML not trained";
    public string EngineVersion { get; set; } = "E2.3";
    public ClashAnalysisState State { get; set; } = ClashAnalysisState.Draft;
    public string CurrentStage { get; set; } = "";
    public int ProgressPercent { get; set; }
    public bool IsIncomplete { get; set; }
    public bool PublicationAllowed { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedAtUtc { get; set; }
    public string SourceSnapshotSha256 { get; set; } = "";
    public string SourceConfigurationSha256 { get; set; } = "";
    public string SourceNwfSha256 { get; set; } = "";
    public string GeometrySnapshotId { get; set; } = "";
    public string GeometryCachePath { get; set; } = "";
    public bool GeometryCoverageComplete { get; set; }
    public string TopologySnapshotId { get; set; } = "";
    public Dictionary<string, string> SourceModelSha256 { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public int ResultCount { get; set; }
    public int GroupCount { get; set; }
    public int PendingReviewCount { get; set; }
    public string LastError { get; set; } = "";
}

public sealed class ClashAnalysisSnapshot
{
    public ClashAnalysisRunManifest Manifest { get; set; } = new ClashAnalysisRunManifest();
    public string ContentMode { get; set; }
    public string ResultsPath { get; set; }
    public List<AnalyticalResult> Results { get; set; } = new List<AnalyticalResult>();
    public List<AnalyticalGroup> Groups { get; set; } = new List<AnalyticalGroup>();
    public List<GroupCompatibilityPlan> GroupPlans { get; set; } = new List<GroupCompatibilityPlan>();
    public List<string> Warnings { get; set; } = new List<string>();
}

public sealed class ReviewAction
{
    public string ActionId { get; set; } = Guid.NewGuid().ToString("N");
    public string ProjectId { get; set; } = "";
    public string SourceRunId { get; set; } = "";
    public string AnalysisRunId { get; set; } = "";
    public string Kind { get; set; } = "";
    public List<string> ResultIds { get; set; } = new List<string>();
    public Dictionary<string, int> ExpectedRevisions { get; set; } = new Dictionary<string, int>(StringComparer.Ordinal);
    public ClashClassification? Classification { get; set; }
    public ClashSeverity? Severity { get; set; }
    public ResolutionState? Resolution { get; set; }
    public string CandidateId { get; set; } = "";
    public string ReasonCode { get; set; } = "";
    public string Comment { get; set; } = "";
    public string EvidenceReference { get; set; } = "";
    public string Scope { get; set; } = "Result";
    public string Author { get; set; } = "";
    public string RedoOfActionId { get; set; } = "";
}

public sealed class ClashAnalysisEvent
{
    public string EventId { get; set; } = Guid.NewGuid().ToString("N");
    public string ActionId { get; set; } = "";
    public string Kind { get; set; } = "";
    public DateTime AtUtc { get; set; } = DateTime.UtcNow;
    public string Author { get; set; } = "";
    public List<string> ResultIds { get; set; } = new List<string>();
    public Dictionary<string, int> ResultRevisions { get; set; } = new Dictionary<string, int>(StringComparer.Ordinal);
    public string PayloadJson { get; set; } = "";
    public List<ClashAnalysisResultCheckpoint> Before { get; set; } = new List<ClashAnalysisResultCheckpoint>();
}

public sealed class StatusSynchronizationRecord
{
    public string ResultId { get; set; } = "";
    public string ResponseId { get; set; } = "";
    public string State { get; set; } = "PendingSync";
    public string Message { get; set; } = "";
    public NativeClashStatus StatusBefore { get; set; }
    public NativeClashStatus StatusAfter { get; set; }
    public DateTime AtUtc { get; set; } = DateTime.UtcNow;
    public string NwfSha256Before { get; set; } = "";
    public string NwfSha256After { get; set; } = "";
}

public sealed class PublicationPreviewItem
{
    public string ResultId { get; set; } = "";
    public string TestId { get; set; } = "";
    public string ResultGuid { get; set; } = "";
    public NativeClashStatus StatusBefore { get; set; }
    public NativeClashStatus StatusAfter { get; set; } = NativeClashStatus.Approved;
    public string ResponseId { get; set; } = "";
    public string Comment { get; set; } = "";
    public string Author { get; set; } = "";
}

public sealed class PublicationPreview
{
    public string ProjectId { get; set; } = "";
    public string SourceRunId { get; set; } = "";
    public string AnalysisRunId { get; set; } = "";
    public string WorkingNwfPath { get; set; } = "";
    public string WorkingNwfSha256 { get; set; } = "";
    public string SourceSnapshotSha256 { get; set; } = "";
    public Dictionary<string, int> ExpectedRevisions { get; set; } = new Dictionary<string, int>(StringComparer.Ordinal);
    public List<PublicationPreviewItem> Items { get; set; } = new List<PublicationPreviewItem>();
    public List<string> Warnings { get; set; } = new List<string>();
}

public sealed class ClashPilotReport
{
    public string SchemaVersion { get; set; } = "1.0";
    public string ProjectId { get; set; } = "";
    public string SourceRunId { get; set; } = "";
    public string AnalysisRunId { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public int SourceResults { get; set; }
    public int ActiveResults { get; set; }
    public int ConfirmedResults { get; set; }
    public int AuthorizedExceptions { get; set; }
    public int VerifiedResolvedResults { get; set; }
    public int PendingSynchronization { get; set; }
    public int StaleResults { get; set; }
    public int Candidates { get; set; }
    public int VerifiedCandidates { get; set; }
    public int ApproximateCandidates { get; set; }
    public int NeedsDataCandidates { get; set; }
    public int InvalidCandidates { get; set; }
    public int NoFeasibleResults { get; set; }
    public int ApprovedCandidates { get; set; }
    public int FirstChoiceAccepted { get; set; }
    public int ShadowPredictions { get; set; }
    public int ShadowReviewRequired { get; set; }
    public double? MedianReviewMinutes { get; set; }
    public string Notes { get; set; } = "Synthetic/actual status counters only; no SLA or accuracy claim.";
}

public sealed class PublicationResult
{
    public string State { get; set; } = "PendingSync";
    public int Synchronized { get; set; }
    public int Pending { get; set; }
    public List<StatusSynchronizationRecord> Updates { get; set; } = new List<StatusSynchronizationRecord>();
}
