using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NPlugin.Core.HeatLoss.Calc;
using NPlugin.Core.HeatLoss.Domain;

namespace NPlugin.Core.HeatLoss.Reporting;

public static class HeatLossReportFactory
{
    public static HeatLossReportSnapshot Create(
        AnalysisSnapshot snapshot,
        HeatLossResult losses,
        IReadOnlyList<RoomExplication> rooms,
        HeatLossReportMetadata metadata = null,
        HeatLossIntegratedResult integrated = null)
    {
        if (snapshot == null)
            throw new ArgumentNullException(nameof(snapshot));

        metadata = metadata ?? new HeatLossReportMetadata();
        rooms = rooms ?? new List<RoomExplication>();
        losses = integrated == null ? losses ?? new HeatLossResult() : HeatLossIntegratedCalculator.ToLegacyResult(integrated);
        var physicalRows = (snapshot.PhysicalRows != null && snapshot.PhysicalRows.Count > 0 ? snapshot.PhysicalRows : snapshot.Rows ?? new List<ConstructionRow>()).ToList();
        var geometryRevision = integrated?.GeometryRevision ?? Hash(physicalRows
            .OrderBy(row => row.BoundaryId, StringComparer.Ordinal)
            .ThenBy(row => row.RoomInstanceId, StringComparer.Ordinal)
            .ThenBy(row => row.SourceElementId, StringComparer.Ordinal)
            .ToList());
        var orderedRooms = rooms.OrderBy(room => room.SpaceId, StringComparer.Ordinal).ToList();
        var inputRevision = integrated?.InputRevision ?? Hash(new
        {
            GeometryRevision = geometryRevision,
            Rooms = orderedRooms.Select(room => new
            {
                room.SpaceId,
                room.Number,
                room.Name,
                room.LevelName,
                Fingerprint = HeatLossZoneFingerprint.Compute(room),
            }).ToList(),
            Metadata = new
            {
                metadata.NormativeProfile,
                metadata.ClimateSource,
                metadata.ClimateRevision,
                metadata.OutdoorTemperatureC,
                metadata.DeltaThresholdK,
                metadata.DocumentUniqueId,
                metadata.ModelRevision,
                metadata.ProfileRevision,
                ThermalTypes = (metadata.ThermalTypes ?? new List<HeatLossThermalTypeReport>())
                    .OrderBy(type => type.TypeCode, StringComparer.Ordinal).ToList(),
            },
            snapshot.Scope,
        });

        var report = new HeatLossReportSnapshot
        {
            PhysicalBoundaries = (snapshot.PhysicalBoundaries ?? new List<PhysicalBoundarySnapshot>()).OrderBy(boundary => boundary.PhysicalBoundaryId, StringComparer.Ordinal).ToList(),
            ReportId = "HL-" + inputRevision.Substring(0, 16).ToUpperInvariant(),
            CreatedUtc = snapshot.CreatedUtc == default(DateTime) ? DateTime.UtcNow : snapshot.CreatedUtc,
            InputRevision = inputRevision,
            GeometryRevision = geometryRevision,
            NormativeProfile = metadata.NormativeProfile,
            ClimateSource = metadata.ClimateSource,
            ClimateRevision = metadata.ClimateRevision,
            DocumentUniqueId = metadata.DocumentUniqueId,
            ModelRevision = metadata.ModelRevision,
            ProfileRevision = metadata.ProfileRevision,
            OutdoorTemperatureC = metadata.OutdoorTemperatureC,
            DeltaThresholdK = metadata.DeltaThresholdK,
            ThermalTypes = (metadata.ThermalTypes ?? new List<HeatLossThermalTypeReport>())
                .OrderBy(type => type.TypeCode, StringComparer.Ordinal).ToList(),
        };

        var thermalMessages = new HashSet<string>(losses.Errors.Select(error => error.Code + ": " + error.Message), StringComparer.Ordinal);
        foreach (var error in losses.Errors)
        {
            report.Issues.Add(new HeatLossIssueReport
            {
                IssueId = "thermal:" + error.Code + ":" + error.ZoneId + ":" + error.BoundaryId,
                Code = error.Code,
                ZoneId = error.ZoneId,
                BoundaryId = error.BoundaryId,
                ElementId = error.ZoneId,
                Message = error.Message,
                IsBlocking = true,
            });
        }

        var problemIndex = 0;
        foreach (var problem in snapshot.Problems ?? new List<ProblemItem>())
        {
            if (thermalMessages.Contains(problem.Message ?? string.Empty))
                continue;
            report.Issues.Add(new HeatLossIssueReport
            {
                IssueId = "analysis:" + problemIndex.ToString(CultureInfo.InvariantCulture),
                Code = problem.Kind.ToString(),
                ElementId = problem.ElementId,
                ZoneId = problem.ZoneId,
                IsBlocking = !problem.Resolved && (problem.Kind == ProblemKind.Unclassified || problem.Kind == ProblemKind.NoBoundary || problem.Kind == ProblemKind.NoSpace || problem.Kind == ProblemKind.NoArRoom),
                Message = problem.Message,
                IsResolved = problem.Resolved,
            });
            problemIndex++;
        }

        var roomsById = orderedRooms.Where(room => !string.IsNullOrEmpty(room.SpaceId))
            .GroupBy(room => room.SpaceId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var zoneIds = new HashSet<string>(roomsById.Keys, StringComparer.Ordinal);
        foreach (var row in physicalRows.Where(row => !string.IsNullOrEmpty(row.RoomInstanceId)))
            zoneIds.Add(row.RoomInstanceId);
        foreach (var zoneId in losses.LossesBySpace.Keys.Where(id => !string.IsNullOrEmpty(id)))
            zoneIds.Add(zoneId);

        var incompletePhysicalBoundaries = report.PhysicalBoundaries.Where(boundary => !boundary.IsComplete || boundary.UnfilledOpeningAreaM2 > 0.0001)
            .Where(boundary => roomsById.Count == 0 || new[] { boundary.ZoneAId, boundary.ZoneBId }.Any(id =>
                !string.IsNullOrEmpty(id) && roomsById.TryGetValue(id, out var room) && !room.IsExcluded)).ToList();
        foreach (var boundary in incompletePhysicalBoundaries)
            report.Issues.Add(new HeatLossIssueReport { IssueId = "physical:" + boundary.PhysicalBoundaryId,
                Code = boundary.DiagnosticCode.ToString(), BoundaryId = boundary.PhysicalBoundaryId, ZoneId = boundary.ZoneAId,
                ElementId = boundary.SourceElementId, Message = boundary.DiagnosticMessage ?? "Физическая граница требует проверки.", IsBlocking = true });
        var verified = (integrated?.IsVerified ?? losses.IsVerified) && !snapshot.Summary.HasErrors && !snapshot.Summary.Cancelled
            && incompletePhysicalBoundaries.Count == 0;
        report.Status = verified ? HeatLossReportStatus.Verified : HeatLossReportStatus.Preliminary;
        report.PreliminaryReason = verified ? null : incompletePhysicalBoundaries.Count > 0
            ? "Не подтверждены физические границы: " + incompletePhysicalBoundaries.Count : BuildPreliminaryReason(snapshot, losses);

        foreach (var zoneId in zoneIds.OrderBy(id => ZoneOrderKey(id, roomsById, physicalRows), StringComparer.OrdinalIgnoreCase).ThenBy(id => id, StringComparer.Ordinal))
        {
            roomsById.TryGetValue(zoneId, out var room);
            var firstRow = physicalRows.FirstOrDefault(row => row.RoomInstanceId == zoneId);
            var hasBlockingIssue = report.Issues.Any(issue => issue.IsBlocking && !issue.IsResolved && issue.ZoneId == zoneId);
            var total = Value(losses.LossesBySpace, zoneId);
            var integratedZone = integrated?.Zones.FirstOrDefault(zone => zone.ZoneId == zoneId);
            report.Zones.Add(new HeatLossZoneReport
            {
                ZoneId = zoneId,
                SourceUniqueId = room?.SpaceId ?? zoneId,
                Number = room?.Number ?? firstRow?.RoomNumber,
                Name = room?.Name ?? firstRow?.RoomName,
                LevelName = room?.LevelName ?? firstRow?.LevelName,
                Status = integratedZone?.Status.ToString() ?? (total.HasValue && !hasBlockingIssue ? "Ready" : "RequiresReview"),
                FloorAreaM2 = room == null ? (double?)null : room.RoomArea,
                VolumeM3 = room == null ? (double?)null : room.Volume,
                TemperatureC = room?.Temperature,
                VentilationM3PerHour = room?.Ventilation ?? 0.0,
                TransmissionW = integratedZone?.TransmissionW ?? Value(losses.TransmissionBySpace, zoneId),
                VentilationW = integratedZone?.VentilationW ?? Value(losses.VentilationBySpace, zoneId),
                InfiltrationW = integratedZone?.InfiltrationW ?? Value(losses.InfiltrationBySpace, zoneId),
                MaterialsW = integratedZone?.MaterialsW,
                GainsW = integratedZone?.GainsW,
                LocalHeatingW = integratedZone?.LocalHeatingW ?? total,
                VentilationSystemW = integratedZone?.VentilationSystemW,
                TotalDesignLoadW = integratedZone?.TotalDesignLoadW ?? total,
                SourceFingerprint = room == null ? null : HeatLossZoneFingerprint.Compute(room),
            });
        }

        foreach (var row in physicalRows)
        {
            var flow = losses.BoundaryFlows.FirstOrDefault(item => item.BoundaryId == row.BoundaryId && item.ZoneId == row.RoomInstanceId)
                ?? losses.BoundaryFlows.FirstOrDefault(item => item.BoundaryId == row.BoundaryId);
            var thermalType = report.ThermalTypes.FirstOrDefault(type => type.TypeCode == row.TypeCode);
            var integratedBoundary = integrated?.Boundaries.FirstOrDefault(item => item.BoundaryId == row.BoundaryId && item.ZoneId == row.RoomInstanceId)
                ?? integrated?.Boundaries.FirstOrDefault(item => item.BoundaryId == row.BoundaryId);
            report.Boundaries.Add(new HeatLossBoundaryReport
            {
                BoundaryId = row.BoundaryId,
                ZoneId = row.RoomInstanceId,
                AdjacentZoneId = row.AdjacentZoneId,
                SourceElementId = row.SourceElementId,
                TypeCode = row.TypeCode,
                FamilyType = row.FamilyType,
                Environment = row.BoundaryEnvironment?.ToString(),
                AdjacentRegime = row.AdjacentRegime.ToString(),
                NetAreaM2 = row.F,
                ResistanceM2KW = integratedBoundary?.ResistanceM2KW ?? thermalType?.ResistanceM2KW,
                TemperatureDifferenceK = integratedBoundary?.TemperatureDifferenceK ?? flow?.TemperatureDifferenceK,
                HeatFlowW = integratedBoundary?.HeatFlowW ?? flow?.HeatFlowW,
                Formula = integratedBoundary?.Formula ?? flow?.Formula,
                ThermalSource = integratedBoundary?.ThermalSource ?? thermalType?.Source,
                ThermalRevision = integratedBoundary?.ThermalRevision ?? thermalType?.Revision,
                Status = integratedBoundary?.IsVerified == true || flow?.HeatFlowW.HasValue == true ? "Calculated" : "Blocked",
            });
        }

        if (integrated?.Air != null)
        {
            AddIntegratedAirFlows(report, integrated);
        }
        else
        {
            foreach (var zone in report.Zones)
            {
                if (zone.VentilationW.HasValue || zone.VentilationM3PerHour != 0.0)
                {
                    report.AirFlows.Add(new HeatLossAirReport
                    {
                        FlowId = "ventilation:" + zone.ZoneId,
                        ZoneId = zone.ZoneId,
                        Kind = "Ventilation",
                        FlowM3PerHour = zone.VentilationM3PerHour,
                        HeatFlowW = zone.VentilationW,
                        Source = "RoomExplication.Ventilation",
                    });
                }
                if (zone.InfiltrationW.HasValue)
                {
                    report.AirFlows.Add(new HeatLossAirReport
                    {
                        FlowId = "infiltration:" + zone.ZoneId,
                        ZoneId = zone.ZoneId,
                        Kind = "Infiltration",
                        HeatFlowW = zone.InfiltrationW,
                        Source = "Sp50HeatLossCalculator",
                    });
                }
            }
        }

        report.Inputs.Add(new HeatLossInputReport
        {
            Key = "Climate.OutdoorTemperature",
            Value = Number(metadata.OutdoorTemperatureC),
            Unit = "°C",
            Source = metadata.ClimateSource,
            Revision = metadata.ClimateRevision,
            IsConfirmed = metadata.OutdoorTemperatureC.HasValue && !string.IsNullOrWhiteSpace(metadata.ClimateSource) && !string.IsNullOrWhiteSpace(metadata.ClimateRevision),
        });
        report.Inputs.Add(new HeatLossInputReport
        {
            Key = "Calculation.InternalDeltaThreshold",
            Value = Number(metadata.DeltaThresholdK),
            Unit = "K",
            Source = "HeatLossProfile.DeltaThreshold",
            Revision = metadata.ProfileRevision,
            IsConfirmed = metadata.DeltaThresholdK.HasValue,
        });
        report.Inputs.Add(new HeatLossInputReport
        {
            Key = "Analysis.Scope",
            Value = snapshot.Scope?.DisplayName,
            Source = "AnalysisSnapshot.Scope",
            IsConfirmed = snapshot.Scope != null,
        });

        foreach (var room in orderedRooms.Where(room => room.Decision?.IsConfirmed == true))
            report.Inputs.Add(new HeatLossInputReport
            {
                Key = "ZoneDecision." + room.SpaceId,
                Value = room.Decision.Kind + ": " + room.Decision.Reason,
                Source = "Engineer.ZoneDecision",
                Revision = metadata.ProfileRevision,
                IsConfirmed = true,
            });

        report.Building = new HeatLossBuildingReport
        {
            ZonesTotal = report.Zones.Count,
            ZonesVerified = report.Zones.Count(zone => zone.Status == "Ready" || zone.Status == "Verified"),
            ZonesExcluded = report.Zones.Count(zone => zone.Status == "Excluded"),
            BoundariesTotal = report.Boundaries.Count,
            BoundariesVerified = report.Boundaries.Count(boundary => boundary.Status == "Calculated"),
            UnresolvedIssues = report.Issues.Count(issue => !issue.IsResolved),
            TransmissionW = HeatLossReportTotals.Sum(report.Zones.Select(zone => zone.TransmissionW)),
            VentilationW = HeatLossReportTotals.Sum(report.Zones.Select(zone => zone.VentilationW)),
            InfiltrationW = HeatLossReportTotals.Sum(report.Zones.Select(zone => zone.InfiltrationW)),
            MaterialsW = HeatLossReportTotals.Sum(report.Zones.Select(zone => zone.MaterialsW)),
            GainsW = HeatLossReportTotals.Sum(report.Zones.Select(zone => zone.GainsW)),
            LocalHeatingW = HeatLossReportTotals.Sum(report.Zones.Select(zone => zone.LocalHeatingW)),
            VentilationSystemW = HeatLossReportTotals.Sum(report.Zones.Select(zone => zone.VentilationSystemW)),
            TotalDesignLoadW = HeatLossReportTotals.Sum(report.Zones.Select(zone => zone.TotalDesignLoadW)),
        };
        return report;
    }

    private static void AddIntegratedAirFlows(HeatLossReportSnapshot report, HeatLossIntegratedResult integrated)
    {
        foreach (var zone in integrated.Air.Zones)
        {
            foreach (var flow in zone.Flows)
            {
                report.AirFlows.Add(new HeatLossAirReport
                {
                    FlowId = flow.FlowId,
                    ZoneId = zone.ZoneId,
                    Kind = flow.Kind.ToString(),
                    FlowM3PerHour = flow.VolumeFlowM3PerHour,
                    HeatFlowW = flow.VentilationHeatW,
                    Source = nameof(Sp60AirBalanceCalculator),
                    Revision = integrated.Air.Sp60Revision,
                    Formula = flow.Formula,
                    Reason = flow.Reason,
                });
            }
            foreach (var path in zone.InfiltrationPaths)
            {
                report.AirFlows.Add(new HeatLossAirReport
                {
                    FlowId = path.PathId,
                    ZoneId = zone.ZoneId,
                    Kind = "Infiltration",
                    FlowM3PerHour = path.VolumeFlowM3PerHour,
                    HeatFlowW = path.HeatFlowW,
                    Source = nameof(Sp60AirBalanceCalculator),
                    Revision = integrated.Air.Sp60Revision,
                    Formula = path.Formula,
                    Reason = path.Reason,
                });
            }
        }
    }

    private static string BuildPreliminaryReason(AnalysisSnapshot snapshot, HeatLossResult losses)
    {
        if (snapshot.Summary.Cancelled)
            return "Расчёт отменён; результат не подтверждён.";
        if (losses.Errors.Count > 0)
            return "Есть блокирующие ошибки теплового расчёта.";
        if (snapshot.Summary.HasErrors)
            return "Снимок содержит блокирующие ошибки анализа.";
        return "Тепловой расчёт не подтверждён.";
    }

    private static string ZoneOrderKey(string zoneId, IReadOnlyDictionary<string, RoomExplication> rooms, IEnumerable<ConstructionRow> rows)
    {
        if (rooms.TryGetValue(zoneId, out var room))
            return room.LevelName + "|" + room.Number + "|" + room.Name;
        var row = rows.FirstOrDefault(item => item.RoomInstanceId == zoneId);
        return row == null ? zoneId : row.LevelName + "|" + row.RoomNumber + "|" + row.RoomName;
    }

    private static double? Value(IReadOnlyDictionary<string, double> values, string zoneId)
    {
        return values != null && values.TryGetValue(zoneId, out var value) ? value : (double?)null;
    }

    private static string Number(double? value) => value?.ToString("R", CultureInfo.InvariantCulture);

    private static string Hash<T>(T value)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value));
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", string.Empty).ToLowerInvariant();
    }
}

public static class HeatLossZoneFingerprint
{
    public static string Compute(RoomExplication room)
    {
        if (room == null)
            return null;
        var value = string.Join("|", room.SpaceId, Number(room.RoomArea), Number(room.Volume), Number(room.Temperature), Number(room.Ventilation),
            room.IsVentilationConfirmed, room.VentilationSource, room.VentilationRevision);
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-", string.Empty).ToLowerInvariant();
    }

    private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);
    private static string Number(double? value) => value?.ToString("R", CultureInfo.InvariantCulture) ?? "<null>";
}
