using System.Collections.Generic;

namespace NPlugin.Core.ClashAnalysis;

public sealed class GroupCandidateSelection
{
    public string ResultId { get; set; } = "";
    public string CandidateId { get; set; } = "";
    public string TargetKey { get; set; } = "";
}

public sealed class GroupCompatibilityPlan
{
    public string PlanId { get; set; } = "";
    public string GroupId { get; set; } = "";
    public string State { get; set; } = "NotEvaluated";
    public string SourceSnapshotSha256 { get; set; } = "";
    public List<GroupCandidateSelection> Selections { get; set; } = new List<GroupCandidateSelection>();
    public int CombinationsEvaluated { get; set; }
    public bool SearchExhausted { get; set; }
    public bool TimedOut { get; set; }
    public List<string> Warnings { get; set; } = new List<string>();
    public List<string> Conflicts { get; set; } = new List<string>();
}
