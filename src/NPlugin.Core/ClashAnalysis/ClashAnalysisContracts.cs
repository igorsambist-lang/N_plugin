using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using NPlugin.Core.Coordination;

namespace NPlugin.Core.ClashAnalysis;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ClashAnalysisState
{
    Draft,
    WaitingForClashRun,
    ValidatingInputs,
    Extracting,
    Grouping,
    Classifying,
    GeneratingCandidates,
    ValidatingCandidates,
    ReadyForReview,
    Reviewing,
    Publishing,
    Published,
    Failed,
    Cancelled,
    Stale,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ClashClassification
{
    ActionableReal,
    SuspectedFalsePositive,
    IntentionalAllowed,
    PlannedOpening,
    DuplicateReport,
    NeedsReview,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ClashSeverity
{
    Critical,
    High,
    Medium,
    Low,
    Unrated,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ClashDisposition
{
    Move,
    LocalReroute,
    OpeningRequest,
    ModelCorrection,
    DesignReview,
    NoActionCandidate,
    NoFeasibleSolution,
    InsufficientData,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ReviewState
{
    Pending,
    Confirmed,
    Rejected,
    Edited,
    Deferred,
    Conflict,
    Stale,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ProposalValidation
{
    VerifiedWithinSnapshot,
    Approximate,
    NeedsData,
    Invalid,
    NotEvaluated,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ResolutionState
{
    Open,
    AuthorizedException,
    ActionPlanned,
    ActionIssued,
    RecheckRequired,
    VerifiedResolved,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MobilityPolicy
{
    HardLock,
    Conditional,
    NoAutoProposal,
}

public sealed class PriorityRule
{
    public string RuleId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string ModelId { get; set; } = "";
    public string SectionCode { get; set; } = "";
    public string CategoryContains { get; set; } = "";
    public string SystemContains { get; set; } = "";
    public string DisciplineContains { get; set; } = "";
    public double? MinimumOuterSizeMillimeters { get; set; }
    public double? MaximumOuterSizeMillimeters { get; set; }
    public List<ClashDisposition> AllowedOperations { get; set; } = new List<ClashDisposition>();
    public int Rank { get; set; } = 6;
    public MobilityPolicy Mobility { get; set; } = MobilityPolicy.NoAutoProposal;
    public bool IsReleaseLock { get; set; }
    public bool IsEnabled { get; set; } = true;
}

public sealed class PriorityPolicy
{
    public string PolicyId { get; set; } = "clash-priority-default";
    public int Version { get; set; } = 1;
    public string Author { get; set; } = "N Plugin";
    public DateTime? ApprovedAtUtc { get; set; }
    public List<PriorityRule> Rules { get; set; } = new List<PriorityRule>();
}

public sealed class SpatialGroupingOptions
{
    public bool UseDbscan { get; set; } = true;
    public double EpsMillimeters { get; set; } = 1500;
    public int MinPoints { get; set; } = 2;
    public double DuplicatePointToleranceMillimeters { get; set; } = 1;
    public int MaximumGroupSize { get; set; } = 100;
}

public sealed class ClashAnalysisProfile
{
    public string ProfileId { get; set; } = "clash-analysis-default";
    public int Version { get; set; } = 1;
    public string FeatureSchemaVersion { get; set; } = "1.0";
    public bool AllowIncompleteAnalysis { get; set; }
    public double IdentityPointToleranceMillimeters { get; set; } = 1;
    public PriorityPolicy PriorityPolicy { get; set; } = new PriorityPolicy();
    public SpatialGroupingOptions Grouping { get; set; } = new SpatialGroupingOptions();
    public MoveSearchOptions MoveSearch { get; set; } = new MoveSearchOptions();
    public RerouteSearchOptions RerouteSearch { get; set; } = new RerouteSearchOptions();
    public AStarSearchOptions AStarSearch { get; set; } = new AStarSearchOptions();
}

public sealed class PriorityDecision
{
    public MobilityPolicy Mobility { get; set; } = MobilityPolicy.NoAutoProposal;
    public int Rank { get; set; } = -1;
    public string RuleId { get; set; } = "unknown";
    public string Reason { get; set; } = "Недостаточно проверенных сведений об элементе.";
    public bool IsAmbiguous { get; set; }
    public List<ClashDisposition> AllowedOperations { get; set; } = new List<ClashDisposition>();
}

public sealed class ClashPointMillimeters
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; }

    public double DistanceTo(ClashPointMillimeters other)
    {
        if (other == null) return double.PositiveInfinity;
        var x = X - other.X;
        var y = Y - other.Y;
        var z = Z - other.Z;
        return Math.Sqrt(x * x + y * y + z * z);
    }
}

public sealed class ClashVectorMillimeters
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; }
}

public sealed class OpeningEvidence
{
    public bool IsExpected { get; set; }
    public bool IsApprovedByResponsibleDiscipline { get; set; }
    public string Reference { get; set; } = "";
    public string ResponsibleDiscipline { get; set; } = "";
    public string HostStableKey { get; set; } = "";
    public double? RequiredWidthMillimeters { get; set; }
    public double? RequiredHeightMillimeters { get; set; }
}

public sealed class ClashElementAnalysis
{
    public ClashElementIdentity Identity { get; set; } = new ClashElementIdentity();
    public List<string> LinkInstancePath { get; set; } = new List<string>();
    public string IfcGuid { get; set; } = "";
    public string Discipline { get; set; } = "";
    public string Category { get; set; } = "";
    public string FamilyAndType { get; set; } = "";
    public string System { get; set; } = "";
    public string Level { get; set; } = "";
    public string Zone { get; set; } = "";
    public string SourceSection { get; set; } = "";
    public bool? IsPinned { get; set; }
    public bool? IsHosted { get; set; }
    public bool? HasConnectorTopology { get; set; }
    public bool? IsGravityFlow { get; set; }
    public string ExplicitMobility { get; set; } = "";
    public double? OuterWidthMillimeters { get; set; }
    public double? OuterHeightMillimeters { get; set; }
    public double? OuterDiameterMillimeters { get; set; }
    public ClashVectorMillimeters LocalAxisInWorld { get; set; }
    public List<string> DataWarnings { get; set; } = new List<string>();
    public Dictionary<string, string> SourceQuality { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public string StableKey()
    {
        if (Identity == null) return "unknown:";
        if (!string.IsNullOrWhiteSpace(Identity.UniqueId))
            return "revit:" + (Identity.ModelId ?? "") + ":" + string.Join("/", LinkInstancePath ?? new List<string>()) + ":" + Identity.UniqueId;
        return Identity.StableKey();
    }
}

public sealed class ClashRecord
{
    public ClashResultRecord Source { get; set; } = new ClashResultRecord();
    public ClashElementAnalysis ElementA { get; set; } = new ClashElementAnalysis();
    public ClashElementAnalysis ElementB { get; set; } = new ClashElementAnalysis();
    public double ToleranceMillimeters { get; set; }
    public string SourceToleranceUnit { get; set; } = "m";
    public ClashPointMillimeters PointMillimeters { get; set; }
    public string WorldCoordinateFrameId { get; set; } = "NavisworksDocumentWorld";
    public string DistanceSemantics { get; set; } = "ClashDetectiveReportDistance_Unspecified";
    public OpeningEvidence Opening { get; set; } = new OpeningEvidence();
    public bool HasVerifiedSolidGeometry { get; set; }
    public bool HasCompleteNeighborGeometry { get; set; }
    public bool IsDuplicateReport { get; set; }
    public int ConnectedClashCount { get; set; }
    public List<string> DataWarnings { get; set; } = new List<string>();

    public string CanonicalPairKey()
    {
        var left = ElementA?.StableKey() ?? "";
        var right = ElementB?.StableKey() ?? "";
        return string.CompareOrdinal(left, right) <= 0 ? left + "|" + right : right + "|" + left;
    }
}

public sealed class FeatureSnapshot
{
    public string SchemaVersion { get; set; } = "1.0";
    public Dictionary<string, double> Numeric { get; set; } = new Dictionary<string, double>(StringComparer.Ordinal);
    public Dictionary<string, string> Categorical { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
    public List<string> Missing { get; set; } = new List<string>();
}

public sealed class RuleEvidence
{
    public string RuleId { get; set; } = "";
    public string Message { get; set; } = "";
    public string Source { get; set; } = "";
    public string PolicyVersion { get; set; } = "";
}

public sealed class ClashAssessment
{
    public ClashClassification Classification { get; set; } = ClashClassification.NeedsReview;
    public ClashSeverity Severity { get; set; } = ClashSeverity.Unrated;
    public ClashDisposition Disposition { get; set; } = ClashDisposition.InsufficientData;
    public string DecisionBasis { get; set; } = "Rules";
    public string MlModelVersion { get; set; }
    public double? CalibratedConfidence { get; set; }
    public FeatureSnapshot Features { get; set; } = new FeatureSnapshot();
    public List<RuleEvidence> Evidence { get; set; } = new List<RuleEvidence>();
    public List<string> Warnings { get; set; } = new List<string>();
    public List<string> RequiredDisciplineChecks { get; set; } = new List<string>();
}

public sealed class CandidateConstraintCheck
{
    public string CheckId { get; set; } = "";
    public string State { get; set; } = "NotEvaluated";
    public string Details { get; set; } = "";
    public string Source { get; set; } = "";
}

public sealed class SolutionCandidate
{
    public string CandidateId { get; set; } = Guid.NewGuid().ToString("N");
    public ClashDisposition Kind { get; set; } = ClashDisposition.NoActionCandidate;
    public ClashElementIdentity Target { get; set; }
    public List<string> AffectedElementIds { get; set; } = new List<string>();
    public string WorldCoordinateFrameId { get; set; } = "NavisworksDocumentWorld";
    public string Units { get; set; } = "mm";
    public ClashVectorMillimeters Translation { get; set; }
    public List<ClashPointMillimeters> ProposedCenterline { get; set; } = new List<ClashPointMillimeters>();
    public GeometryBoundingBox OriginalBounds { get; set; }
    public GeometryBoundingBox ProposedBounds { get; set; }
    public List<ClashPointMillimeters> FixedAnchors { get; set; } = new List<ClashPointMillimeters>();
    public List<string> DependentOperations { get; set; } = new List<string>();
    public string SourceRevisionHash { get; set; } = "";
    public ProposalValidation GeometryValidation { get; set; } = ProposalValidation.NotEvaluated;
    public List<CandidateConstraintCheck> ConstraintChecks { get; set; } = new List<CandidateConstraintCheck>();
    public List<string> RequiredDisciplineChecks { get; set; } = new List<string>();
    public List<string> AlternativeCandidateIds { get; set; } = new List<string>();
    public bool EligibleForExecutionHandoff { get; set; }
    public double? Cost { get; set; }
    public string EngineeringRisk { get; set; } = "Unknown";
    public double? AddedLengthMillimeters { get; set; }
    public List<double> RequiredFittingAnglesDegrees { get; set; } = new List<double>();
    public int RequiredFittingCount { get; set; }
    public List<string> RequiredFittings { get; set; } = new List<string>();
    public Dictionary<string, double> CostComponents { get; set; } = new Dictionary<string, double>(StringComparer.Ordinal);
    public List<string> RejectionReasons { get; set; } = new List<string>();
    public OpeningRequestDetails OpeningRequest { get; set; }
}

public sealed class OpeningRequestDetails
{
    public string RequestId { get; set; } = "";
    public string HostStableKey { get; set; } = "";
    public ClashPointMillimeters Point { get; set; }
    public double? WidthMillimeters { get; set; }
    public double? HeightMillimeters { get; set; }
    public string EvidenceReference { get; set; } = "";
    public string ResponsibleDiscipline { get; set; } = "";
    public string Status { get; set; } = "Requested";
    public DateTime? DueAtUtc { get; set; }
    public bool RequiresFirestopReview { get; set; } = true;
}

public sealed class CoordinatorReview
{
    public ReviewState State { get; set; } = ReviewState.Pending;
    public ClashClassification? Classification { get; set; }
    public ClashSeverity? Severity { get; set; }
    public ResolutionState Resolution { get; set; } = ResolutionState.Open;
    public string SelectedCandidateId { get; set; } = "";
    public string ReasonCode { get; set; } = "";
    public string Comment { get; set; } = "";
    public string EvidenceReference { get; set; } = "";
    public string Scope { get; set; } = "Result";
    public string Author { get; set; } = "";
    public DateTime? AtUtc { get; set; }
    public string SynchronizationState { get; set; } = "NotRequired";
    public string LastActionId { get; set; } = "";
}

public sealed class AnalyticalResult
{
    public string ResultId { get; set; } = "";
    public string AnalyticalGroupId { get; set; } = "";
    public string DuplicateOfResultId { get; set; } = "";
    public ClashRecord Record { get; set; } = new ClashRecord();
    public ClashAssessment Assessment { get; set; } = new ClashAssessment();
    public ShadowPrediction ShadowPrediction { get; set; }
    public List<SolutionCandidate> Candidates { get; set; } = new List<SolutionCandidate>();
    public CoordinatorReview Review { get; set; } = new CoordinatorReview();
    public NativeClashStatus NativeStatusBefore { get; set; }
    public NativeClashStatus NativeStatusAfter { get; set; }
    public int Revision { get; set; }
    public bool IsStale { get; set; }

    public ClashClassification EffectiveClassification => Review.Classification ?? Assessment.Classification;
    public ClashSeverity EffectiveSeverity => Review.Severity ?? Assessment.Severity;
}

public sealed class AnalyticalGroup
{
    public string GroupId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Kind { get; set; } = "DependencyGraph";
    public List<string> ResultIds { get; set; } = new List<string>();
    public List<string> SourceGroupIds { get; set; } = new List<string>();
    public List<string> Reasons { get; set; } = new List<string>();
    public bool RequiresManualSplit { get; set; }
    public bool IsManuallyEdited { get; set; }
}
