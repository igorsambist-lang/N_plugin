using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace NPlugin.Core.Coordination;

public sealed class CoordinationDecisionStore
{
    private readonly string _path;
    public static CoordinationDecisionStore Default { get; } = new CoordinationDecisionStore(Path.Combine(Paths.BaseDir, "coordination-decisions.json"));
    public CoordinationDecisionStore(string path) { _path = path; }

    public List<CoordinationDecision> Load()
    {
        if (!File.Exists(_path)) return new List<CoordinationDecision>();
        return Json.Deserialize<List<CoordinationDecision>>(File.ReadAllText(_path)) ?? new List<CoordinationDecision>();
    }

    public void SaveAll(IEnumerable<CoordinationDecision> decisions)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path));
        var temporary = _path + ".tmp";
        File.WriteAllText(temporary, Json.Serialize(decisions.ToList()));
        if (File.Exists(_path)) File.Replace(temporary, _path, null);
        else File.Move(temporary, _path);
    }

    public void Add(IEnumerable<CoordinationDecision> decisions)
    {
        var all = Load();
        var ids = new HashSet<string>(all.Select(decision => decision.ResponseId), StringComparer.Ordinal);
        all.AddRange(decisions.Where(decision => ids.Add(decision.ResponseId)));
        SaveAll(all);
    }

    public void Update(CoordinationDecision decision)
    {
        var all = Load();
        var index = all.FindIndex(item => item.DecisionId == decision.DecisionId);
        if (index < 0) all.Add(decision); else all[index] = decision;
        SaveAll(all);
    }
}
