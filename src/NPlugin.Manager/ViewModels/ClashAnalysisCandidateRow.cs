using System.Linq;
using NPlugin.Core.ClashAnalysis;

namespace NPlugin.Manager.ViewModels;

public sealed class CandidateRow
{
    public CandidateRow(SolutionCandidate candidate) { Candidate = candidate; }
    public SolutionCandidate Candidate { get; }
    public string Display => Candidate.Kind + " · " + Translation + " · " + Candidate.GeometryValidation;
    public string Translation => Candidate.Translation == null
        ? $"Траектория · точек: {Candidate.ProposedCenterline.Count}; добавленная длина: {Candidate.AddedLengthMillimeters?.ToString("0.###") ?? "неизвестна"} мм"
        : $"ΔX={Candidate.Translation.X:0.###}; ΔY={Candidate.Translation.Y:0.###}; ΔZ={Candidate.Translation.Z:0.###} мм";
    public string Cost => "Стоимость: " + (Candidate.Cost?.ToString("0.###") ?? "неизвестна") + "; риск: " + Candidate.EngineeringRisk;
    public string Checks => string.Join("\n", Candidate.ConstraintChecks.Select(item => item.CheckId + " · " + item.State + " · " + item.Details));
    public string Rejections => string.Join("\n", Candidate.RejectionReasons);
    public string Centerline => "Точек центральной линии: " + Candidate.ProposedCenterline.Count + "; handoff=" + Candidate.EligibleForExecutionHandoff;
}
