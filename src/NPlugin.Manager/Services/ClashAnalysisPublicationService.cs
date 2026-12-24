using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NPlugin.Core;
using NPlugin.Core.ClashAnalysis;
using NPlugin.Core.Coordination;
using NPlugin.ClashAnalysis.Reporting;

namespace NPlugin.Manager.Services;

public sealed class ClashAnalysisPublicationService
{
    private readonly ClashAnalysisRunService _runs;
    private readonly NavisworksDetector _detector;
    private readonly NavisworksProcessAdapter _adapter;

    public ClashAnalysisPublicationService(ClashAnalysisRunService runs = null, NavisworksDetector detector = null, NavisworksProcessAdapter adapter = null)
    {
        _runs = runs ?? new ClashAnalysisRunService();
        _detector = detector ?? new NavisworksDetector();
        _adapter = adapter ?? new NavisworksProcessAdapter();
    }

    public PublicationPreview Preview(CoordinationTask task, string sourceRunId, string analysisRunId, IList<string> resultIds)
    {
        var snapshot = _runs.Load(task, sourceRunId, analysisRunId);
        var source = _runs.CurrentCompleteSource(task, sourceRunId);
        var working = _runs.WorkingNwf(task, source);
        return ClashPublicationPlanner.CreatePreview(snapshot, resultIds, working, ClashAnalysisHash.File(working));
    }

    public async Task<PublicationResult> PublishAsync(CoordinationTask task, PublicationPreview expected, CancellationToken cancellationToken)
    {
        if (expected == null) throw new ArgumentNullException(nameof(expected));
        if (expected.Items.Count == 0) return new PublicationResult { State = "Synchronized" };
        var current = Preview(task, expected.SourceRunId, expected.AnalysisRunId, expected.Items.Select(item => item.ResultId).ToList());
        if (current.WorkingNwfSha256 != expected.WorkingNwfSha256 || current.SourceSnapshotSha256 != expected.SourceSnapshotSha256 ||
            Json.SerializeCompact(current.Items) != Json.SerializeCompact(expected.Items))
            throw new InvalidDataException("Предпросмотр устарел: решения, статусы или NWF изменились. Сформируйте предпросмотр повторно.");
        if (current.Items.Count == 0) return new PublicationResult { State = "Synchronized" };

        var installation = _detector.DetectManage().FirstOrDefault(item => item.Version == task.NavisworksVersion);
        if (installation == null) throw new InvalidOperationException("Нужная версия Navisworks Manage недоступна: " + task.NavisworksVersion);
        var store = _runs.Store(task, expected.SourceRunId);
        var directory = Path.Combine(store.RunDirectory(expected.ProjectId, expected.SourceRunId, expected.AnalysisRunId),
            "status-sync", "S" + DateTime.UtcNow.ToString("yyyyMMddHHmmss") + Guid.NewGuid().ToString("N").Substring(0, 6));
        Directory.CreateDirectory(directory);
        var request = new NavisworksAdapterRequest
        {
            RunId = Path.GetFileName(directory),
            ProjectId = expected.ProjectId,
            Operation = "ApplyResponses",
            OutputDirectory = directory,
            WorkingNwfPath = current.WorkingNwfPath,
            ExpectedNwfSha256 = current.WorkingNwfSha256,
            RequireAllUpdates = true,
            ExchangeXmlPath = Path.Combine(directory, "Clashes.xml"),
            Responses = current.Items.Select(item => new NavisworksResponseUpdate
            {
                ResponseId = item.ResponseId,
                TestId = item.TestId,
                ResultGuid = item.ResultGuid,
                Status = item.StatusAfter.ToString(),
                ExpectedStatus = item.StatusBefore.ToString(),
                Comment = item.Comment,
                Author = item.Author,
            }).ToList(),
        };
        using (var lease = await HeavyWorkGate.AcquireAsync(cancellationToken))
        {
            NavisworksAdapterResponse response;
            try
            {
                response = await _adapter.ExecuteAsync(request, installation, cancellationToken);
            }
            catch (Exception)
            {
                Record(store, current, null, current.WorkingNwfSha256, request.RunId, Environment.UserName);
                throw;
            }
            var after = File.Exists(current.WorkingNwfPath) ? ClashAnalysisHash.File(current.WorkingNwfPath) : "";
            var result = Record(store, current, response, after, request.RunId, Environment.UserName);
            var snapshot = store.Load(expected.ProjectId, expected.SourceRunId, expected.AnalysisRunId);
            var reportDirectory = Path.Combine(store.RunDirectory(expected.ProjectId, expected.SourceRunId, expected.AnalysisRunId), "report");
            ClashAnalysisReportWriter.Write(snapshot, reportDirectory);
            ClashAnalysisWorkbookWriter.Write(snapshot, reportDirectory);
            ClashAnalysisBcfWriter.Write(snapshot, reportDirectory);
            return result;
        }
    }

    private static PublicationResult Record(ClashAnalysisStore store, PublicationPreview preview, NavisworksAdapterResponse response,
        string nwfHashAfter, string actionId, string author)
    {
        var updates = preview.Items.Select(item =>
        {
            var update = response?.ResponseUpdates.FirstOrDefault(candidate => candidate.ResponseId == item.ResponseId);
            return new StatusSynchronizationRecord
            {
                ResultId = item.ResultId,
                ResponseId = item.ResponseId,
                State = update?.State ?? "PendingSync",
                Message = update?.Message ?? "Адаптер не подтвердил запись; смотрите журнал публикации.",
                StatusBefore = item.StatusBefore,
                StatusAfter = update?.State == "Synchronized" ? NativeClashStatus.Approved : item.StatusBefore,
                NwfSha256Before = preview.WorkingNwfSha256,
                NwfSha256After = nwfHashAfter,
            };
        }).ToList();
        store.RecordSynchronization(preview.ProjectId, preview.SourceRunId, preview.AnalysisRunId, updates,
            preview.ExpectedRevisions, actionId, author);
        return new PublicationResult
        {
            State = updates.All(item => item.State == "Synchronized") ? "Synchronized" : "PendingSync",
            Synchronized = updates.Count(item => item.State == "Synchronized"),
            Pending = updates.Count(item => item.State != "Synchronized"),
            Updates = updates,
        };
    }
}
