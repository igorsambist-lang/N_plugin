using System;
using System.Collections.Generic;
using System.Linq;

namespace NPlugin.Core.ClashAnalysis;

public static class CandidateEngineeringValidator
{
    public static void ApplyReroute(SolutionCandidate candidate, AnalysisGeometryElement target)
    {
        if (candidate.RequiredFittingAnglesDegrees.Count == 0 && candidate.ProposedCenterline?.Count == 2)
        {
            candidate.ConstraintChecks.Add(Check("routing-size-rules", "NotEvaluated", "Прямой маршрут не требует fitting поворота.", "CandidateCenterline"));
            candidate.ConstraintChecks.Add(Check("fitting-angle", "Passed", "Центральная линия прямая; fitting поворота не требуется.", "CandidateCenterline"));
            candidate.ConstraintChecks.Add(Check("fitting-geometry", "NotEvaluated", "Геометрия поворотного fitting не требуется для прямого маршрута.", "CandidateCenterline"));
            candidate.ConstraintChecks.Add(Check("fittings", "Passed", "Поворотные fittings не требуются.", "CandidateCenterline"));
            AddLocalLoss(candidate, target, "Passed", new FittingAngleMatchResult());
            AddFrictionLoss(candidate, target);
            AddTotalAddedLoss(candidate, target);
            AddDisciplineCheck(candidate, target.Category);
            AddCriticalPath(candidate, target);
            return;
        }
        var primarySize = target.NominalDiameterMillimeters;
        var primarySizeSource = target.NominalDiameterMillimeters.HasValue ? "NominalDiameterMillimeters" : "";
        if (!primarySize.HasValue && !string.IsNullOrWhiteSpace(target.RoutingPrimarySizeSource))
        {
            primarySize = target.RoutingPrimarySizeMillimeters;
            primarySizeSource = target.RoutingPrimarySizeSource;
        }
        var match = RoutingPreferenceEvaluator.MatchPrimarySize(target.RoutingPreferences, "Elbows", target.NominalDiameterMillimeters, primarySize);
        foreach (var rule in match.MatchingRules)
            candidate.RequiredFittings.Add("Размер подтверждён правилом: " + rule.PartName + " [PartId=" + rule.PartId + "]");
        var sizeState = !target.RoutingPreferencesVerified || match.UnevaluatedRuleCount > 0 ? "NeedsData" :
            match.MatchingRules.Count > 0 ? "Passed" : match.RuleCount > 0 && match.RejectedRuleCount == match.RuleCount ? "Failed" : "NeedsData";
        var section = string.IsNullOrWhiteSpace(target.ProfileShape) ? "unknown" : target.ProfileShape;
        if (target.WidthMillimeters.HasValue && target.HeightMillimeters.HasValue)
            section += " " + target.WidthMillimeters.Value.ToString("0.###") + "×" + target.HeightMillimeters.Value.ToString("0.###") + " мм";
        var sizeDetails = "Elbows: правил=" + match.RuleCount + ", подходят=" + match.MatchingRules.Count +
            ", отклонены=" + match.RejectedRuleCount + ", не оценены=" + match.UnevaluatedRuleCount +
            "; размер критерия=" + (primarySize.HasValue ? primarySize.Value.ToString("0.###") + " мм" : "unknown") +
            "; сечение=" + section + "; источник=" + (string.IsNullOrWhiteSpace(primarySizeSource) ? "unknown" : primarySizeSource) + ".";
        candidate.ConstraintChecks.Add(Check("routing-size-rules", sizeState, sizeDetails, "RevitTopologySidecar+PrimarySizeCriterion"));
        if (sizeState == "Failed") candidate.RejectionReasons.Add("Ни одно правило Elbows не подходит под номинальный диаметр или подтверждённый проектный Primary Size; автоматический fitting не выбран.");
        var angleMatch = FittingAngleEvaluator.Match(match.MatchingRules, candidate.RequiredFittingAnglesDegrees);
        var angleState = candidate.RequiredFittingAnglesDegrees.Count == 0 || sizeState == "Failed" || angleMatch.RuleCount == 0 ? "NeedsData" :
            angleMatch.UnevaluatedRuleCount > 0 ? "NeedsData" : angleMatch.MatchingRules.Count > 0 ? "Passed" : "Failed";
        var angleDetails = "Требуются углы=" + (candidate.RequiredFittingAnglesDegrees.Count == 0 ? "unknown" : string.Join("/", candidate.RequiredFittingAnglesDegrees.Select(angle => angle.ToString("0.###")))) +
            "°; size-compatible правил=" + angleMatch.RuleCount + ", подходят=" + angleMatch.MatchingRules.Count +
            ", отклонены=" + angleMatch.RejectedRuleCount + ", не оценены=" + angleMatch.UnevaluatedRuleCount +
            ". Имя семейства не используется как доказательство угла.";
        candidate.ConstraintChecks.Add(Check("fitting-angle", angleState, angleDetails, "RevitTopologySidecar+ProjectDeclaredFittingAngles"));
        if (angleState == "Failed") candidate.RejectionReasons.Add("Ни одно size-compatible правило Elbows не подтверждает требуемый угол маршрута.");
        candidate.ConstraintChecks.Add(Check("fitting-geometry", "NeedsData",
            "Геометрия, радиус и размеры конкретного fitting не извлечены; swept mesh осевого маршрута их не заменяет.", "RevitTopologySidecar"));
        candidate.ConstraintChecks.Add(Check("fittings", "NeedsData",
            "RoutingPreferencesVerified=" + target.RoutingPreferencesVerified + "; preferred types=" + target.PreferredFittingTypes.Count +
            ". Общая инженерная совместимость fittings не подтверждена.", "RevitTopologySidecar"));
        AddLocalLoss(candidate, target, angleState, angleMatch);
        AddFrictionLoss(candidate, target);
        AddTotalAddedLoss(candidate, target);
        AddDisciplineCheck(candidate, target.Category);
        AddCriticalPath(candidate, target);
    }

    private static void AddLocalLoss(SolutionCandidate candidate, AnalysisGeometryElement target, string angleState, FittingAngleMatchResult angleMatch)
    {
        var category = target.Category ?? "";
        if (category.IndexOf("воздух", StringComparison.OrdinalIgnoreCase) < 0 && category.IndexOf("duct", StringComparison.OrdinalIgnoreCase) < 0) return;
        if (angleState != "Passed")
        {
            candidate.ConstraintChecks.Add(Check("profile-aerodynamics-local-loss", "NeedsData", "Локальная Δp не вычисляется до подтверждения size/angle правил.", "AerodynamicLocalLoss"));
            return;
        }
        var result = AerodynamicLocalLossCalculator.Evaluate(target, candidate.RequiredFittingCount, angleMatch.MatchingRules);
        var details = result.State == "Passed"
            ? "Местные потери новых поворотов: fittings=" + result.FittingCount + ", правил=" + result.CompatibleRuleCount +
                ", v=" + (result.VelocityMetersPerSecond.HasValue ? result.VelocityMetersPerSecond.Value.ToString("0.###") : "unknown") + " м/с" +
                ", Δp local=" + result.MinimumLocalLossPascals.Value.ToString("0.###") + "…" + result.MaximumLocalLossPascals.Value.ToString("0.###") +
                " Па. Трение добавленной длины и полный критический путь не входят."
            : "Для локальной Δp не хватает: " + result.MissingData + ".";
        candidate.ConstraintChecks.Add(Check("profile-aerodynamics-local-loss", result.State, details, "RevitTopologySidecar+K·ρv²/2"));
        if (result.State == "Passed")
        {
            candidate.CostComponents["local_loss_pa_min"] = result.MinimumLocalLossPascals.Value;
            candidate.CostComponents["local_loss_pa_max"] = result.MaximumLocalLossPascals.Value;
        }
    }

    private static void AddFrictionLoss(SolutionCandidate candidate, AnalysisGeometryElement target)
    {
        var category = target.Category ?? "";
        if (category.IndexOf("воздух", StringComparison.OrdinalIgnoreCase) < 0 && category.IndexOf("duct", StringComparison.OrdinalIgnoreCase) < 0) return;
        var result = AerodynamicFrictionCalculator.Evaluate(target, candidate.AddedLengthMillimeters);
        var details = result.State == "Passed"
            ? "Трение добавленной длины: ΔL=" + result.AddedLengthMeters.Value.ToString("0.###") + " м" +
                (result.ReynoldsNumber.HasValue ? ", Re=" + result.ReynoldsNumber.Value.ToString("0.###") : "") +
                ", Δp friction=" + result.AddedFrictionPascals.Value.ToString("0.###") + " Па. Полный критический путь не входит."
            : "Для трения добавленной длины не хватает: " + result.MissingData + ".";
        candidate.ConstraintChecks.Add(Check("profile-aerodynamics-added-friction", result.State, details, "RevitTopologySidecar+SI friction"));
        if (result.State == "Passed") candidate.CostComponents["added_friction_pa"] = result.AddedFrictionPascals.Value;
    }

    private static void AddTotalAddedLoss(SolutionCandidate candidate, AnalysisGeometryElement target)
    {
        var category = target.Category ?? "";
        if (category.IndexOf("воздух", StringComparison.OrdinalIgnoreCase) < 0 && category.IndexOf("duct", StringComparison.OrdinalIgnoreCase) < 0) return;
        if (!candidate.CostComponents.TryGetValue("local_loss_pa_min", out var localMin) ||
            !candidate.CostComponents.TryGetValue("local_loss_pa_max", out var localMax) ||
            !candidate.CostComponents.TryGetValue("added_friction_pa", out var friction)) return;
        candidate.CostComponents["added_pressure_loss_pa_min"] = localMin + friction;
        candidate.CostComponents["added_pressure_loss_pa_max"] = localMax + friction;
    }

    private static void AddCriticalPath(SolutionCandidate candidate, AnalysisGeometryElement target)
    {
        var category = target.Category ?? "";
        if (category.IndexOf("воздух", StringComparison.OrdinalIgnoreCase) < 0 && category.IndexOf("duct", StringComparison.OrdinalIgnoreCase) < 0) return;
        double? addedMin = null;
        double? addedMax = null;
        if (candidate.CostComponents.TryGetValue("added_pressure_loss_pa_min", out var minimum)) addedMin = minimum;
        if (candidate.CostComponents.TryGetValue("added_pressure_loss_pa_max", out var maximum)) addedMax = maximum;
        var result = AerodynamicCriticalPathEvaluator.Evaluate(target, addedMin, addedMax);
        var details = result.State == "Passed"
            ? "Сценарий при неизменном расходе, топологии и прежнем критическом пути: baseline=" + result.BaselinePressureLossPascals.Value.ToString("0.###") +
                " Па, новый путь=" + result.MinimumUpdatedPressureLossPascals.Value.ToString("0.###") + "…" + result.MaximumUpdatedPressureLossPascals.Value.ToString("0.###") +
                " Па. Это не повторный расчёт Revit всей системы."
            : "Для обновления критического пути не хватает: " + result.MissingData + ".";
        candidate.ConstraintChecks.Add(Check("profile-aerodynamics-critical-path", result.State, details, "RevitTopologySidecar+baseline+Δp"));
        if (result.State != "Passed") return;
        candidate.CostComponents["critical_path_pressure_loss_pa_min"] = result.MinimumUpdatedPressureLossPascals.Value;
        candidate.CostComponents["critical_path_pressure_loss_pa_max"] = result.MaximumUpdatedPressureLossPascals.Value;
        var full = candidate.ConstraintChecks.LastOrDefault(item => item.CheckId == "profile-aerodynamics");
        if (full != null)
        {
            full.State = "Approximate";
            full.Details = "Оценка прежнего критического пути по baseline Revit и добавленной Δp; требуется подтверждение топологии и повторный расчёт системы после исполнения.";
        }
    }

    private static void AddDisciplineCheck(SolutionCandidate candidate, string category)
    {
        var value = category ?? "";
        if (value.IndexOf("воздух", StringComparison.OrdinalIgnoreCase) >= 0 || value.IndexOf("duct", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            candidate.ConstraintChecks.Add(Check("profile-aerodynamics", "NeedsData", "Полный критический путь и аэродинамика системы не рассчитаны; локальные потери и добавленное трение проверяются отдельно.", "DisciplineReview"));
            candidate.RequiredDisciplineChecks.Add("ОВ: аэродинамика и потери давления");
        }
        else if (value.IndexOf("труб", StringComparison.OrdinalIgnoreCase) >= 0 || value.IndexOf("pipe", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            candidate.ConstraintChecks.Add(Check("profile-hydraulics", "NeedsData", "Гидравлика и потери давления нового маршрута не рассчитаны.", "DisciplineReview"));
            candidate.RequiredDisciplineChecks.Add("ВК/ХС/ТС: гидравлика и потери давления");
        }
        else if (value.IndexOf("лот", StringComparison.OrdinalIgnoreCase) >= 0 || value.IndexOf("cable", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            candidate.ConstraintChecks.Add(Check("profile-cable-routing", "NeedsData", "Заполнение лотка и допустимые радиусы кабеля не подтверждены.", "DisciplineReview"));
            candidate.RequiredDisciplineChecks.Add("ЭОМ: заполнение лотка и радиусы кабеля");
        }
        else
        {
            candidate.ConstraintChecks.Add(Check("profile-system", "NeedsData", "Тип системы не распознан для профильной проверки.", "DisciplineReview"));
            candidate.RequiredDisciplineChecks.Add("Профильная проверка системы и маршрута");
        }
        candidate.RequiredDisciplineChecks.Add("Проверка доступных фасонных частей");
        candidate.RequiredDisciplineChecks = candidate.RequiredDisciplineChecks.Distinct(StringComparer.Ordinal).ToList();
    }

    private static CandidateConstraintCheck Check(string id, string state, string details, string source) => new CandidateConstraintCheck
    {
        CheckId = id,
        State = state,
        Details = details,
        Source = source,
    };
}
