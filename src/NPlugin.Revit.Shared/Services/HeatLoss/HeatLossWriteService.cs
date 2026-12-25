using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.UI;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Reporting;
using NPlugin.Core.HeatLoss.Settings;
using NPlugin.Infrastructure;

namespace NPlugin.Services;

public sealed class HeatLossWriteResult
{
    public bool Applied { get; set; }
    public int WrittenCount { get; set; }
    public string Message { get; set; }
}

public sealed class HeatLossWriteService
{
    public const string HeatingLoadParameterName = "NPlugin_Расчётная нагрузка отопления";

    private readonly HeatLossProfile _profile;
    private readonly SessionLog _log;

    public HeatLossWriteService(HeatLossProfile profile, SessionLog log)
    {
        _profile = profile;
        _log = log;
    }

    public HeatLossWritePreview Preview(UIApplication ui, HeatLossReportSnapshot report)
    {
        var document = ui?.ActiveUIDocument?.Document;
        if (document == null)
            return new HeatLossWritePreview { Issues = new List<string> { "NoActiveDocument" }, InputRevision = report?.InputRevision };
        var states = (report?.Zones ?? new List<HeatLossZoneReport>()).Select(zone => ReadState(document, zone)).ToList();
        var preview = HeatLossWritePlanner.Create(report, states);
        var documentId = document.ProjectInformation?.UniqueId;
        if (!string.IsNullOrEmpty(report?.DocumentUniqueId) && !string.Equals(report.DocumentUniqueId, documentId, StringComparison.Ordinal))
            preview.Issues.Add("DifferentDocument");
        if (ProfileChanged(report))
            preview.Issues.Add("StaleCalculationProfile");
        return preview;
    }

    public string FormatPreview(HeatLossWritePreview preview)
    {
        var builder = new StringBuilder();
        builder.AppendLine("Параметр: " + HeatingLoadParameterName);
        builder.AppendLine("Ревизия: " + (preview.InputRevision ?? "—"));
        foreach (var issue in preview.Issues)
            builder.AppendLine("Блокировка: " + issue);
        foreach (var item in preview.Items)
        {
            builder.Append(item.Number ?? "?").Append(" «").Append(item.Name ?? string.Empty).Append("» — ");
            builder.Append(item.HeatingLoadW?.ToString("0.###", CultureInfo.InvariantCulture) ?? "—").Append(" Вт");
            if (!item.IsIncluded)
                builder.Append(" — исключено");
            if (item.Issues.Count > 0)
                builder.Append(" — ").Append(string.Join(", ", item.Issues));
            builder.AppendLine();
        }
        return builder.ToString();
    }

    public HeatLossWriteResult Apply(UIApplication ui, HeatLossReportSnapshot report)
    {
        var preview = Preview(ui, report);
        if (!preview.CanApply)
        {
            var blocked = FormatPreview(preview);
            _log.Warn("Запись тепловой нагрузки заблокирована. " + blocked);
            return new HeatLossWriteResult { Message = blocked };
        }

        var document = ui.ActiveUIDocument.Document;
        var operations = preview.Items.Where(item => item.IsIncluded).Select(item => new
        {
            Item = item,
            Space = document.GetElement(item.ZoneId) as Space,
            Parameter = (document.GetElement(item.ZoneId) as Space)?.LookupParameter(HeatingLoadParameterName),
        }).ToList();
        using (var transaction = new Transaction(document, "N Plugin — запись расчётной нагрузки отопления"))
        {
            try
            {
                transaction.Start();
                foreach (var operation in operations)
                {
                    if (operation.Space == null || operation.Parameter == null)
                        throw new InvalidOperationException("Space или параметр стал недоступен: " + operation.Item.ZoneId);
                    ParamValue.WriteDouble(operation.Parameter, operation.Item.HeatingLoadW.Value);
                    if (!ParamValue.TryReadDouble(operation.Parameter, SpecTypeId.HvacPower, out var actual)
                        || Math.Abs(actual - operation.Item.HeatingLoadW.Value) > Math.Max(0.000001, Math.Abs(operation.Item.HeatingLoadW.Value) * 0.000000001))
                    {
                        throw new InvalidOperationException("Контрольное чтение не совпало: " + operation.Item.ZoneId);
                    }
                }
                var commitStatus = transaction.Commit();
                if (commitStatus != TransactionStatus.Committed)
                    throw new InvalidOperationException("Транзакция не подтверждена: " + commitStatus);
            }
            catch (Exception exception)
            {
                string message;
                if (transaction.GetStatus() == TransactionStatus.Started)
                {
                    transaction.RollBack();
                    message = "Запись отменена, транзакция откачена: " + exception.Message;
                }
                else
                {
                    message = "Ошибка подтверждения транзакции записи: " + exception.Message;
                }
                _log.Warn(message);
                return new HeatLossWriteResult { Message = message };
            }
        }

        var applied = "Записана расчётная нагрузка отопления: " + operations.Count + " пространств, ревизия " + preview.InputRevision;
        _log.AppliedOperations.Add(applied);
        return new HeatLossWriteResult { Applied = true, WrittenCount = operations.Count, Message = applied };
    }

    private bool ProfileChanged(HeatLossReportSnapshot report)
    {
        if (report == null)
            return false;
        if (!string.Equals(report.ProfileRevision, _profile.GetRevision(), StringComparison.Ordinal) || !Nullable.Equals(report.OutdoorTemperatureC, _profile.DesignTOut) || !Nullable.Equals(report.DeltaThresholdK, _profile.DeltaThreshold))
            return true;
        var current = _profile.TypeThermal ?? new Dictionary<string, TypeThermalProps>();
        if (current.Count != (report.ThermalTypes?.Count ?? 0))
            return true;
        foreach (var pair in current)
        {
            var previous = report.ThermalTypes.FirstOrDefault(type => type.TypeCode == pair.Key);
            if (previous == null || previous.ResistanceM2KW != pair.Value.R || previous.PositionCoefficient != pair.Value.N
                || !string.Equals(previous.DoorAllowanceKey, pair.Value.Door, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private HeatLossWriteZoneState ReadState(Document document, HeatLossZoneReport zone)
    {
        var space = string.IsNullOrEmpty(zone.ZoneId) ? null : document.GetElement(zone.ZoneId) as Space;
        if (space == null)
            return new HeatLossWriteZoneState { ZoneId = zone.ZoneId };
        var parameter = space.LookupParameter(HeatingLoadParameterName);
        return new HeatLossWriteZoneState
        {
            ZoneId = zone.ZoneId,
            SpaceExists = true,
            SourceFingerprint = Fingerprint(space),
            ParameterExists = parameter != null,
            ParameterIsNumeric = parameter?.StorageType == StorageType.Double,
            ParameterIsPower = parameter?.Definition?.GetDataType() == SpecTypeId.HvacPower,
            ParameterIsReadOnly = parameter?.IsReadOnly == true,
        };
    }

    private string Fingerprint(Space space)
    {
        try
        {
            double? temperature = null;
            var temperatureParameter = space.LookupParameter(_profile.Mapping.TemperatureParam);
            if (temperatureParameter != null && ParamValue.TryReadDouble(temperatureParameter, SpecTypeId.HvacTemperature, out var readTemperature))
                temperature = readTemperature;
            var ventilation = 0.0;
            double readVentilation = 0.0;
            var ventilationParameter = space.LookupParameter(_profile.Mapping.VentilationParam);
            var ventilationConfirmed = ventilationParameter != null && ParamValue.TryReadDouble(ventilationParameter, SpecTypeId.AirFlow, out readVentilation);
            if (ventilationConfirmed)
                ventilation = readVentilation;
            return HeatLossZoneFingerprint.Compute(new RoomExplication
            {
                SpaceId = space.UniqueId,
                RoomArea = space.Area * 0.09290304,
                Volume = space.Volume * 0.028316846592,
                Temperature = temperature,
                Ventilation = ventilation,
                IsVentilationConfirmed = ventilationConfirmed,
                VentilationSource = ventilationConfirmed ? "Space." + _profile.Mapping.VentilationParam : null,
                VentilationRevision = ventilationConfirmed ? "model:" + space.UniqueId : null,
            });
        }
        catch
        {
            return null;
        }
    }
}
