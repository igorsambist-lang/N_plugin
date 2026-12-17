using System;
using System.IO;
using NPlugin.Core.Exporting;
using Xunit;

namespace NPlugin.Core.Tests;

public class ExportContractsTests
{
    [Fact]
    public void ComputeStatus_УчитываетУспехЧастичныйУспехОшибкуИОтмену()
    {
        Assert.Equal(ExportRunStatus.Canceled, new ExportRunResult().ComputeStatus());

        var allOk = new ExportRunResult();
        allOk.Items.Add(new ExportItemResult { Outcome = ExportItemOutcome.Succeeded });
        Assert.Equal(ExportRunStatus.Succeeded, allOk.ComputeStatus());

        var partial = new ExportRunResult();
        partial.Items.Add(new ExportItemResult { Outcome = ExportItemOutcome.Succeeded });
        partial.Items.Add(new ExportItemResult { Outcome = ExportItemOutcome.Failed, ErrorCode = ExportErrorCode.FileNotFound });
        Assert.Equal(ExportRunStatus.PartiallySucceeded, partial.ComputeStatus());

        var failed = new ExportRunResult();
        failed.Items.Add(new ExportItemResult { Outcome = ExportItemOutcome.Failed, ErrorCode = ExportErrorCode.OutputPathUnavailable });
        Assert.Equal(ExportRunStatus.Failed, failed.ComputeStatus());

        var canceled = new ExportRunResult();
        canceled.Items.Add(new ExportItemResult { Outcome = ExportItemOutcome.Canceled });
        Assert.Equal(ExportRunStatus.Canceled, canceled.ComputeStatus());

        var canceledBeforeStart = new ExportRunResult();
        canceledBeforeStart.Items.Add(new ExportItemResult { Outcome = ExportItemOutcome.Skipped, ErrorCode = ExportErrorCode.Canceled });
        canceledBeforeStart.Items.Add(new ExportItemResult { Outcome = ExportItemOutcome.Skipped, ErrorCode = ExportErrorCode.Canceled });
        Assert.Equal(ExportRunStatus.Canceled, canceledBeforeStart.ComputeStatus());
    }

    [Fact]
    public void ToSanitized_УдаляетЛокальныеПутиИзРезультата()
    {
        var path = @"D:\Secret\Project\House.rvt";
        var result = new ExportRunResult { JobId = "job-1", TemplateId = "tpl-1", TemplateVersion = 2 };
        result.Items.Add(new ExportItemResult
        {
            ModelId = "abc123",
            ModelPath = path,
            Format = "NWC",
            Outcome = ExportItemOutcome.Failed,
            ErrorCode = ExportErrorCode.FileNotFound,
            ErrorMessage = "Файл не найден: " + path,
            OutputFiles = { @"D:\Secret\Out\House.nwc" },
        });

        var clean = result.ToSanitized();
        Assert.Equal("", clean.Items[0].ModelPath);
        Assert.DoesNotContain("Secret", clean.Items[0].ErrorMessage);
        Assert.Equal("House.nwc", clean.Items[0].OutputFiles[0]);
        Assert.Equal("job-1", clean.JobId);
    }

    [Fact]
    public void HashPath_НормализуетРегистрИСлеши()
    {
        var a = ModelIdentity.HashPath("C:/Models/Test.rvt");
        var b = ModelIdentity.HashPath("c:\\models\\test.rvt");
        Assert.Equal(16, a.Length);
        Assert.Equal(a, b);
    }

    [Fact]
    public void ErrorClassifier_СопоставляетТиповыеСбои()
    {
        Assert.Equal(ExportErrorCode.FileNotFound, ExportErrorClassifier.Classify(new FileNotFoundException()));
        Assert.Equal(ExportErrorCode.OutputPathUnavailable, ExportErrorClassifier.Classify(new UnauthorizedAccessException()));
        Assert.Equal(ExportErrorCode.Canceled, ExportErrorClassifier.Classify(new OperationCanceledException()));
        Assert.Equal(ExportErrorCode.InvalidFormat, ExportErrorClassifier.Classify(new InvalidDataException()));
        Assert.Equal(ExportErrorCode.ViewNotFound, ExportErrorClassifier.Classify(new InvalidOperationException("3D-вид не найден: Missing")));
        Assert.Equal(ExportErrorCode.ExportFailed, ExportErrorClassifier.Classify(new Exception("boom")));
    }
}
