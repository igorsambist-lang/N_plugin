using System;
using System.IO;
using System.Linq;

namespace NPlugin.Core.ClashAnalysis;

public static class ClashPilotReportWriter
{
    public static string Write(ClashAnalysisSnapshot snapshot, string directory)
    {
        if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
        Directory.CreateDirectory(directory);
        var results = snapshot.Results;
        var candidates = results.SelectMany(item => item.Candidates).ToList();
        var reviewMinutes = results.Where(item => item.Review.AtUtc.HasValue)
            .Select(item => (item.Review.AtUtc.Value - snapshot.Manifest.CreatedAtUtc).TotalMinutes).Where(value => value >= 0).OrderBy(value => value).ToList();
        var report = new ClashPilotReport
        {
            ProjectId = snapshot.Manifest.ProjectId,
            SourceRunId = snapshot.Manifest.SourceRunId,
            AnalysisRunId = snapshot.Manifest.AnalysisRunId,
            SourceResults = results.Count,
            ActiveResults = results.Count(ClashAnalysisReportWriter.IsActive),
            ConfirmedResults = results.Count(item => item.Review.State == ReviewState.Confirmed || item.Review.State == ReviewState.Edited),
            AuthorizedExceptions = results.Count(item => item.Review.Resolution == ResolutionState.AuthorizedException),
            VerifiedResolvedResults = results.Count(ClashAnalysisReportWriter.IsVerifiedResolved),
            PendingSynchronization = results.Count(item => item.Review.SynchronizationState == "PendingSync"),
            StaleResults = results.Count(item => item.IsStale),
            Candidates = candidates.Count,
            VerifiedCandidates = candidates.Count(item => item.GeometryValidation == ProposalValidation.VerifiedWithinSnapshot),
            ApproximateCandidates = candidates.Count(item => item.GeometryValidation == ProposalValidation.Approximate),
            NeedsDataCandidates = candidates.Count(item => item.GeometryValidation == ProposalValidation.NeedsData),
            InvalidCandidates = candidates.Count(item => item.GeometryValidation == ProposalValidation.Invalid),
            NoFeasibleResults = results.Count(item => item.Assessment.Disposition == ClashDisposition.NoFeasibleSolution),
            ApprovedCandidates = results.Count(item => item.Review.Resolution == ResolutionState.ActionPlanned && !string.IsNullOrWhiteSpace(item.Review.SelectedCandidateId)),
            FirstChoiceAccepted = results.Count(item => FirstChoice(item)),
            ShadowPredictions = results.Count(item => item.ShadowPrediction != null),
            ShadowReviewRequired = results.Count(item => item.ShadowPrediction?.RequiresReview == true),
            MedianReviewMinutes = reviewMinutes.Count == 0 ? (double?)null : reviewMinutes[reviewMinutes.Count / 2],
        };
        var path = Path.Combine(directory, "pilot.json");
        using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            System.Text.Json.JsonSerializer.Serialize(stream, report, new System.Text.Json.JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
            });
        return path;
    }

    private static bool FirstChoice(AnalyticalResult result)
    {
        if (string.IsNullOrWhiteSpace(result.Review.SelectedCandidateId) || result.Review.Resolution != ResolutionState.ActionPlanned) return false;
        var first = result.Candidates.FirstOrDefault(item => item.GeometryValidation == ProposalValidation.Approximate || item.GeometryValidation == ProposalValidation.VerifiedWithinSnapshot);
        return first?.CandidateId == result.Review.SelectedCandidateId;
    }
}
