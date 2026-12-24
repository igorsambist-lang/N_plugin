using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClosedXML.Excel;
using NPlugin.ClashAnalysis.Reporting;
using NPlugin.Core.ClashAnalysis;
using NPlugin.Core.Coordination;
using Xunit;

namespace NPlugin.Core.Tests;

public class ClashAnalysisWorkbookTests
{
    [Fact]
    public void Workbook_ContainsActiveAuthorizedCandidatesAndOpeningRegistries()
    {
        var root = Path.Combine(Path.GetTempPath(), "NPluginWorkbook_" + Guid.NewGuid().ToString("N"));
        try
        {
            var active = Result("C1");
            active.Record.ElementA.Identity.DisplayName = "Duct A";
            active.Record.PointMillimeters = new ClashPointMillimeters { X = 100, Y = 200, Z = 3000 };
            active.Assessment.Classification = ClashClassification.ActionableReal;
            active.Assessment.Severity = ClashSeverity.Critical;
            active.Candidates.Add(new SolutionCandidate
            {
                CandidateId = "MOVE-1",
                Kind = ClashDisposition.Move,
                Translation = new ClashVectorMillimeters { X = 100 },
                GeometryValidation = ProposalValidation.Approximate,
            });
            active.Candidates.Add(new SolutionCandidate
            {
                CandidateId = "OPEN-1",
                Kind = ClashDisposition.OpeningRequest,
                GeometryValidation = ProposalValidation.NeedsData,
                OpeningRequest = new OpeningRequestDetails
                {
                    RequestId = "OR-1",
                    HostStableKey = "host-1",
                    Point = new ClashPointMillimeters { X = 100, Y = 200, Z = 3000 },
                    WidthMillimeters = 150,
                    HeightMillimeters = 200,
                    ResponsibleDiscipline = "КР",
                    Status = "Requested",
                },
            });
            var authorized = Result("C2");
            authorized.Assessment.Classification = ClashClassification.SuspectedFalsePositive;
            authorized.Review.State = ReviewState.Confirmed;
            authorized.Review.Resolution = ResolutionState.AuthorizedException;
            authorized.Review.SynchronizationState = "Synchronized";
            authorized.Review.ReasonCode = "DUPLICATE_LINK_PRESENTATION";
            authorized.NativeStatusAfter = NativeClashStatus.Approved;
            var snapshot = new ClashAnalysisSnapshot
            {
                Manifest = new ClashAnalysisRunManifest
                {
                    ProjectId = "P1",
                    SourceRunId = "R1",
                    AnalysisRunId = "A1",
                    ResultCount = 2,
                },
                Results = new List<AnalyticalResult> { active, authorized },
            };

            var path = ClashAnalysisWorkbookWriter.Write(snapshot, root);
            ClashAnalysisWorkbookWriter.Write(snapshot, root);
            using (var workbook = new XLWorkbook(path))
            {
                Assert.Equal(8, workbook.Worksheets.Count);
                Assert.Equal("C1", workbook.Worksheet("Активные").Cell(2, 1).GetString());
                Assert.Equal("C2", workbook.Worksheet("Согласованные").Cell(2, 1).GetString());
                Assert.Equal("DUPLICATE_LINK_PRESENTATION", workbook.Worksheet("Согласованные").Cell(2, 26).GetString());
                Assert.Equal("MOVE-1", workbook.Worksheet("Кандидаты").Cell(2, 2).GetString());
                Assert.Equal("OPEN-1", workbook.Worksheet("Кандидаты").Cell(3, 2).GetString());
                Assert.Equal("OR-1", workbook.Worksheet("Отверстия").Cell(2, 3).GetString());
                Assert.Equal("Requested", workbook.Worksheet("Отверстия").Cell(2, 10).GetString());
                Assert.Equal(2, workbook.Worksheet("Сводка").Cell(11, 2).GetValue<int>());
            }
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void Workbook_EmptySnapshot_WritesAllHeadersWithoutRows()
    {
        var root = Path.Combine(Path.GetTempPath(), "NPluginWorkbook_" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = ClashAnalysisWorkbookWriter.Write(new ClashAnalysisSnapshot(), root);
            using (var workbook = new XLWorkbook(path))
            {
                Assert.Equal(8, workbook.Worksheets.Count);
                Assert.Equal("ResultId", workbook.Worksheet("Активные").Cell(1, 1).GetString());
                Assert.False(workbook.Worksheet("Активные").Row(2).CellsUsed().Any());
            }
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private static AnalyticalResult Result(string id) => new AnalyticalResult
    {
        ResultId = id,
        Record = new ClashRecord
        {
            Source = new ClashResultRecord { ResultId = id, ProjectId = "P1", RunId = "R1" },
            ElementA = new ClashElementAnalysis { Identity = new ClashElementIdentity { UniqueId = id + "-A" } },
            ElementB = new ClashElementAnalysis { Identity = new ClashElementIdentity { UniqueId = id + "-B" } },
        },
    };
}
