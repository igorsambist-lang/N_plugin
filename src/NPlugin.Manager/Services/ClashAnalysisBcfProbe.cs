using System;
using NPlugin.Core.ClashAnalysis;
using NPlugin.Core.Coordination;
using NPlugin.ClashAnalysis.Reporting;

namespace NPlugin.Manager.Services;

public static class ClashAnalysisBcfProbe
{
    public static BcfValidationResult Run(string outputDirectory, string schemaDirectory)
    {
        var snapshot = new ClashAnalysisSnapshot
        {
            Manifest = new ClashAnalysisRunManifest
            {
                ProjectId = "BCF-PROBE",
                SourceRunId = "R1",
                AnalysisRunId = "A1",
                ResultCount = 1,
                CreatedAtUtc = new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc),
            },
        };
        var result = new AnalyticalResult
        {
            ResultId = "C1",
            Record = new ClashRecord
            {
                Source = new ClashResultRecord
                {
                    ProjectId = "BCF-PROBE",
                    RunId = "R1",
                    ResultId = "C1",
                    TestId = "T1",
                    Kind = ClashKind.Hard,
                    NativeGuid = Guid.NewGuid().ToString(),
                },
                ElementA = new ClashElementAnalysis
                {
                    IfcGuid = "0$abcdefghijklmnopqrst",
                    Identity = new ClashElementIdentity { ModelId = "M1", UniqueId = "duct-1", DisplayName = "Duct" },
                },
                ElementB = new ClashElementAnalysis
                {
                    Identity = new ClashElementIdentity { ModelId = "M2", UniqueId = "beam-1", DisplayName = "Beam" },
                },
                PointMillimeters = new ClashPointMillimeters { X = 1000, Y = 2000, Z = 3000 },
            },
            Assessment = new ClashAssessment
            {
                Classification = ClashClassification.ActionableReal,
                Severity = ClashSeverity.High,
                Disposition = ClashDisposition.Move,
            },
        };
        result.Candidates.Add(new SolutionCandidate
        {
            CandidateId = "MOVE-1",
            Kind = ClashDisposition.Move,
            Translation = new ClashVectorMillimeters { X = 100 },
            GeometryValidation = ProposalValidation.Approximate,
        });
        result.Review.SelectedCandidateId = "MOVE-1";
        snapshot.Results.Add(result);
        ClashAnalysisBcfWriter.Write(snapshot, outputDirectory);
        return ClashAnalysisBcfValidator.Validate(System.IO.Path.Combine(outputDirectory, "analysis.bcf"), schemaDirectory);
    }
}
