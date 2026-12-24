using System.Collections.Generic;
using System.Threading;
using NPlugin.Core.Coordination;

namespace NPlugin.Core.ClashAnalysis;

public interface IRuleEngine
{
    ClashAssessment Classify(ClashRecord record, ClashAnalysisProfile profile);
}

public interface IPriorityPolicyResolver
{
    PriorityDecision Resolve(ClashElementAnalysis element, PriorityPolicy policy);
}

public interface IClashClassifier
{
    ClashAssessment Classify(ClashRecord record, ClashAnalysisProfile profile);
}

public interface IFeatureExtractor
{
    FeatureSnapshot Extract(ClashRecord record, string schemaVersion);
}

public interface IGroupBuilder
{
    List<AnalyticalGroup> Build(IList<AnalyticalResult> results, SpatialGroupingOptions options, CancellationToken cancellationToken = default);
}

public interface IGeometryProvider
{
    bool HasVerifiedGeometry(ClashRecord record);
}

public interface ICandidateGenerator
{
    List<SolutionCandidate> Generate(AnalyticalResult result, ClashAnalysisProfile profile, CancellationToken cancellationToken);
}

public interface ICandidateValidator
{
    ProposalValidation Validate(SolutionCandidate candidate, ClashRecord source, CancellationToken cancellationToken);
}

public interface IReviewService
{
    ClashAnalysisSnapshot Apply(string projectId, string sourceRunId, string analysisRunId, ReviewAction action);
}

public interface IFeedbackRepository
{
    IReadOnlyList<ClashAnalysisEvent> Events(string projectId, string sourceRunId, string analysisRunId);
}

public interface IModelRegistry
{
    string ActiveModelVersion(string projectId, string featureSchemaVersion);
}

public interface IClashAnalysisService
{
    ClashAnalysisSnapshot Analyze(CoordinationTask task, ClashRunSnapshot source, string configurationJson,
        string sourceDirectory, ClashAnalysisProfile profile, CancellationToken cancellationToken, AnalysisGeometrySnapshot geometry = null,
        RevitTopologySidecar topology = null, IShadowClassifier shadowClassifier = null);
    ClashAnalysisSnapshot Resume(CoordinationTask task, ClashRunSnapshot source, string configurationJson,
        string sourceDirectory, string analysisRunId, ClashAnalysisProfile profile, CancellationToken cancellationToken,
        AnalysisGeometrySnapshot geometry = null, RevitTopologySidecar topology = null, IShadowClassifier shadowClassifier = null);
}
