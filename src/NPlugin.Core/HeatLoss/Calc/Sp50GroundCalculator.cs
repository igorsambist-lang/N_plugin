using System;
using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Rules;

namespace NPlugin.Core.HeatLoss.Calc;

public sealed class Sp50GroundCalculator
{
    public GroundConstructionResult Calculate(GroundConstructionInput input)
    {
        return CalculateCore(input, new HashSet<string>(StringComparer.Ordinal),
            new Dictionary<string, GroundLinearJunction>(StringComparer.Ordinal));
    }

    public GroundAssemblyResult CalculateAssembly(IEnumerable<GroundConstructionInput> inputs)
    {
        var result = new GroundAssemblyResult();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var definitions = new Dictionary<string, GroundLinearJunction>(StringComparer.Ordinal);
        var items = inputs?.ToList();
        if (items == null || items.Count == 0)
        {
            result.Problems.Add(Problem("EmptyGroundInput", null, null, "Не заданы грунтовые ограждения."));
            return result;
        }

        var boundaryIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var input in items)
        {
            var construction = CalculateCore(input, seen, definitions);
            if (!string.IsNullOrWhiteSpace(input?.BoundaryId) && !boundaryIds.Add(input.BoundaryId))
            {
                construction.Problems.Add(Problem("DuplicateGroundBoundaryId", construction.ZoneId, construction.BoundaryId,
                    "BoundaryId повторяется в сборке грунтовых ограждений."));
                construction.IsVerified = false;
            }
            result.Constructions.Add(construction);
            result.AreaM2 += construction.AreaM2;
            result.ConductanceWPerK += construction.ConductanceWPerK;
            result.Problems.AddRange(construction.Problems);
        }

        if (result.Constructions.All(item => item.HeatFlowW.HasValue))
            result.HeatFlowW = result.Constructions.Sum(item => item.HeatFlowW.Value);
        if (result.AreaM2 > 0.0 && result.ConductanceWPerK > 0.0)
            result.ReducedResistanceM2KW = result.AreaM2 / result.ConductanceWPerK;
        result.IsVerified = result.Problems.Count == 0
                            && result.Constructions.All(item => item.IsVerified)
                            && result.ReducedResistanceM2KW.HasValue;
        return result;
    }

    private static GroundConstructionResult CalculateCore(
        GroundConstructionInput input,
        ISet<string> seenJunctions,
        IDictionary<string, GroundLinearJunction> junctionDefinitions)
    {
        var result = new GroundConstructionResult();
        if (input == null)
        {
            result.Problems.Add(Problem("InvalidGroundInput", null, null, "Вход грунтового ограждения не задан."));
            return result;
        }

        result.BoundaryId = input.BoundaryId;
        result.ZoneId = input.ZoneId;
        if (string.IsNullOrWhiteSpace(input.BoundaryId) || string.IsNullOrWhiteSpace(input.ZoneId))
            result.Problems.Add(Problem("MissingGroundIdentity", input.ZoneId, input.BoundaryId,
                "Грунтовое ограждение требует BoundaryId и ZoneId."));
        var isFloor = input.Kind == GroundConstructionKind.Floor;
        if (input.IsAutomaticGeometry && (!input.IsGeometryConfirmed || string.IsNullOrWhiteSpace(input.GeometrySource)))
            result.Problems.Add(Problem("UnconfirmedGroundGeometry", input.ZoneId, input.BoundaryId, "Проверьте автоматически собранные зоны грунта, утепление и примыкания."));
        if (input.IsAutomaticGeometry && !input.IsConstructionConfirmed)
            result.Problems.Add(Problem("UnconfirmedGroundConstruction", input.ZoneId, input.BoundaryId, "Подтвердите утепление и расчётные характеристики грунтового ограждения."));
        if (input.IsAutomaticGeometry && (input.Junctions?.Count ?? 0) == 0 && string.IsNullOrWhiteSpace(input.JunctionNotApplicableReason))
            result.Problems.Add(Problem("MissingGroundJunctions", input.ZoneId, input.BoundaryId, "Задайте примыкания по СП 230 либо обоснуйте их неприменимость."));
        var isWall = input.Kind == GroundConstructionKind.Wall;
        if (!isFloor && !isWall)
            result.Problems.Add(Problem("UnsupportedGroundConstruction", input.ZoneId, input.BoundaryId,
                "Тип грунтового ограждения не поддерживается."));
        result.Formula = isWall ? "G.17" : "G.15";
        result.BaseResistanceTable = isWall ? "G.4" : "G.3";

        var soil = Soil(input, result);
        var insulation = Insulation(input, result);
        result.SoilConductivityWPerMK = soil.Value;
        result.SoilSource = soil.Key;
        result.SoilRevision = input.SoilConductivityWPerMK.HasValue ? input.SoilRevision : "SP50.13330.2024";
        result.InsulationThicknessM = input.InsulationThicknessM;
        result.InsulationConductivityWPerMK = input.InsulationConductivityWPerMK;
        result.InsulationResistanceM2KW = insulation;
        result.InsulationSource = input.InsulationSource;
        result.InsulationRevision = input.InsulationRevision;

        foreach (var zone in input.Zones ?? new List<GroundZoneArea>())
        {
            if (zone == null || zone.Zone < 1 || zone.Zone > 4 || !IsFinite(zone.AreaM2) || zone.AreaM2 < 0.0)
            {
                result.Problems.Add(Problem("InvalidGroundZone", input.ZoneId, input.BoundaryId,
                    "Зона должна иметь номер I–IV и конечную неотрицательную площадь."));
                continue;
            }

            var baseResistance = isWall ? Sp50GroundZones.WallResistance(zone.Zone) : Sp50GroundZones.Resistance(zone.Zone);
            var factor = Sp50GroundZones.BaseSoilConductivityWPerMK / soil.Value;
            var resistance = baseResistance * factor + insulation;
            var conductance = resistance > 0.0 ? zone.AreaM2 / resistance : 0.0;
            result.AreaM2 += zone.AreaM2;
            result.ConductanceWPerK += conductance;
            result.Zones.Add(new GroundZoneCalculation
            {
                Zone = zone.Zone,
                AreaM2 = zone.AreaM2,
                BaseResistanceM2KW = baseResistance,
                SoilCorrectionFactor = factor,
                InsulationResistanceM2KW = insulation,
                ResistanceM2KW = resistance,
                ConductanceWPerK = conductance,
            });
        }

        if (result.Zones.Count == 0 || result.AreaM2 <= 0.0)
            result.Problems.Add(Problem("MissingGroundArea", input.ZoneId, input.BoundaryId,
                "Площадь грунтового ограждения должна быть больше нуля."));

        foreach (var junction in input.Junctions ?? new List<GroundLinearJunction>())
            AddJunction(input, junction, isFloor, result, seenJunctions, junctionDefinitions);

        if (result.ConductanceWPerK > 0.0)
            result.ReducedResistanceM2KW = result.AreaM2 / result.ConductanceWPerK;
        else
            result.Problems.Add(Problem("NonPositiveGroundConductance", input.ZoneId, input.BoundaryId,
                "Проводимость грунтового ограждения должна быть больше нуля."));

        if (input.TemperatureDeltaK.HasValue)
        {
            if (IsFinite(input.TemperatureDeltaK.Value))
                result.HeatFlowW = result.ConductanceWPerK * input.TemperatureDeltaK.Value;
            else
                result.Problems.Add(Problem("InvalidTemperatureDelta", input.ZoneId, input.BoundaryId,
                    "Перепад температур должен быть конечным числом."));
        }

        result.IsVerified = result.Problems.Count == 0 && result.ReducedResistanceM2KW.HasValue;
        return result;
    }

    private static KeyValuePair<string, double> Soil(GroundConstructionInput input, GroundConstructionResult result)
    {
        if (!input.SoilConductivityWPerMK.HasValue)
            return new KeyValuePair<string, double>("SP50.13330.2024:G.16/G.18:default",
                Sp50GroundZones.BaseSoilConductivityWPerMK);

        var value = input.SoilConductivityWPerMK.Value;
        if (!IsFinite(value) || value <= 0.0)
        {
            result.Problems.Add(Problem("InvalidSoilConductivity", input.ZoneId, input.BoundaryId,
                "Теплопроводность грунта должна быть больше нуля."));
            value = Sp50GroundZones.BaseSoilConductivityWPerMK;
        }
        if (string.IsNullOrWhiteSpace(input.SoilSource) || string.IsNullOrWhiteSpace(input.SoilRevision)
            || !input.IsSoilConfirmed)
        {
            result.Problems.Add(Problem("UnconfirmedSoil", input.ZoneId, input.BoundaryId,
                "Ненормативная теплопроводность грунта требует источника, редакции и подтверждения."));
        }
        return new KeyValuePair<string, double>(input.SoilSource, value);
    }

    private static double Insulation(GroundConstructionInput input, GroundConstructionResult result)
    {
        var thickness = input.InsulationThicknessM;
        if (!IsFinite(thickness) || thickness < 0.0)
        {
            result.Problems.Add(Problem("InvalidInsulationThickness", input.ZoneId, input.BoundaryId,
                "Толщина утепления должна быть конечной и неотрицательной."));
            return 0.0;
        }
        if (thickness == 0.0)
            return 0.0;

        var conductivity = input.InsulationConductivityWPerMK;
        var valid = conductivity.HasValue && IsFinite(conductivity.Value) && conductivity.Value > 0.0;
        if (!valid)
            result.Problems.Add(Problem("MissingInsulationConductivity", input.ZoneId, input.BoundaryId,
                "Для слоя утепления требуется положительная теплопроводность."));
        if (string.IsNullOrWhiteSpace(input.InsulationSource) || string.IsNullOrWhiteSpace(input.InsulationRevision)
            || !input.IsInsulationConfirmed)
        {
            result.Problems.Add(Problem("UnconfirmedInsulation", input.ZoneId, input.BoundaryId,
                "Утепление требует источника, редакции и подтверждения."));
        }
        return valid ? thickness / conductivity.Value : 0.0;
    }

    private static void AddJunction(
        GroundConstructionInput input,
        GroundLinearJunction junction,
        bool isFloor,
        GroundConstructionResult result,
        ISet<string> seenJunctions,
        IDictionary<string, GroundLinearJunction> junctionDefinitions)
    {
        if (junction == null)
        {
            result.Problems.Add(Problem("InvalidGroundJunction", input.ZoneId, input.BoundaryId,
                "Примыкание не задано."));
            return;
        }

        var trace = new GroundJunctionCalculation
        {
            JunctionId = junction.JunctionId,
            Kind = junction.Kind,
            PsiWPerMK = junction.PsiWPerMK,
            LengthM = junction.LengthM,
            Source = junction.Source,
            Revision = junction.Revision,
        };
        result.Junctions.Add(trace);
        var applicable = isFloor || junction.Kind == GroundJunctionKind.GroundLevel;
        if (!applicable)
        {
            trace.ExclusionReason = "NotUsedByG17";
            return;
        }
        if (!IsFinite(junction.LengthM) || junction.LengthM < 0.0)
        {
            trace.ExclusionReason = "InvalidLength";
            result.Problems.Add(Problem("InvalidGroundJunctionLength", input.ZoneId, input.BoundaryId,
                "Длина примыкания должна быть конечной и неотрицательной."));
            return;
        }
        if (junction.LengthM == 0.0)
        {
            trace.ConductanceWPerK = 0.0;
            trace.ExclusionReason = "ZeroLength";
            return;
        }

        var valid = junction.PsiWPerMK.HasValue && IsFinite(junction.PsiWPerMK.Value);
        if (!valid)
        {
            trace.ExclusionReason = "MissingPsi";
            result.Problems.Add(Problem("MissingGroundJunctionPsi", input.ZoneId, input.BoundaryId,
                "Для примыкания требуется конечный коэффициент ψ."));
            return;
        }
        if (string.IsNullOrWhiteSpace(junction.JunctionId)
            || string.IsNullOrWhiteSpace(junction.Source)
            || string.IsNullOrWhiteSpace(junction.Revision)
            || !junction.IsConfirmed)
        {
            result.Problems.Add(Problem("UnconfirmedGroundJunction", input.ZoneId, input.BoundaryId,
                "Примыкание требует стабильного ID, источника, редакции и подтверждения."));
        }

        if (!string.IsNullOrWhiteSpace(junction.JunctionId) && seenJunctions.Contains(junction.JunctionId))
        {
            trace.IsIncluded = false;
            trace.ConductanceWPerK = 0.0;
            trace.ExclusionReason = "AlreadyIncluded";
            if (Conflicts(junctionDefinitions[junction.JunctionId], junction))
                result.Problems.Add(Problem("ConflictingGroundJunction", input.ZoneId, input.BoundaryId,
                    "Один JunctionId имеет разные физические характеристики: " + junction.JunctionId));
            return;
        }

        trace.IsIncluded = true;
        trace.ConductanceWPerK = junction.PsiWPerMK.Value * junction.LengthM;
        result.ConductanceWPerK += trace.ConductanceWPerK.Value;
        if (!string.IsNullOrWhiteSpace(junction.JunctionId))
        {
            seenJunctions.Add(junction.JunctionId);
            junctionDefinitions.Add(junction.JunctionId, junction);
        }
    }

    private static bool Conflicts(GroundLinearJunction first, GroundLinearJunction second) =>
        first.Kind != second.Kind
        || Math.Abs(first.LengthM - second.LengthM) > 1e-9
        || NullableDoubleDiffers(first.PsiWPerMK, second.PsiWPerMK)
        || !string.Equals(first.Source, second.Source, StringComparison.Ordinal)
        || !string.Equals(first.Revision, second.Revision, StringComparison.Ordinal);

    private static bool NullableDoubleDiffers(double? first, double? second) =>
        first.HasValue != second.HasValue
        || first.HasValue && Math.Abs(first.Value - second.Value) > 1e-12;

    private static GroundProblem Problem(string code, string zoneId, string boundaryId, string message) =>
        new GroundProblem { Code = code, ZoneId = zoneId, BoundaryId = boundaryId, Message = message };

    private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
}
