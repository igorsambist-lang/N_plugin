using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Serialization;

namespace NPlugin.Core.Coordination;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CoordinationTaskState
{
    Draft,
    Scheduled,
    Queued,
    Running,
    RequiresDecision,
    Cancelling,
    Canceled,
    PartiallyCompleted,
    Failed,
    Completed,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MatrixMode
{
    ModelOrSection,
    ModelCategory,
    ModelParameter,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ClashKind
{
    Hard,
    HardConservative,
    Clearance,
    Duplicates,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ClashPlanState
{
    Active,
    Frozen,
    Excluded,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum NativeClashStatus
{
    New,
    Active,
    Reviewed,
    Approved,
    Resolved,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum LengthUnit
{
    Millimeters,
    Meters,
}

public sealed class LinearTolerance
{
    public double Value { get; set; }
    public LengthUnit Unit { get; set; } = LengthUnit.Millimeters;

    public static LinearTolerance FromMillimeters(double value) => new LinearTolerance { Value = value, Unit = LengthUnit.Millimeters };
    public static LinearTolerance FromMeters(double value) => new LinearTolerance { Value = value, Unit = LengthUnit.Meters };

    public double ToMeters()
    {
        Validate(Value);
        return Unit == LengthUnit.Meters ? Value : Value / 1000.0;
    }

    public double ToMillimeters()
    {
        Validate(Value);
        return Unit == LengthUnit.Millimeters ? Value : Value * 1000.0;
    }

    public static LinearTolerance Parse(string text, LengthUnit unit)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new FormatException("Введите допуск.");
        var normalized = text.Trim().Replace(',', '.');
        if (!double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            throw new FormatException("Допуск должен быть числом.");
        Validate(value);
        return new LinearTolerance { Value = value, Unit = unit };
    }

    public LinearTolerance Clone() => new LinearTolerance { Value = Value, Unit = Unit };

    public override string ToString() => Value.ToString("0.########", CultureInfo.CurrentCulture) + (Unit == LengthUnit.Meters ? " м" : " мм");

    private static void Validate(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value) || value < 0)
            throw new ArgumentOutOfRangeException(nameof(value), "Допуск должен быть конечным неотрицательным числом.");
    }
}

public sealed class CoordinationModel
{
    public string ModelId { get; set; } = Guid.NewGuid().ToString("N");
    public string RepresentationId { get; set; } = "";
    public bool IsExpanded { get; set; }
    public string DisplayName { get; set; } = "";
    public string SectionCode { get; set; } = "";
    public string SourcePath { get; set; } = "";
    public string RevitVersion { get; set; } = "";
    public string ExportOutputName { get; set; } = "";
    public string ViewId { get; set; } = "";
    public string ViewName { get; set; } = "";
    public string NwcPath { get; set; } = "";
    public string IfcPath { get; set; } = "";
    public string RvtPath { get; set; } = "";
    public string RvtSha256 { get; set; } = "";
    public bool Selected { get; set; } = true;
    public string SourceRevision { get; set; } = "";
    public string NwcSha256 { get; set; } = "";
    public string ExporterVersion { get; set; } = "";
    public DateTime? ExportedAtUtc { get; set; }
    public bool FreshnessUnknown { get; set; } = true;
    public int AnalyzedElementCount { get; set; }
    public Dictionary<string, string> ExportOverrides { get; set; } = new Dictionary<string, string>();
}

public sealed class ClashSide
{
    public string RowId { get; set; } = Guid.NewGuid().ToString("N");
    public string ModelId { get; set; } = "";
    public string RepresentationId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string SectionCode { get; set; } = "";
    public string StableCategoryId { get; set; } = "";
    public string LocalizedCategoryName { get; set; } = "";
    public string ParameterGuid { get; set; } = "";
    public string ParameterName { get; set; } = "";
    public string ParameterValue { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore]
    public string SelectionDescription => !string.IsNullOrWhiteSpace(ParameterGuid) ? ParameterName + " = " + ParameterValue :
        !string.IsNullOrWhiteSpace(LocalizedCategoryName) ? LocalizedCategoryName :
        IsSectionMerge ? "Все элементы раздела · моделей: " + (MergedModelIds?.Count ?? 0) : "Все элементы модели";
    public string ParameterValueState { get; set; } = "Normal";
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsExcludedFromMatrix { get; set; }
    public int Order { get; set; }
    public bool IsSectionMerge { get; set; }
    public List<string> MergedModelIds { get; set; } = new List<string>();
    public bool IncludeInternalPairs { get; set; } = true;

    public ClashSide Clone()
    {
        return new ClashSide
        {
            RowId = RowId,
            ModelId = ModelId,
            RepresentationId = RepresentationId,
            DisplayName = DisplayName,
            SectionCode = SectionCode,
            StableCategoryId = StableCategoryId,
            LocalizedCategoryName = LocalizedCategoryName,
            ParameterGuid = ParameterGuid,
            ParameterName = ParameterName,
            ParameterValue = ParameterValue,
            ParameterValueState = ParameterValueState,
            Order = Order,
            IsSectionMerge = IsSectionMerge,
            MergedModelIds = MergedModelIds.ToList(),
            IncludeInternalPairs = IncludeInternalPairs,
        };
    }

    public string ValueKey()
    {
        if (!string.IsNullOrEmpty(StableCategoryId)) return "category:" + StableCategoryId;
        if (!string.IsNullOrEmpty(ParameterGuid)) return "parameter:" + ParameterGuid + ":" + ParameterValueState + ":" + ParameterValue;
        return "model:" + ModelId;
    }
}

public sealed class MatrixRule
{
    public string RuleId { get; set; } = Guid.NewGuid().ToString("N");
    public ClashKind Kind { get; set; } = ClashKind.Hard;
    public LinearTolerance Tolerance { get; set; } = LinearTolerance.FromMillimeters(0.02);
    public bool IsEnabled { get; set; } = true;
    public bool UseDefaultHardTolerance { get; set; }
}

public sealed class MatrixCell
{
    public string LeftRowId { get; set; } = "";
    public string RightRowId { get; set; } = "";
    public List<MatrixRule> Rules { get; set; } = new List<MatrixRule>();
}

public sealed class ClashTestRevision
{
    public DateTime ChangedAtUtc { get; set; } = DateTime.UtcNow;
    public string Change { get; set; } = "";
    public double? OldToleranceMeters { get; set; }
    public double? NewToleranceMeters { get; set; }
    public string OldComposition { get; set; } = "";
    public string NewComposition { get; set; } = "";
}

public sealed class PlannedClashTest
{
    public string TestId { get; set; } = Guid.NewGuid().ToString("N");
    public bool IsExpanded { get; set; }
    public string RuleKey { get; set; } = "";
    public string RuleId { get; set; } = "";
    public string LeftRowId { get; set; } = "";
    public string RightRowId { get; set; } = "";
    public ClashSide SideA { get; set; }
    public ClashSide SideB { get; set; }
    public ClashKind Kind { get; set; }
    public LinearTolerance Tolerance { get; set; } = LinearTolerance.FromMillimeters(0.02);
    public string DisplayName { get; set; } = "";
    public string ManualName { get; set; } = "";
    public ClashPlanState State { get; set; } = ClashPlanState.Active;
    public bool IsManual { get; set; }
    public int ElementCountA { get; set; }
    public int ElementCountB { get; set; }
    public DateTime? FrozenAtUtc { get; set; }
    public DateTime? PreviousResultsAtUtc { get; set; }
    public List<string> Warnings { get; set; } = new List<string>();
    public List<ClashTestRevision> History { get; set; } = new List<ClashTestRevision>();

    public string CompositionKey => LeftRowId + "|" + RightRowId + "|" + Kind;
}

public sealed class TestNameSettings
{
    public string Prefix { get; set; } = "";
    public string SidePrefix { get; set; } = "";
    public string InnerSeparator { get; set; } = "_";
    public string SideSeparator { get; set; } = "_";
    public bool IncludeSectionCode { get; set; }
    public bool UseSectionNames { get; set; }
    public bool IncludeSequence { get; set; }
    public bool IncludeTypeSuffix { get; set; } = true;
    public string CustomSuffix { get; set; } = "";
}

public sealed class CoordinationSchedule
{
    public string Mode { get; set; } = "Now";
    public DateTime? StartAt { get; set; }
    public string TimeZoneId { get; set; } = "Russian Standard Time";
    public List<DayOfWeek> DaysOfWeek { get; set; } = new List<DayOfWeek>();
    public int IntervalDays { get; set; } = 1;
    public DateTime? EndAt { get; set; }
    public string MissedStartPolicy { get; set; } = "Skip";
    public DateTime? LastRunAt { get; set; }
}

public sealed class CoordinationTask
{
    public int SchemaVersion { get; set; } = 1;
    public string TaskId { get; set; } = Guid.NewGuid().ToString("N");
    public string ProjectId { get; set; } = "";
    public string Name { get; set; } = "Поиск коллизий через Navisworks";
    public string ExportTemplateId { get; set; } = "";
    public int ExportTemplateVersion { get; set; } = 1;
    public int? ApprovedExportTemplateVersion { get; set; }
    public string NavisworksVersion { get; set; } = "";
    public CoordinationTaskState State { get; set; } = CoordinationTaskState.Draft;
    public int DraftStep { get; set; }
    public int ProgressPercent { get; set; }
    public string CurrentStage { get; set; } = "";
    public string CurrentModelOrTest { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? StartedAtUtc { get; set; }
    public DateTime? FinishedAtUtc { get; set; }
    public string ResultSummary { get; set; } = "";
    public string LastError { get; set; } = "";
    public string LastRunId { get; set; } = "";
    public MatrixMode MatrixMode { get; set; }
    public bool ToleranceChoiceConfirmed { get; set; }
    public LinearTolerance DefaultHardTolerance { get; set; } = LinearTolerance.FromMillimeters(0.02);
    public bool IncludeWholeModelDuplicates { get; set; }
    public bool AllowPartialRun { get; set; }
    public bool UseVerifiedNwcSet { get; set; }
    public int TestLimit { get; set; } = 500;
    public List<CoordinationModel> Models { get; set; } = new List<CoordinationModel>();
    public List<ClashSide> Rows { get; set; } = new List<ClashSide>();
    public HashSet<string> ExcludedMatrixRowIds { get; set; } = new HashSet<string>(StringComparer.Ordinal);
    public List<PlannedClashTest> SuppressedMatrixTests { get; set; } = new List<PlannedClashTest>();
    public string SharedParameterFileName { get; set; } = "";
    public List<SharedParameterDefinition> SharedParameters { get; set; } = new List<SharedParameterDefinition>();
    public string MatrixParameterGuid { get; set; } = "";
    public Dictionary<string, string> ParameterPropertyMap { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public List<MatrixCell> Cells { get; set; } = new List<MatrixCell>();
    public List<PlannedClashTest> Tests { get; set; } = new List<PlannedClashTest>();
    public HashSet<string> ExcludedRuleKeys { get; set; } = new HashSet<string>(StringComparer.Ordinal);
    public TestNameSettings NameSettings { get; set; } = new TestNameSettings();
    public bool MergeClashComposites { get; set; }
    public CoordinationSchedule Schedule { get; set; } = new CoordinationSchedule();
    public ClashGroupingOptions Grouping { get; set; } = new ClashGroupingOptions();
    public bool GroupingEnabled { get; set; }
    public bool RunAnalysisAfterSuccessfulRun { get; set; }
    public List<ExclusionRule> ExclusionRules { get; set; } = new List<ExclusionRule>();
    public string ReportsRoot { get; set; } = "";
    public string ReportFolderPattern { get; set; } = "";
    public string LastReportDirectory { get; set; } = "";
    public string LastPublishedReportDirectory { get; set; } = "";
    public ClashReportOptions Reports { get; set; } = new ClashReportOptions();
    public string WorkingNwfPath { get; set; } = "";
    public bool PublishNwd { get; set; } = true;
    public string NwdPath { get; set; } = "";
    public bool NwdPathIsCustom { get; set; }
    public List<string> InvalidatedSteps { get; set; } = new List<string>();
}

public sealed class ClashReportOptions
{
    public bool Xml { get; set; } = true;
    public bool Html { get; set; }
    public bool HtmlTable { get; set; }
    public bool Text { get; set; }
    public bool Viewpoints { get; set; }
    public bool Images { get; set; } = true;
    public bool SeparateByTest { get; set; }
}

public sealed class MatrixForecast
{
    public int Total { get; set; }
    public int Active { get; set; }
    public int Frozen { get; set; }
    public Dictionary<ClashKind, int> ByKind { get; set; } = new Dictionary<ClashKind, int>();
    public List<string> Warnings { get; set; } = new List<string>();
}

public static class ClashKindInfo
{
    public static string ApiName(ClashKind kind)
    {
        switch (kind)
        {
            case ClashKind.HardConservative: return "HardConservative";
            case ClashKind.Duplicates: return "Duplicate";
            default: return kind.ToString();
        }
    }

    public static string AutodeskDisplayName(ClashKind kind)
    {
        switch (kind)
        {
            case ClashKind.HardConservative: return "Hard (Conservative)";
            case ClashKind.Duplicates: return "Duplicates";
            default: return kind.ToString();
        }
    }

    public static string DefaultSuffix(ClashKind kind)
    {
        switch (kind)
        {
            case ClashKind.HardConservative: return "Conservative";
            case ClashKind.Clearance: return "Clearance";
            case ClashKind.Duplicates: return "Double";
            default: return "";
        }
    }
}

public static class NativeClashStatusInfo
{
    private static readonly NativeClashStatus[] Open = { NativeClashStatus.New, NativeClashStatus.Active, NativeClashStatus.Reviewed };

    public static bool IsOpen(NativeClashStatus status) => Open.Contains(status);

    public static NativeClashStatus Parse(string value)
    {
        var normalized = (value ?? "").Trim().Replace(" ", "").Replace("_", "").Replace("-", "");
        if (normalized.Equals("new", StringComparison.OrdinalIgnoreCase) || normalized == "Новая") return NativeClashStatus.New;
        if (normalized.Equals("active", StringComparison.OrdinalIgnoreCase) || normalized == "Активная") return NativeClashStatus.Active;
        if (normalized.Equals("reviewed", StringComparison.OrdinalIgnoreCase) || normalized == "Рассмотрено") return NativeClashStatus.Reviewed;
        if (normalized.Equals("approved", StringComparison.OrdinalIgnoreCase) || normalized == "Согласовано") return NativeClashStatus.Approved;
        if (normalized.Equals("resolved", StringComparison.OrdinalIgnoreCase) || normalized == "Устранено") return NativeClashStatus.Resolved;
        throw new InvalidOperationException("Неизвестный статус Clash Detective: " + value);
    }
}
