using System;
using System.Collections.Generic;
using System.Linq;

namespace NPlugin.Core.ClashAnalysis;

public sealed class PriorityPolicyResolver : IPriorityPolicyResolver
{
    private static readonly string[] StructuralMarkers =
    {
        "несущ", "колонн", "балк", "плит", "фундамент", "арматур", "закладн", "ферм", "связи",
        "structural", "column", "beam", "slab", "foundation", "rebar", "truss", "framing",
    };

    private static readonly string[] ProtectedArchitectureMarkers =
    {
        "двер", "окн", "витраж", "импост", "лестниц", "кровл", "ограждающ", "эвакуацион",
        "door", "window", "curtain", "mullion", "stair", "roof", "egress",
    };

    public PriorityDecision Resolve(ClashElementAnalysis element, PriorityPolicy policy)
    {
        if (element == null) return Unknown("Элемент не извлечён.");
        if (element.IsGravityFlow == true)
            return Locked("release-gravity", "Самотёчная система зафиксирована абсолютным правилом релиза.");
        if (ContainsAny(element.Category, StructuralMarkers) || ContainsAny(element.Discipline, new[] { "КР", "КЖ", "КМ" }))
            return Locked("release-structure", "Конструктив КР/КЖ/КМ зафиксирован абсолютным правилом релиза.");
        if (ContainsAny(element.Category, ProtectedArchitectureMarkers))
            return Locked("release-architecture", "Защищённая категория АР зафиксирована абсолютным правилом релиза.");
        if (element.IsPinned == true || element.IsHosted == true)
            return Unknown("Закреплённый или размещённый на основе элемент требует ручного подтверждения области изменения.", "pinned-or-hosted");
        if (LooksGravityButUnconfirmed(element))
            return Unknown("Признаки самотёчной системы не подтверждены структурированным свойством; автоматическое предложение запрещено.", "gravity-unverified");

        var rules = new List<PriorityRule>((policy ?? new PriorityPolicy()).Rules ?? new List<PriorityRule>());
        if (!string.IsNullOrWhiteSpace(element.ExplicitMobility))
        {
            if (!Enum.TryParse(element.ExplicitMobility, true, out MobilityPolicy explicitMobility))
                return Unknown("Неизвестное явное ограничение мобильности: " + element.ExplicitMobility);
            rules.Add(new PriorityRule
            {
                RuleId = "explicit-element-lock",
                DisplayName = "Явное ограничение элемента",
                Mobility = explicitMobility,
                Rank = explicitMobility == MobilityPolicy.Conditional ? 5 : 0,
                IsEnabled = true,
            });
        }

        var matches = rules.Where(rule => rule != null && rule.IsEnabled && Matches(rule, element)).ToList();
        var denies = matches.Where(rule => rule.Mobility != MobilityPolicy.Conditional)
            .OrderByDescending(Specificity).ThenBy(rule => rule.RuleId, StringComparer.Ordinal).ToList();
        if (denies.Count > 0)
        {
            if (denies.Any(rule => rule.Mobility == MobilityPolicy.HardLock))
                denies = denies.Where(rule => rule.Mobility == MobilityPolicy.HardLock).ToList();
            var best = denies[0];
            var sameSpecificity = denies.Where(rule => Specificity(rule) == Specificity(best)).ToList();
            if (sameSpecificity.Select(rule => rule.Mobility).Distinct().Count() > 1)
                return Ambiguous("Противоречат запреты с одинаковой специфичностью.");
            return new PriorityDecision
            {
                Mobility = best.Mobility,
                Rank = best.Rank,
                RuleId = best.RuleId,
                Reason = (best.DisplayName ?? best.RuleId) + "; deny wins.",
                IsAmbiguous = false,
            };
        }

        var conditional = matches.OrderByDescending(Specificity).ThenBy(rule => rule.RuleId, StringComparer.Ordinal).ToList();
        if (conditional.Count > 0)
        {
            var best = conditional[0];
            if (conditional.Where(rule => Specificity(rule) == Specificity(best)).Select(rule => rule.Rank).Distinct().Count() > 1)
                return Ambiguous("Противоречат ранги правил с одинаковой специфичностью.");
            return new PriorityDecision
            {
                Mobility = MobilityPolicy.Conditional,
                Rank = best.Rank,
                RuleId = best.RuleId,
                Reason = best.DisplayName ?? best.RuleId,
                AllowedOperations = best.AllowedOperations ?? new List<ClashDisposition>(),
            };
        }

        if (HasConditionalGeometry(element))
            return new PriorityDecision
            {
                Mobility = MobilityPolicy.Conditional,
                Rank = 5,
                RuleId = "known-mep-default",
                Reason = "Известный инженерный элемент; базовый ранг 5.",
                AllowedOperations = new List<ClashDisposition> { ClashDisposition.Move, ClashDisposition.LocalReroute },
            };
        return Unknown();
    }

    public static PriorityPolicy DefaultPolicy()
    {
        return new PriorityPolicy
        {
            PolicyId = "clash-priority-default",
            Version = 1,
            Author = "N Plugin",
            ApprovedAtUtc = null,
            Rules = new List<PriorityRule>
            {
                Rule("release-structure", "КР/КЖ/КМ · абсолютный запрет", "несущ|колонн|балк|плит|фундамент|арматур|закладн|ферм|structural|column|beam|slab|foundation|rebar|truss|framing", "", 0, MobilityPolicy.HardLock, true),
                Rule("release-architecture", "Защищённые категории АР · абсолютный запрет", "двер|окн|витраж|импост|лестниц|кровл|эвакуацион|door|window|curtain|mullion|stair|roof|egress", "", 0, MobilityPolicy.HardLock, true),
                Rule("release-gravity", "Самотёчные системы · абсолютный запрет", "", "самотёчная-неизменяемая", 1, MobilityPolicy.HardLock, true),
                Rule("life-safety", "Противодымная и пожарная безопасность", "", "противодым|пожар|smoke|fire", 2, MobilityPolicy.Conditional),
                Rule("large-mains", "Крупные магистрали", "воздуховод|труб|лоток|duct|pipe|tray", "", 3, MobilityPolicy.Conditional, minimum: 500),
                Rule("distribution", "Распределительные сети", "воздуховод|труб|лоток|duct|pipe|tray", "", 4, MobilityPolicy.Conditional, minimum: 200, maximum: 499.999999),
                Rule("small-branches", "Малые ответвления", "воздуховод|труб|лоток|duct|pipe|tray", "", 5, MobilityPolicy.Conditional, maximum: 199.999999),
                Rule("small-conduit", "Малые кабельные линии", "кабельн|трубопровод для кабел|conduit", "", 6, MobilityPolicy.Conditional),
                Rule("architecture-review", "Ненесущие элементы АР · только ручное решение", "перегород|стен|потол|пол|partition|wall|ceiling|floor", "", 0, MobilityPolicy.NoAutoProposal),
                Rule("equipment-review", "Оборудование и точки подключения", "оборуд|аппарат|насос|клапан|спринклер|equipment|pump|valve|sprinkler", "", 0, MobilityPolicy.NoAutoProposal),
            },
        };
    }

    public static ClashAnalysisProfile DefaultProfile()
    {
        return new ClashAnalysisProfile { PriorityPolicy = DefaultPolicy() };
    }

    public static bool Allows(PriorityDecision decision, ClashDisposition operation) => decision != null &&
        decision.Mobility == MobilityPolicy.Conditional && (decision.AllowedOperations == null || decision.AllowedOperations.Count == 0 || decision.AllowedOperations.Contains(operation));

    private static PriorityRule Rule(string id, string name, string categories, string systems, int rank,
        MobilityPolicy mobility, bool releaseLock = false, double? minimum = null, double? maximum = null)
    {
        return new PriorityRule
        {
            RuleId = id,
            DisplayName = name,
            CategoryContains = categories,
            SystemContains = systems,
            Rank = rank,
            Mobility = mobility,
            IsReleaseLock = releaseLock,
            MinimumOuterSizeMillimeters = minimum,
            MaximumOuterSizeMillimeters = maximum,
            AllowedOperations = mobility == MobilityPolicy.Conditional
                ? new List<ClashDisposition> { ClashDisposition.Move, ClashDisposition.LocalReroute }
                : new List<ClashDisposition>(),
        };
    }

    private static bool Matches(PriorityRule rule, ClashElementAnalysis element)
    {
        if (rule.RuleId == "release-gravity") return element.IsGravityFlow == true;
        if (!string.IsNullOrWhiteSpace(rule.ModelId) && !string.Equals(rule.ModelId, element.Identity?.ModelId, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.IsNullOrWhiteSpace(rule.SectionCode) && !Contains(element.SourceSection, rule.SectionCode)) return false;
        if (!string.IsNullOrWhiteSpace(rule.CategoryContains) && !ContainsAny(element.Category, rule.CategoryContains.Split('|'))) return false;
        if (!string.IsNullOrWhiteSpace(rule.SystemContains) && !ContainsAny(element.System, rule.SystemContains.Split('|'))) return false;
        if (!string.IsNullOrWhiteSpace(rule.DisciplineContains) && !ContainsAny(element.Discipline, rule.DisciplineContains.Split('|'))) return false;
        if (!rule.MinimumOuterSizeMillimeters.HasValue && !rule.MaximumOuterSizeMillimeters.HasValue) return true;
        var size = OuterSize(element);
        if (!size.HasValue) return false;
        if (rule.MinimumOuterSizeMillimeters.HasValue && size.Value < rule.MinimumOuterSizeMillimeters.Value) return false;
        return !rule.MaximumOuterSizeMillimeters.HasValue || size.Value <= rule.MaximumOuterSizeMillimeters.Value;
    }

    private static int Specificity(PriorityRule rule)
    {
        var value = 0;
        if (!string.IsNullOrWhiteSpace(rule.ModelId)) value += 16;
        if (!string.IsNullOrWhiteSpace(rule.SectionCode)) value += 8;
        if (!string.IsNullOrWhiteSpace(rule.SystemContains)) value += 4;
        if (!string.IsNullOrWhiteSpace(rule.CategoryContains)) value += 2;
        if (!string.IsNullOrWhiteSpace(rule.DisciplineContains)) value += 2;
        if (rule.MinimumOuterSizeMillimeters.HasValue || rule.MaximumOuterSizeMillimeters.HasValue) value++;
        if (rule.RuleId == "explicit-element-lock") value += 1000;
        return value;
    }

    private static bool HasConditionalGeometry(ClashElementAnalysis element) =>
        ContainsAny(element.Category, new[] { "воздуховод", "труб", "лоток", "duct", "pipe", "tray", "conduit" });

    private static bool LooksGravityButUnconfirmed(ClashElementAnalysis element) =>
        element.IsGravityFlow != false && ContainsAny(element.System, new[] { "самот", "гравитац", "канализац", "gravity", "sewer" }) &&
        !ContainsAny(element.System, new[] { "напор", "pressure" });

    private static double? OuterSize(ClashElementAnalysis element)
    {
        var values = new[] { element.OuterWidthMillimeters, element.OuterHeightMillimeters, element.OuterDiameterMillimeters }
            .Where(value => value.HasValue && !double.IsNaN(value.Value) && !double.IsInfinity(value.Value)).Select(value => value.Value).ToList();
        return values.Count == 0 ? (double?)null : values.Max();
    }

    private static bool ContainsAny(string value, IEnumerable<string> markers) => markers.Any(marker => Contains(value, marker));

    private static bool Contains(string value, string marker) =>
        !string.IsNullOrWhiteSpace(value) && !string.IsNullOrWhiteSpace(marker) && value.IndexOf(marker.Trim(), StringComparison.OrdinalIgnoreCase) >= 0;

    private static PriorityDecision Locked(string id, string reason) => new PriorityDecision { Mobility = MobilityPolicy.HardLock, Rank = 0, RuleId = id, Reason = reason };

    private static PriorityDecision Unknown(string reason = "Недостаточно проверенных сведений об элементе.", string id = "unknown") =>
        new PriorityDecision { Mobility = MobilityPolicy.NoAutoProposal, Rank = -1, RuleId = id, Reason = reason };

    private static PriorityDecision Ambiguous(string reason) => new PriorityDecision
    {
        Mobility = MobilityPolicy.NoAutoProposal,
        Rank = -1,
        RuleId = "conflicting-rules",
        Reason = reason,
        IsAmbiguous = true,
    };
}
