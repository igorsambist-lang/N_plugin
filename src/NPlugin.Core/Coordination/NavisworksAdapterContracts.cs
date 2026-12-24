using System;
using System.Collections.Generic;

namespace NPlugin.Core.Coordination;

public sealed class NavisworksAdapterRequest
{
    public List<string> ModelSections { get; set; } = new List<string>();
    public ClashGroupingOptions Grouping { get; set; }
    public Dictionary<string, string> SharedParameterNames { get; set; } = new Dictionary<string, string>();
    public Dictionary<string, string> ParameterPropertyMap { get; set; } = new Dictionary<string, string>();
    public int SchemaVersion { get; set; } = 1;
    public string RunId { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string SourceRevision { get; set; } = "";
    public string Operation { get; set; } = "IntegrationProbe";
    public bool ContinueExistingNwf { get; set; }
    public bool SaveReportViewpoints { get; set; }
    public bool SaveReportImages { get; set; }
    public string ReportImageDirectory { get; set; } = "";
    public string OutputDirectory { get; set; } = "";
    public string WorkingNwfPath { get; set; } = "";
    public string PublishedNwdPath { get; set; } = "";
    public string ExchangeXmlPath { get; set; } = "";
    public string AnalysisJsonPath { get; set; } = "";
    public List<string> NwcFiles { get; set; } = new List<string>();
    public List<string> ModelIds { get; set; } = new List<string>();
    public List<string> ModelRepresentationIds { get; set; } = new List<string>();
    public List<NavisworksAdapterTest> Tests { get; set; } = new List<NavisworksAdapterTest>();
    public List<ClashGroupRecord> ExistingGroups { get; set; } = new List<ClashGroupRecord>();
    public List<NavisworksResponseUpdate> Responses { get; set; } = new List<NavisworksResponseUpdate>();
    public int UpdatedModelIndex { get; set; } = -1;
    public string UpdatedModelReplacementPath { get; set; } = "";
    public string ExpectedNwfSha256 { get; set; } = "";
    public bool RequireAllUpdates { get; set; }
    public int GeometryTriangleLimitPerElement { get; set; } = 250000;
    public int GeometryTriangleLimitTotal { get; set; } = 1000000;
    public string PreviewImagePath { get; set; } = "";
    public string PreviewBaselineImagePath { get; set; } = "";
    public string PreviewSourcePath { get; set; } = "";
}

public sealed class NavisworksAdapterTest
{
    public List<ExclusionRule> Exclusions { get; set; } = new List<ExclusionRule>();
    public string TestId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Type { get; set; } = "Hard";
    public double ToleranceMeters { get; set; }
    public int SelectionAModelIndex { get; set; }
    public int SelectionBModelIndex { get; set; } = 1;
    public List<int> SelectionAModelIndices { get; set; } = new List<int>();
    public List<int> SelectionBModelIndices { get; set; } = new List<int>();
    public bool SelfIntersect { get; set; }
    public bool MergeComposites { get; set; }
    public bool Frozen { get; set; }
    public string SelectionAStableCategoryId { get; set; } = "";
    public string SelectionBStableCategoryId { get; set; } = "";
    public string SelectionAParameterPropertyId { get; set; } = "";
    public string SelectionBParameterPropertyId { get; set; } = "";
    public string SelectionAParameterValue { get; set; } = "";
    public string SelectionBParameterValue { get; set; } = "";
}

public sealed class NavisworksResponseUpdate
{
    public string ResponseId { get; set; } = "";
    public string TestId { get; set; } = "";
    public string ResultGuid { get; set; } = "";
    public string Status { get; set; } = "";
    public string ExpectedStatus { get; set; } = "";
    public string Comment { get; set; } = "";
    public string Author { get; set; } = "";
}

public sealed class NavisworksResponseUpdateResult
{
    public string ResponseId { get; set; } = "";
    public string State { get; set; } = "";
    public string Message { get; set; } = "";
}

public sealed class NavisworksAdapterResponse
{
    public int SchemaVersion { get; set; } = 1;
    public string RunId { get; set; } = "";
    public bool Succeeded { get; set; }
    public bool Canceled { get; set; }
    public string Error { get; set; } = "";
    public string NavisworksBuild { get; set; } = "";
    public string Runtime { get; set; } = "";
    public string WorkingNwfPath { get; set; } = "";
    public string PublishedNwdPath { get; set; } = "";
    public string ExchangeXmlPath { get; set; } = "";
    public string AnalysisJsonPath { get; set; } = "";
    public string GeometrySnapshotId { get; set; } = "";
    public bool ReopenVerified { get; set; }
    public bool UpdateVerified { get; set; }
    public bool NativeXmlExported { get; set; }
    public int PublishedModelCount { get; set; }
    public int PublishedClashTestCount { get; set; }
    public int SavedReportViewpointCount { get; set; }
    public List<string> Warnings { get; set; } = new List<string>();
    public List<NavisworksResponseUpdateResult> ResponseUpdates { get; set; } = new List<NavisworksResponseUpdateResult>();
    public List<NavisworksAdapterTestResult> Tests { get; set; } = new List<NavisworksAdapterTestResult>();
    public List<ClashResultRecord> Results { get; set; } = new List<ClashResultRecord>();
    public List<ClashGroupRecord> Groups { get; set; } = new List<ClashGroupRecord>();
}

public sealed class NavisworksAdapterTestResult
{
    public string TestId { get; set; } = "";
    public string Guid { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Type { get; set; } = "";
    public double ToleranceMeters { get; set; }
    public int ResultCount { get; set; }
    public int GroupCount { get; set; }
    public string FirstResultGuid { get; set; } = "";
    public string FirstResultStatus { get; set; } = "";
    public int CommentCount { get; set; }
    public List<string> CheckedElementKeys { get; set; } = new List<string>();
    public string PersistedSelectionSetGuid { get; set; } = "";
    public List<int> BoundModelIndicesA { get; set; } = new List<int>();
    public List<int> BoundModelIndicesB { get; set; } = new List<int>();
    public int SelectionCountA { get; set; }
    public int SelectionCountB { get; set; }
}
