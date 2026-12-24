using System;
using System.Collections.Generic;
using System.Linq;

namespace NPlugin.Core.ClashAnalysis;

public static class OpeningRequestFactory
{
    public static SolutionCandidate Create(AnalyticalResult result, string sourceRevisionHash)
    {
        if (result == null) throw new ArgumentNullException(nameof(result));
        if (result.EffectiveClassification != ClashClassification.PlannedOpening)
            throw new InvalidOperationException("OpeningRequest создаётся только для PlannedOpening.");
        var opening = result.Record.Opening;
        if (opening?.IsExpected != true || string.IsNullOrWhiteSpace(opening.Reference) || string.IsNullOrWhiteSpace(opening.HostStableKey))
            throw new InvalidOperationException("Для OpeningRequest нужны ожидаемое отверстие, HostStableKey и проверяемая ссылка.");
        var host = new[] { result.Record.ElementA, result.Record.ElementB }.SingleOrDefault(item => item.StableKey() == opening.HostStableKey);
        if (host == null) throw new InvalidOperationException("HostStableKey не сопоставлен с одной стороной коллизии.");
        var idBytes = Convert.FromBase64String(ClashAnalysisHash.Text(result.ResultId + "|" + opening.Reference + "|" + opening.HostStableKey));
        return new SolutionCandidate
        {
            CandidateId = "OPENING-" + BitConverter.ToString(idBytes, 0, 12).Replace("-", "").ToLowerInvariant(),
            Kind = ClashDisposition.OpeningRequest,
            Target = Json.Deserialize<Coordination.ClashElementIdentity>(Json.Serialize(host.Identity)),
            AffectedElementIds = new List<string>(),
            SourceRevisionHash = sourceRevisionHash ?? "",
            GeometryValidation = ProposalValidation.NeedsData,
            RequiredDisciplineChecks = new List<string> { string.IsNullOrWhiteSpace(opening.ResponsibleDiscipline) ? "КР/АР" : opening.ResponsibleDiscipline, "Противопожарная заделка" },
            ConstraintChecks = new List<CandidateConstraintCheck>
            {
                new CandidateConstraintCheck { CheckId = "expected-opening", State = "Passed", Details = opening.Reference, Source = "OpeningEvidence" },
                new CandidateConstraintCheck { CheckId = "host-approval", State = "NeedsData", Details = "Нужно согласование ответственной дисциплины; отверстие не создано.", Source = "OpeningRequest" },
                new CandidateConstraintCheck { CheckId = "firestop", State = "NeedsData", Details = "Требуется проверка противопожарной заделки и конструктива.", Source = "OpeningRequest" },
            },
            OpeningRequest = new OpeningRequestDetails
            {
                RequestId = "OR-" + result.ResultId,
                HostStableKey = opening.HostStableKey,
                Point = result.Record.PointMillimeters,
                WidthMillimeters = opening.RequiredWidthMillimeters,
                HeightMillimeters = opening.RequiredHeightMillimeters,
                EvidenceReference = opening.Reference,
                ResponsibleDiscipline = opening.ResponsibleDiscipline,
                Status = "Requested",
                RequiresFirestopReview = true,
            },
            EligibleForExecutionHandoff = false,
        };
    }
}
