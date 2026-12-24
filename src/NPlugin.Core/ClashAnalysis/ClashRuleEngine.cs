using System;
using System.Collections.Generic;
using System.Linq;

namespace NPlugin.Core.ClashAnalysis;

public sealed class ClashRuleEngine : IRuleEngine, IClashClassifier
{
    private readonly IPriorityPolicyResolver _priorities;
    private readonly IFeatureExtractor _features;

    public ClashRuleEngine(IPriorityPolicyResolver priorities = null, IFeatureExtractor features = null)
    {
        _priorities = priorities ?? new PriorityPolicyResolver();
        _features = features ?? new ClashFeatureExtractor();
    }

    public ClashAssessment Classify(ClashRecord record, ClashAnalysisProfile profile)
    {
        if (record == null) throw new ArgumentNullException(nameof(record));
        profile = profile ?? PriorityPolicyResolver.DefaultProfile();
        var assessment = new ClashAssessment { Features = _features.Extract(record, profile.FeatureSchemaVersion) };
        var a = _priorities.Resolve(record.ElementA, profile.PriorityPolicy);
        var b = _priorities.Resolve(record.ElementB, profile.PriorityPolicy);
        var policyVersion = (profile.PriorityPolicy?.PolicyId ?? "unknown") + ":v" + (profile.PriorityPolicy?.Version ?? 0);
        Evidence(assessment, "source-test", "Тип теста: " + record.Source.Kind + "; допуск: " + record.ToleranceMillimeters.ToString("0.###") + " мм.", "RunHistory/manifest.json", policyVersion);
        Evidence(assessment, "priority-a", "Сторона A: " + a.Reason, a.RuleId, policyVersion);
        Evidence(assessment, "priority-b", "Сторона B: " + b.Reason, b.RuleId, policyVersion);
        assessment.Warnings.AddRange(record.DataWarnings ?? new List<string>());
        assessment.Severity = Severity(a, b);

        if (record.IsDuplicateReport)
        {
            assessment.Classification = ClashClassification.DuplicateReport;
            assessment.Disposition = ClashDisposition.NoActionCandidate;
            Evidence(assessment, "duplicate-report", "Запись сохранена в аудите и связана с первичной записью той же точечной проблемы.", "AnalyticalGroupBuilder", policyVersion);
            return assessment;
        }
        if (record.Source.Kind == Coordination.ClashKind.Duplicates)
        {
            assessment.Classification = ClashClassification.NeedsReview;
            assessment.Disposition = ClashDisposition.ModelCorrection;
            assessment.Warnings.Add("Тип Duplicates не доказывает ошибочность коллизии и не относится к повторным строкам отчёта.");
            return assessment;
        }
        if (record.Source.Kind == Coordination.ClashKind.HardConservative && !record.HasVerifiedSolidGeometry)
        {
            assessment.Classification = ClashClassification.NeedsReview;
            assessment.Disposition = ClashDisposition.InsufficientData;
            assessment.Warnings.Add("Conservative-результат требует проверки фактической геометрии.");
            return assessment;
        }
        if (record.Opening?.IsExpected == true)
        {
            if (string.IsNullOrWhiteSpace(record.Opening.Reference) || string.IsNullOrWhiteSpace(record.Opening.HostStableKey))
            {
                assessment.Classification = ClashClassification.NeedsReview;
                assessment.Disposition = ClashDisposition.InsufficientData;
                assessment.Warnings.Add("Для PlannedOpening отсутствует проверяемая ссылка на отверстие или HostStableKey.");
                return assessment;
            }
            assessment.Classification = ClashClassification.PlannedOpening;
            assessment.Severity = a.Mobility == MobilityPolicy.HardLock || b.Mobility == MobilityPolicy.HardLock ? ClashSeverity.High : ClashSeverity.Medium;
            assessment.Disposition = ClashDisposition.OpeningRequest;
            assessment.RequiredDisciplineChecks.Add(string.IsNullOrWhiteSpace(record.Opening.ResponsibleDiscipline) ? "КР/АР" : record.Opening.ResponsibleDiscipline);
            Evidence(assessment, "planned-opening", "Отверстие ожидается по ссылке " + record.Opening.Reference + "; согласование не унаследовано автоматически.", record.Opening.Reference, policyVersion);
            return assessment;
        }
        if (!HasStableIdentity(record.ElementA) || !HasStableIdentity(record.ElementB))
        {
            assessment.Classification = ClashClassification.NeedsReview;
            assessment.Disposition = ClashDisposition.InsufficientData;
            assessment.Warnings.Add("Не удалось однозначно идентифицировать обе стороны; ElementId без контекста недостаточен.");
            return assessment;
        }

        assessment.Classification = ClashClassification.ActionableReal;
        assessment.Severity = Severity(a, b);
        var hardLocks = new[] { a, b }.Count(item => item.Mobility == MobilityPolicy.HardLock);
        var conditional = new[] { a, b }.Count(item => item.Mobility == MobilityPolicy.Conditional);
        var unknown = new[] { record.ElementA, record.ElementB }.Any(element =>
            string.IsNullOrWhiteSpace(element.Category) || string.IsNullOrWhiteSpace(element.Identity?.ModelId)) ||
            new[] { new { Element = record.ElementA, Priority = a }, new { Element = record.ElementB, Priority = b } }
                .Any(item => item.Priority.Mobility == MobilityPolicy.Conditional && string.IsNullOrWhiteSpace(item.Element.System));
        var explicitlyConstrained = new[] { a, b }.Any(item => item.IsAmbiguous || item.RuleId == "unknown" || item.RuleId == "pinned-or-hosted" || item.RuleId == "gravity-unverified");
        var pathOnly = IdentityQuality(record.ElementA) == "NativePathOnly" || IdentityQuality(record.ElementB) == "NativePathOnly";
        if (pathOnly)
        {
            assessment.Classification = unknown || explicitlyConstrained ? ClashClassification.NeedsReview : ClashClassification.ActionableReal;
            assessment.Disposition = ClashDisposition.InsufficientData;
            assessment.Warnings.Add("Доступен только Navisworks index path: просмотр разрешён, геометрические предложения и перенос между ревизиями требуют проверенную identity.");
            return assessment;
        }

        if (unknown || explicitlyConstrained)
        {
            assessment.Classification = ClashClassification.NeedsReview;
            assessment.Disposition = ClashDisposition.InsufficientData;
            assessment.Warnings.Add("Неизвестный или неоднозначный класс элемента: требуется ручная проверка.");
        }
        else if (hardLocks == 2)
        {
            assessment.Disposition = ClashDisposition.DesignReview;
            assessment.Warnings.Add("Обе стороны неподвижны; физическое смещение не предлагается.");
            assessment.RequiredDisciplineChecks.Add("Ответственные специалисты обеих сторон");
        }
        else if (conditional == 0)
        {
            assessment.Disposition = ClashDisposition.DesignReview;
            assessment.Warnings.Add("Нет стороны, для которой профиль разрешает автоматическое предложение.");
        }
        else
        {
            assessment.Disposition = ClashDisposition.LocalReroute;
            var movable = a.Mobility == MobilityPolicy.Conditional ? record.ElementA : record.ElementB;
            var fixedSide = a.Mobility == MobilityPolicy.Conditional ? record.ElementB : record.ElementA;
            Evidence(assessment, "movable-side", "Объект будущего поиска: " + (movable.Identity?.DisplayName ?? movable.StableKey()) +
                ". Фиксируемая сторона: " + (fixedSide.Identity?.DisplayName ?? fixedSide.StableKey()) + ".", "PriorityPolicy", policyVersion);
            assessment.Warnings.Add("Классификация не назначает координаты; детерминированный Move выполняется позже по проверенному снимку.");
            if (movable.HasConnectorTopology != true)
                assessment.Warnings.Add("Топология коннекторов не подтверждена: вектор без неё может быть только приблизительным.");
            if (!record.HasCompleteNeighborGeometry)
                assessment.Warnings.Add("Полная геометрия окрестности не подтверждена: VerifiedWithinSnapshot не присваивается.");
        }
        if (record.Source.Kind == Coordination.ClashKind.Clearance)
            Evidence(assessment, "clearance-semantics", "Нарушение зазора анализируется отдельно от Hard-пересечения.", "RunHistory/manifest.json", policyVersion);
        return assessment;
    }

    private static ClashSeverity Severity(PriorityDecision a, PriorityDecision b)
    {
        if (new[] { a, b }.Any(item => item.RuleId == "release-structure")) return ClashSeverity.Critical;
        if (new[] { a, b }.Any(item => item.RuleId == "life-safety" || item.RuleId == "release-gravity")) return ClashSeverity.High;
        if (a.IsAmbiguous || b.IsAmbiguous || a.RuleId == "unknown" && b.RuleId == "unknown") return ClashSeverity.Unrated;
        return ClashSeverity.Medium;
    }

    private static bool HasStableIdentity(ClashElementAnalysis element) => IdentityQuality(element) != "Incomplete";

    private static string IdentityQuality(ClashElementAnalysis element)
    {
        if (element?.Identity == null || string.IsNullOrWhiteSpace(element.Identity.ModelId)) return "Incomplete";
        var quality = "";
        if (element.SourceQuality != null && element.SourceQuality.TryGetValue("identity", out quality) &&
            (quality == "Incomplete" || quality == "NativePathOnly" || quality == "NativeInstanceGuid" || quality == "VerifiedSnapshot")) return quality;
        if (quality == "RevitUniqueId") return "VerifiedSnapshot";
        if (!string.IsNullOrWhiteSpace(element.Identity.UniqueId)) return "VerifiedSnapshot";
        if (!string.IsNullOrWhiteSpace(element.Identity.StableItemGuid) && element.Identity.StableItemGuid != Guid.Empty.ToString()) return "NativeInstanceGuid";
        return !string.IsNullOrWhiteSpace(element.Identity.InstancePath) ? "NativePathOnly" : "Incomplete";
    }

    private static void Evidence(ClashAssessment assessment, string id, string message, string source, string version)
    {
        assessment.Evidence.Add(new RuleEvidence { RuleId = id, Message = message, Source = source, PolicyVersion = version });
    }
}
