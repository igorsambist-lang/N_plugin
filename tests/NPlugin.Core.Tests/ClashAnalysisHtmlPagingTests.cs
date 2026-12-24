using System;
using System.Collections.Generic;
using System.IO;
using NPlugin.Core.ClashAnalysis;
using NPlugin.Core.Coordination;
using Xunit;

namespace NPlugin.Core.Tests;

public class ClashAnalysisHtmlPagingTests
{
    [Fact]
    public void HtmlReport_PagesEveryThousandResultsAndKeepsSummaryNavigation()
    {
        var root = Path.Combine(Path.GetTempPath(), "NPluginHtml_" + Guid.NewGuid().ToString("N"));
        try
        {
            var snapshot = new ClashAnalysisSnapshot
            {
                Manifest = new ClashAnalysisRunManifest { ProjectId = "P1", SourceRunId = "R1", AnalysisRunId = "A1", ResultCount = 1001 },
            };
            for (var index = 0; index < 1001; index++)
            {
                var id = "C" + index.ToString("D6");
                snapshot.Results.Add(new AnalyticalResult
                {
                    ResultId = id,
                    Record = new ClashRecord
                    {
                        Source = new ClashResultRecord { ResultId = id },
                        ElementA = new ClashElementAnalysis { Identity = new ClashElementIdentity { DisplayName = "A" + id } },
                        ElementB = new ClashElementAnalysis { Identity = new ClashElementIdentity { DisplayName = "B" + id } },
                    },
                });
            }

            ClashAnalysisReportWriter.Write(snapshot, root);

            var summary = File.ReadAllText(Path.Combine(root, "report.html"));
            Assert.Contains("pages/active-001.html", summary);
            var first = File.ReadAllText(Path.Combine(root, "pages", "active-001.html"));
            var second = File.ReadAllText(Path.Combine(root, "pages", "active-002.html"));
            Assert.Contains("active-002.html", first);
            Assert.Contains("C000000", first);
            Assert.DoesNotContain("C001000", first);
            Assert.Contains("C001000", second);
            Assert.Contains("Следующая", first);
            Assert.Contains("../report.html", second);
            Assert.True(File.Exists(Path.Combine(root, "pages", "groups-001.html")));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
