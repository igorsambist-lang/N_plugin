using System.Linq;
using NPlugin.Core.ClashAnalysis;
using NPlugin.Core.Coordination;
using Xunit;

namespace NPlugin.Core.Tests;

public class ClashAnalysisRuleTests
{
    [Fact]
    public void StructureAndDuct_LocksStructureAndKeepsCriticalIndependentFromDisposition()
    {
        var record = Record(Element("beam", "Балки", "КР"), Element("duct", "Воздуховоды", "ОВ", width: 300));

        var result = new ClashRuleEngine().Classify(record, PriorityPolicyResolver.DefaultProfile());

        Assert.Equal(ClashClassification.ActionableReal, result.Classification);
        Assert.Equal(ClashSeverity.Critical, result.Severity);
        Assert.Equal(ClashDisposition.LocalReroute, result.Disposition);
        Assert.Equal(MobilityPolicy.HardLock, new PriorityPolicyResolver().Resolve(record.ElementA, PriorityPolicyResolver.DefaultPolicy()).Mobility);
        Assert.Null(result.CalibratedConfidence);
        Assert.Null(result.MlModelVersion);
        Assert.Contains(result.Warnings, warning => warning.Contains("не назначает координаты"));
    }

    [Fact]
    public void TwoProtectedElements_RequireDesignReview()
    {
        var result = new ClashRuleEngine().Classify(Record(Element("beam", "Балки", "КР"), Element("column", "Колонны", "КЖ")), PriorityPolicyResolver.DefaultProfile());

        Assert.Equal(ClashDisposition.DesignReview, result.Disposition);
        Assert.Equal(ClashClassification.ActionableReal, result.Classification);
        Assert.Contains(result.Warnings, warning => warning.Contains("Обе стороны неподвижны"));
    }

    [Fact]
    public void GravityPipe_RemainsLockedEvenWhenOtherDuctIsLarger()
    {
        var gravity = Element("sewer", "Трубы", "ВК", diameter: 110);
        gravity.IsGravityFlow = true;
        gravity.System = "Бытовая канализация";
        var duct = Element("large-duct", "Воздуховоды", "ОВ", width: 1000);
        var record = Record(duct, gravity);

        var result = new ClashRuleEngine().Classify(record, PriorityPolicyResolver.DefaultProfile());

        Assert.Equal(ClashDisposition.LocalReroute, result.Disposition);
        Assert.Equal(MobilityPolicy.HardLock, new PriorityPolicyResolver().Resolve(gravity, PriorityPolicyResolver.DefaultPolicy()).Mobility);
        Assert.Contains(result.Evidence, item => item.RuleId == "movable-side" && item.Message.Contains("large-duct"));
    }

    [Fact]
    public void PressurePipe_IsNotClassifiedAsGravityBySectionName()
    {
        var pressure = Element("pressure", "Трубы", "ВК", diameter: 50);
        pressure.System = "Холодное водоснабжение";
        pressure.IsGravityFlow = false;
        var other = Element("duct", "Воздуховоды", "ОВ", width: 200);

        var priority = new PriorityPolicyResolver().Resolve(pressure, PriorityPolicyResolver.DefaultPolicy());

        Assert.Equal(MobilityPolicy.Conditional, priority.Mobility);
        Assert.NotEqual(0, priority.Rank);
    }

    [Fact]
    public void UnknownSystem_IsNeedsReviewAndCannotBeMoved()
    {
        var unknown = Element("unknown", "", "");
        var result = new ClashRuleEngine().Classify(Record(unknown, Element("duct", "Воздуховоды", "ОВ")), PriorityPolicyResolver.DefaultProfile());

        Assert.Equal(ClashClassification.NeedsReview, result.Classification);
        Assert.Equal(ClashDisposition.InsufficientData, result.Disposition);
    }

    [Fact]
    public void PinnedAndUnconfirmedGravity_DoNotBecomeMovableThroughSizeRules()
    {
        var pinned = Element("pinned", "Воздуховоды", "ОВ", width: 300);
        pinned.IsPinned = true;
        var unconfirmedGravity = Element("sewer", "Трубы", "ВК", diameter: 110);
        unconfirmedGravity.System = "Самотёчная канализация";
        unconfirmedGravity.IsGravityFlow = null;
        var resolver = new PriorityPolicyResolver();

        Assert.Equal(MobilityPolicy.NoAutoProposal, resolver.Resolve(pinned, PriorityPolicyResolver.DefaultPolicy()).Mobility);
        Assert.Equal(MobilityPolicy.NoAutoProposal, resolver.Resolve(unconfirmedGravity, PriorityPolicyResolver.DefaultPolicy()).Mobility);
        Assert.Equal(ClashClassification.NeedsReview, new ClashRuleEngine().Classify(Record(pinned, Element("duct", "Воздуховоды", "ОВ")), PriorityPolicyResolver.DefaultProfile()).Classification);
    }

    [Fact]
    public void UnknownButNamedCategory_DoesNotLetOtherSideReceiveAutomaticProposal()
    {
        var unknown = Element("custom", "Нестандартный объект", "СП");
        unknown.System = "Неизвестная система";

        var result = new ClashRuleEngine().Classify(Record(unknown, Element("duct", "Воздуховоды", "ОВ")), PriorityPolicyResolver.DefaultProfile());

        Assert.Equal(ClashClassification.NeedsReview, result.Classification);
        Assert.Equal(ClashDisposition.InsufficientData, result.Disposition);
    }

    [Fact]
    public void PlannedOpening_IsOpenRequestAndNotApproved()
    {
        var record = Record(Element("pipe", "Трубы", "ВК", diameter: 50), Element("wall", "Несущие стены", "КР"));
        record.Opening = new OpeningEvidence { IsExpected = true, Reference = "KR-OPEN-17", HostStableKey = record.ElementB.StableKey(), ResponsibleDiscipline = "КР" };

        var result = new ClashRuleEngine().Classify(record, PriorityPolicyResolver.DefaultProfile());

        Assert.Equal(ClashClassification.PlannedOpening, result.Classification);
        Assert.Equal(ClashDisposition.OpeningRequest, result.Disposition);
        Assert.Contains("КР", result.RequiredDisciplineChecks);
        Assert.DoesNotContain(result.Evidence, item => item.Message.Contains("Approved automatically"));
    }

    [Fact]
    public void ConservativeWithoutGeometry_IsNotDeclaredRealOrFalse()
    {
        var record = Record(Element("a", "Воздуховоды", "ОВ"), Element("b", "Трубы", "ВК"));
        record.Source.Kind = ClashKind.HardConservative;

        var result = new ClashRuleEngine().Classify(record, PriorityPolicyResolver.DefaultProfile());

        Assert.Equal(ClashClassification.NeedsReview, result.Classification);
        Assert.Equal(ClashDisposition.InsufficientData, result.Disposition);
    }

    [Fact]
    public void NativePathOnly_IsViewableButCannotReceiveReroute()
    {
        var pathOnly = Element("path-only", "Воздуховоды", "ОВ");
        pathOnly.Identity.UniqueId = "";
        pathOnly.Identity.InstancePath = "0.12.44";
        pathOnly.Identity.StableItemGuid = System.Guid.Empty.ToString();
        pathOnly.SourceQuality["identity"] = "NativePathOnly";

        var result = new ClashRuleEngine().Classify(Record(pathOnly, Element("beam", "Балки", "КР")), PriorityPolicyResolver.DefaultProfile());

        Assert.Equal(ClashClassification.ActionableReal, result.Classification);
        Assert.Equal(ClashDisposition.InsufficientData, result.Disposition);
        Assert.Contains(result.Warnings, warning => warning.Contains("index path"));
    }

    [Fact]
    public void EmptyModelAndIdentity_IsNeedsReview()
    {
        var incomplete = Element("incomplete", "Воздуховоды", "ОВ");
        incomplete.Identity.ModelId = "";
        incomplete.Identity.UniqueId = "";
        incomplete.Identity.InstancePath = "";
        incomplete.Identity.StableItemGuid = System.Guid.Empty.ToString();

        var result = new ClashRuleEngine().Classify(Record(incomplete, Element("beam", "Балки", "КР")), PriorityPolicyResolver.DefaultProfile());

        Assert.Equal(ClashClassification.NeedsReview, result.Classification);
        Assert.Equal(ClashDisposition.InsufficientData, result.Disposition);
    }

    private static ClashRecord Record(ClashElementAnalysis a, ClashElementAnalysis b)
    {
        return new ClashRecord
        {
            Source = new ClashResultRecord { ResultId = "R", TestId = "T", Kind = ClashKind.Hard, Status = NativeClashStatus.New },
            ElementA = a,
            ElementB = b,
        };
    }

    internal static ClashElementAnalysis Element(string id, string category, string discipline, double? width = null, double? diameter = null)
    {
        return new ClashElementAnalysis
        {
            Identity = new ClashElementIdentity { ModelId = discipline == "КР" || discipline == "КЖ" ? "S" : "M", UniqueId = id, DisplayName = id },
            Category = category,
            Discipline = discipline,
            SourceSection = discipline,
            System = discipline,
            Level = "L1",
            Zone = "Z1",
            OuterWidthMillimeters = width,
            OuterDiameterMillimeters = diameter,
        };
    }
}
