using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace NPlugin.Core.Coordination;

public sealed class ClashTestRunRecord
{
    public string TestId { get; set; } = "";
    public string State { get; set; } = "Planned";
    public bool CoverageConfirmed { get; set; }
    public string ConfigurationFingerprint { get; set; } = "";
}

public sealed class RunArtifact
{
    public string Kind { get; set; } = "";
    public string Path { get; set; } = "";
    public string Sha256 { get; set; } = "";
}

public sealed class ClashRunSnapshot
{
    public string ProjectId { get; set; } = "";
    public string RunId { get; set; } = "";
    public string TaskId { get; set; } = "";
    public DateTime StartedAtUtc { get; set; }
    public DateTime? FinishedAtUtc { get; set; }
    public bool IsComplete { get; set; }
    public string ConfigurationFingerprint { get; set; } = "";
    public int UniqueCheckedElements { get; set; }
    public int GroupCount { get; set; }
    public List<ClashTestRunRecord> Tests { get; set; } = new List<ClashTestRunRecord>();
    public List<ClashResultRecord> Results { get; set; } = new List<ClashResultRecord>();
    public List<ClashGroupRecord> Groups { get; set; } = new List<ClashGroupRecord>();
    public List<GroupingCriterion> GroupingCriteria { get; set; } = new List<GroupingCriterion>();
    public List<RunArtifact> Artifacts { get; set; } = new List<RunArtifact>();
}

public sealed class RunComparison
{
    public bool IsIncomplete { get; set; }
    public bool BaseChanged { get; set; }
    public string Evaluation => IsIncomplete ? "Проверка неполная" : "";
    public int Planned { get; set; }
    public int Executed { get; set; }
    public int Skipped { get; set; }
    public int RawResults { get; set; }
    public int Groups { get; set; }
    public int UniqueElementPairs { get; set; }
    public int New { get; set; }
    public int Persisted { get; set; }
    public int Resolved { get; set; }
    public int Reappeared { get; set; }
    public int Open { get; set; }
    public int Approved { get; set; }
    public int ResolvedStatus { get; set; }
    public int UnchangedTests { get; set; }
    public double OpenPer1000Elements { get; set; }
    public double PlanCoverage => Planned == 0 ? 0 : (double)Executed / Planned;
    public bool HasOpenCritical { get; set; }
}

public static class ClashRunComparer
{
    public static RunComparison Compare(ClashRunSnapshot current, ClashRunSnapshot baseline, IEnumerable<ClashRunSnapshot> olderRuns = null)
    {
        if (current == null) throw new ArgumentNullException(nameof(current));
        var result = new RunComparison
        {
            IsIncomplete = !current.IsComplete,
            BaseChanged = baseline != null && !string.Equals(current.ConfigurationFingerprint, baseline.ConfigurationFingerprint, StringComparison.Ordinal),
            Planned = current.Tests.Count,
            Executed = current.Tests.Count(test => test.State == "Executed"),
            Skipped = current.Tests.Count(test => test.State == "Skipped" || test.State == "Frozen"),
            RawResults = current.Results.Count,
            Groups = current.GroupCount,
            UniqueElementPairs = current.Results.Select(item => item.NormalizedPairKey()).Distinct(StringComparer.Ordinal).Count(),
            Open = current.Results.Count(item => NativeClashStatusInfo.IsOpen(item.Status)),
            Approved = current.Results.Count(item => item.Status == NativeClashStatus.Approved),
            ResolvedStatus = current.Results.Count(item => item.Status == NativeClashStatus.Resolved),
            HasOpenCritical = current.Results.Any(item => item.IsCritical && NativeClashStatusInfo.IsOpen(item.Status)),
            UnchangedTests = baseline == null ? 0 : current.Tests.Count(test => baseline.Tests.Any(previous => previous.TestId == test.TestId && previous.ConfigurationFingerprint == test.ConfigurationFingerprint)),
        };
        result.OpenPer1000Elements = current.UniqueCheckedElements == 0 ? 0 : 1000.0 * result.Open / current.UniqueCheckedElements;
        if (baseline == null) return result;

        var currentByIdentity = current.Results.GroupBy(Identity).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var baselineByIdentity = baseline.Results.GroupBy(Identity).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        result.Persisted = currentByIdentity.Keys.Count(identity => baselineByIdentity.ContainsKey(identity));
        var historyIdentities = new HashSet<string>((olderRuns ?? Enumerable.Empty<ClashRunSnapshot>()).SelectMany(run => run.Results).Select(Identity), StringComparer.Ordinal);
        foreach (var identity in currentByIdentity.Keys)
        {
            if (baselineByIdentity.ContainsKey(identity)) continue;
            if (historyIdentities.Contains(identity) || baseline.Results.Any(item => SameFallback(item, currentByIdentity[identity]))) result.Reappeared++;
            else result.New++;
        }

        if (!result.IsIncomplete)
        {
            var executedWithCoverage = new HashSet<string>(current.Tests.Where(test => test.State == "Executed" && test.CoverageConfirmed).Select(test => test.TestId), StringComparer.Ordinal);
            result.Resolved = baseline.Results.Count(previous => executedWithCoverage.Contains(previous.TestId) &&
                !current.Results.Any(item => Identity(item) == Identity(previous) || SameFallback(item, previous)));
        }
        return result;
    }

    private static string Identity(ClashResultRecord result)
    {
        if (!string.IsNullOrWhiteSpace(result.NativeGuid)) return "guid:" + result.NativeGuid;
        if (!string.IsNullOrWhiteSpace(result.ResultId)) return "result:" + result.ResultId;
        return "fallback:" + result.TestId + ":" + result.NormalizedPairKey() + ":" + PointKey(result.Point);
    }

    private static bool SameFallback(ClashResultRecord left, ClashResultRecord right)
    {
        return left.TestId == right.TestId && left.NormalizedPairKey() == right.NormalizedPairKey() && PointKey(left.Point) == PointKey(right.Point);
    }

    private static string PointKey(ClashPointMeters point)
    {
        if (point == null) return "";
        return point.X.ToString("0.#######") + ":" + point.Y.ToString("0.#######") + ":" + point.Z.ToString("0.#######");
    }
}

public sealed class AssessmentResult
{
    public string Text { get; set; } = "";
    public bool CriticalWarning { get; set; }
    public bool IsJoke { get; set; }
}

public static class CoordinationAssessment
{
    public static AssessmentResult Evaluate(int openCount, bool hasOpenCritical, bool hardStandupEnabled, bool profanityEnabled)
    {
        if (openCount < 0) throw new ArgumentOutOfRangeException(nameof(openCount));
        var result = new AssessmentResult { CriticalWarning = hasOpenCritical, IsJoke = hardStandupEnabled };
        if (!hardStandupEnabled)
        {
            result.Text = "Открытых результатов: " + openCount + ".";
            return result;
        }
        if (openCount == 0) result.Text = "Ноль коллизий. Я так последний раз радовался, когда забыл подгрузить конструктив.";
        else if (openCount <= 10)
            result.Text = openCount == 1
                ? "Одна коллизия. Два отдела. Сорок писем. Если распечатать переписку, можно подпереть эту чёртову балку."
                : "Из-за одной балки уже третий созвон. Остальные коллизии пока в зале ожидания.";
        else if (openCount <= 30) result.Text = "На планёрке все сказали “у нас чисто”. По отдельности вы, сука, великолепны.";
        else if (openCount <= 60) result.Text = "Вентиляция прошла сквозь несущую стену. Без отверстия. Вот что значит пробивной коллектив.";
        else if (openCount <= 100) result.Text = "ГИП попросил убрать красное к пятнице. В срок укладывается только типография — у них чёрно-белый принтер.";
        else if (openCount <= 500) result.Text = "В смету пора добавить отдельную статью расходов — перевод фразы “по месту решим” на язык денег.";
        else result.Text = "Заказчик хотел зайти в цифровой двойник и посмотреть, как будет жить. Пока он может посмотреть, как его наебали.";
        if (!profanityEnabled) result.Text = result.Text.Replace("сука", "чёрт возьми").Replace("наебали", "развели");
        return result;
    }
}

public sealed class HistoryWriteResult
{
    public string ManifestPath { get; set; } = "";
    public bool PendingSynchronization { get; set; }
}

public sealed class RunHistoryStore
{
    private readonly string _historyRoot;
    private readonly string _localFallbackRoot;

    public RunHistoryStore(string reportsRoot, string localFallbackRoot = null)
    {
        _historyRoot = Path.Combine(reportsRoot ?? throw new ArgumentNullException(nameof(reportsRoot)), "_History");
        _localFallbackRoot = localFallbackRoot ?? Path.Combine(Paths.BaseDir, "history-sync-pending");
    }

    public HistoryWriteResult Write(ClashRunSnapshot snapshot, string configurationJson, IReadOnlyDictionary<string, string> files)
    {
        if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
        if (string.IsNullOrWhiteSpace(snapshot.ProjectId) || string.IsNullOrWhiteSpace(snapshot.RunId))
            throw new InvalidDataException("ProjectId и RunId обязательны для истории.");
        try
        {
            return WriteTo(_historyRoot, snapshot, configurationJson, files, false);
        }
        catch (IOException)
        {
            return WriteTo(_localFallbackRoot, snapshot, configurationJson, files, true);
        }
        catch (UnauthorizedAccessException)
        {
            return WriteTo(_localFallbackRoot, snapshot, configurationJson, files, true);
        }
    }

    public static List<ClashGroupRecord> RestoreGroupMetadata(IEnumerable<ClashRunSnapshot> history)
    {
        var runs = (history ?? Enumerable.Empty<ClashRunSnapshot>()).OrderByDescending(run => run.StartedAtUtc).ToList();
        var automatic = runs.SelectMany(run => run.Groups ?? new List<ClashGroupRecord>())
            .Where(group => !group.IsManualLocked).GroupBy(group => group.GroupId)
            .ToDictionary(group => group.Key, group => group.FirstOrDefault(item => !string.IsNullOrWhiteSpace(item.GroupKey)) ?? group.First(), StringComparer.Ordinal);
        return (runs.FirstOrDefault()?.Groups ?? new List<ClashGroupRecord>()).Select(group =>
        {
            var restored = new ClashGroupRecord
            {
                GroupId = group.GroupId,
                GroupKey = group.GroupKey,
                DisplayName = group.DisplayName,
                TestId = group.TestId,
                IsManualLocked = group.IsManualLocked,
                ResultIds = group.ResultIds?.ToList() ?? new List<string>(),
            };
            if (automatic.TryGetValue(group.GroupId, out var automaticGroup))
            {
                restored.IsManualLocked = false;
                restored.GroupKey = automaticGroup.GroupKey;
            }
            return restored;
        }).ToList();
    }

    public List<ClashRunSnapshot> RebuildIndex(string projectId)
    {
        var projectRoot = Path.Combine(_historyRoot, projectId);
        if (!Directory.Exists(projectRoot)) return new List<ClashRunSnapshot>();
        var result = new List<ClashRunSnapshot>();
        foreach (var manifest in Directory.GetFiles(projectRoot, "manifest.json", SearchOption.AllDirectories))
        {
            var runDirectory = Path.GetDirectoryName(manifest);
            if (!string.Equals(Path.GetDirectoryName(runDirectory), projectRoot, StringComparison.OrdinalIgnoreCase)) continue;
            var snapshot = Json.Deserialize<ClashRunSnapshot>(File.ReadAllText(manifest));
            if (snapshot != null) result.Add(snapshot);
        }
        return result.OrderBy(run => run.StartedAtUtc).ToList();
    }

    private static HistoryWriteResult WriteTo(string root, ClashRunSnapshot snapshot, string configurationJson,
        IReadOnlyDictionary<string, string> files, bool pending)
    {
        var projectRoot = Path.Combine(root, snapshot.ProjectId);
        Directory.CreateDirectory(projectRoot);
        var lockPath = Path.Combine(projectRoot, ".write-lock");
        using (AcquireLock(lockPath))
        {
            var finalDirectory = Path.Combine(projectRoot, snapshot.RunId);
            if (Directory.Exists(finalDirectory)) throw new IOException("Прогон уже зафиксирован: " + snapshot.RunId);
            var temporary = Path.Combine(projectRoot, ".nplugin-history-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temporary);
            try
            {
                File.WriteAllText(Path.Combine(temporary, "configuration.json"), configurationJson ?? "{}");
                File.WriteAllText(Path.Combine(temporary, "results.json"), Json.Serialize(snapshot.Results));
                File.WriteAllText(Path.Combine(temporary, "groups.json"), Json.Serialize(snapshot.Groups ?? new List<ClashGroupRecord>()));
                File.WriteAllText(Path.Combine(temporary, "events.json"), Json.Serialize(snapshot.Tests));
                foreach (var file in files ?? new Dictionary<string, string>())
                {
                    var target = Path.Combine(temporary, file.Key);
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    File.WriteAllText(target, file.Value ?? "");
                }
                snapshot.Artifacts = snapshot.Artifacts.Select(artifact => new RunArtifact
                {
                    Kind = artifact.Kind,
                    Path = artifact.Path,
                    Sha256 = File.Exists(artifact.Path) ? HashFile(artifact.Path) : artifact.Sha256,
                }).ToList();
                var manifestPath = Path.Combine(temporary, "manifest.json");
                File.WriteAllText(manifestPath, Json.Serialize(snapshot));
                Directory.Move(temporary, finalDirectory);
                return new HistoryWriteResult { ManifestPath = Path.Combine(finalDirectory, "manifest.json"), PendingSynchronization = pending };
            }
            finally
            {
                if (Directory.Exists(temporary)) Directory.Delete(temporary, true);
            }
        }
    }

    private static IDisposable AcquireLock(string path)
    {
        const int attempts = 120;
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            try
            {
                var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                var writer = new StreamWriter(stream);
                writer.Write(Environment.MachineName + ":" + System.Diagnostics.Process.GetCurrentProcess().Id + ":" + DateTime.UtcNow.ToString("O"));
                writer.Flush();
                return new LockFile(stream, path);
            }
            catch (IOException)
            {
                if (File.Exists(path) && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > TimeSpan.FromHours(1))
                {
                    File.Move(path, path + ".stale." + Guid.NewGuid().ToString("N"));
                    continue;
                }
                System.Threading.Thread.Sleep(500);
            }
        }
        throw new IOException("История занята записью с другого процесса или ПК.");
    }

    private static string HashFile(string path)
    {
        using (var sha = SHA256.Create())
        using (var stream = File.OpenRead(path))
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
    }

    private sealed class LockFile : IDisposable
    {
        private FileStream _stream;
        private readonly string _path;
        public LockFile(FileStream stream, string path) { _stream = stream; _path = path; }
        public void Dispose()
        {
            if (_stream == null) return;
            _stream.Dispose();
            _stream = null;
            if (File.Exists(_path)) File.Delete(_path);
        }
    }
}
