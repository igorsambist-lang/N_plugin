using System.Collections.Generic;

namespace NPlugin.Core.Clash;

public sealed class ClashExchangeMetadata
{
    public int SchemaVersion { get; set; } = 1;
    public string ProjectId { get; set; } = "";
    public string RunId { get; set; } = "";
    public string SourceRevision { get; set; } = "";
    public List<ClashExchangeTestMetadata> Tests { get; set; } = new List<ClashExchangeTestMetadata>();
}

public sealed class ClashExchangeTestMetadata
{
    public string TestId { get; set; } = "";
    public string Name { get; set; } = "";
    public string NativeGuid { get; set; } = "";
    public string Kind { get; set; } = "Hard";
    public List<ClashExchangeResultMetadata> Results { get; set; } = new List<ClashExchangeResultMetadata>();
}

public sealed class ClashExchangeResultMetadata
{
    public string ResultId { get; set; } = "";
    public string NativeGuid { get; set; } = "";
    public List<ClashExchangeObjectMetadata> Objects { get; set; } = new List<ClashExchangeObjectMetadata>();
}

public sealed class ClashExchangeObjectMetadata
{
    public string ModelId { get; set; } = "";
    public string LinkInstanceId { get; set; } = "";
    public List<string> LinkInstancePath { get; set; } = new List<string>();
    public string UniqueId { get; set; } = "";
    public long? ElementId { get; set; }
    public string StableItemGuid { get; set; } = "";
    public string InstancePath { get; set; } = "";
}
