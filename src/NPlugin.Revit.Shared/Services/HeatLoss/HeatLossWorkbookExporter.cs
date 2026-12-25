using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using ClosedXML.Excel;
using NPlugin.Core.HeatLoss.Reporting;

namespace NPlugin.Services;

public static class HeatLossWorkbookExporter
{
    public static void Export(HeatLossReportSnapshot report, string path, CancellationToken cancellationToken = default(CancellationToken), IProgress<string> progress = null)
    {
        if (report == null)
            throw new ArgumentNullException(nameof(report));
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Путь XLSX не задан.", nameof(path));

        using (var workbook = new XLWorkbook())
        {
            workbook.Properties.Title = "Расчёт тепловой нагрузки " + report.ReportId;
            workbook.Properties.Subject = report.Status == HeatLossReportStatus.Verified ? "Подтверждённый расчёт" : "Предварительный расчёт";
            cancellationToken.ThrowIfCancellationRequested();
            AddTable(workbook, "Сводка здания", report,
                new[] { "Показатель", "Значение", "Единица", "Источник" }, SummaryRows(report), cancellationToken);
            progress?.Report("Сводка здания");

            cancellationToken.ThrowIfCancellationRequested();
            AddTable(workbook, "Помещения", report,
                new[] { "SpaceId", "Этаж", "Номер", "Название", "Статус", "Площадь, м²", "Объём, м³", "T внутр., °C", "Расход, м³/ч", "Qtrans, Вт", "Qvent, Вт", "Qinf, Вт", "Qmaterials, Вт", "Qgains, Вт", "Отопление, Вт", "Системы вентиляции, Вт", "Итого, Вт" },
                report.Zones.Select(zone => new object[]
                {
                    zone.ZoneId, zone.LevelName, zone.Number, zone.Name, zone.Status, zone.FloorAreaM2, zone.VolumeM3,
                    zone.TemperatureC, zone.VentilationM3PerHour, zone.TransmissionW, zone.VentilationW, zone.InfiltrationW,
                    zone.MaterialsW, zone.GainsW, zone.LocalHeatingW, zone.VentilationSystemW, zone.TotalDesignLoadW,
                }), cancellationToken);
            progress?.Report("Помещения");

            cancellationToken.ThrowIfCancellationRequested();
            AddTable(workbook, "Ограждения", report,
                new[] { "BoundaryId", "ZoneId", "AdjacentZoneId", "SourceElementId", "LinkInstanceId", "Тип", "Тип АР", "Среда", "Режим соседа", "Gross, м²", "Net, м²", "Rпр, м²·К/Вт", "ΔT, К", "Q, Вт", "Формула", "Источник R", "Ревизия R", "Статус" },
                report.Boundaries.Select(boundary => new object[]
                {
                    boundary.BoundaryId, boundary.ZoneId, boundary.AdjacentZoneId, boundary.SourceElementId, boundary.LinkInstanceId,
                    boundary.TypeCode, boundary.FamilyType, boundary.Environment, boundary.AdjacentRegime, boundary.GrossAreaM2,
                    boundary.NetAreaM2, boundary.ResistanceM2KW, boundary.TemperatureDifferenceK, boundary.HeatFlowW,
                    boundary.Formula, boundary.ThermalSource, boundary.ThermalRevision, boundary.Status,
                }), cancellationToken);
            progress?.Report("Ограждения");
            if (report.PhysicalBoundaries?.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                AddTable(workbook, "Физические границы", report,
                    new[] { "BoundaryId", "ZoneAId", "ZoneBId", "Источник", "Экземпляр связи", "Тип", "Среда", "Грань", "Gross, м²", "Проёмы, м²", "Net, м²", "Заполнения, м²", "Незаполнено, м²", "Диагностика", "Сообщение", "Основание классификации", "Ревизия геометрии", "Данные грунта", "Зоны Г.7, м²" },
                    report.PhysicalBoundaries.Select(boundary => new object[]
                    {
                        boundary.PhysicalBoundaryId, boundary.ZoneAId, boundary.ZoneBId, boundary.SourceElementId, boundary.LinkInstanceId,
                        boundary.ConstructionTypeCode, boundary.Environment.ToString(), boundary.FaceKind.ToString(), boundary.GrossAreaM2,
                        boundary.OpeningUnionAreaM2, boundary.OpaqueNetAreaM2, boundary.FillingAreaM2, boundary.UnfilledOpeningAreaM2,
                        boundary.DiagnosticCode.ToString(), boundary.DiagnosticMessage, boundary.ClassificationEvidence, boundary.GeometryRevision,
                        boundary.GroundGeometry?.Source, boundary.GroundGeometry == null ? null : string.Join("; ", boundary.GroundGeometry.Zones.Select(zone => zone.Zone + "=" + zone.AreaM2.ToString("0.###", CultureInfo.InvariantCulture))),
                    }), cancellationToken);
                progress?.Report("Физические границы");
            }

            cancellationToken.ThrowIfCancellationRequested();
            AddTable(workbook, "Вентиляция и инфильтрация", report,
                new[] { "FlowId", "SpaceId", "Вид", "Расход, м³/ч", "Q, Вт", "Источник" },
                report.AirFlows.Select(flow => new object[] { flow.FlowId, flow.ZoneId, flow.Kind, flow.FlowM3PerHour, flow.HeatFlowW, flow.Source }), cancellationToken);
            progress?.Report("Вентиляция и инфильтрация");

            cancellationToken.ThrowIfCancellationRequested();
            AddTable(workbook, "Теплотехнические типы", report,
                new[] { "Код", "Rпр, м²·К/Вт", "n", "Добавка двери", "Источник", "Ревизия", "Подтверждено" },
                report.ThermalTypes.Select(type => new object[] { type.TypeCode, type.ResistanceM2KW, type.PositionCoefficient, type.DoorAllowanceKey, type.Source, type.Revision, type.IsConfirmed }), cancellationToken);
            progress?.Report("Теплотехнические типы");

            cancellationToken.ThrowIfCancellationRequested();
            AddTable(workbook, "Ошибки и исключения", report,
                new[] { "IssueId", "Код", "SpaceId", "BoundaryId", "ElementId", "Описание", "Решено", "Блокирует" },
                report.Issues.Select(issue => new object[] { issue.IssueId, issue.Code, issue.ZoneId, issue.BoundaryId, issue.ElementId, issue.Message, issue.IsResolved, issue.IsBlocking }), cancellationToken);
            progress?.Report("Ошибки и исключения");

            cancellationToken.ThrowIfCancellationRequested();
            AddTable(workbook, "Исходные данные", report,
                new[] { "Ключ", "Значение", "Единица", "Источник", "Ревизия", "Подтверждено" },
                report.Inputs.Select(input => new object[] { input.Key, input.Value, input.Unit, input.Source, input.Revision, input.IsConfirmed }), cancellationToken);
            progress?.Report("Исходные данные");

            cancellationToken.ThrowIfCancellationRequested();
            workbook.SaveAs(path);
        }
    }

    private static IEnumerable<object[]> SummaryRows(HeatLossReportSnapshot report)
    {
        yield return Row("ReportId", report.ReportId, null, "HeatLossReportSnapshot");
        yield return Row("Статус", report.Status == HeatLossReportStatus.Verified ? "ПОДТВЕРЖДЁН" : "ПРЕДВАРИТЕЛЬНЫЙ — " + report.PreliminaryReason, null, "HeatLossResult");
        yield return Row("Создан UTC", report.CreatedUtc.ToString("O", CultureInfo.InvariantCulture), null, "AnalysisSnapshot");
        yield return Row("Ревизия входа", report.InputRevision, null, "SHA-256");
        yield return Row("Ревизия геометрии", report.GeometryRevision, null, "SHA-256");
        yield return Row("Нормативный профиль", report.NormativeProfile, null, "HeatLossProfile");
        yield return Row("Ревизия профиля", report.ProfileRevision, null, "HeatLossProfile");
        yield return Row("Наружная температура", report.OutdoorTemperatureC, "°C", report.ClimateSource);
        yield return Row("Порог внутреннего ΔT", report.DeltaThresholdK, "K", "HeatLossProfile");
        yield return Row("Источник климата", report.ClimateSource, null, "HeatLossProfile");
        yield return Row("Ревизия климата", report.ClimateRevision, null, "HeatLossProfile");
        yield return Row("Помещений всего", report.Building.ZonesTotal, "шт.", "Zones");
        yield return Row("Помещений подтверждено", report.Building.ZonesVerified, "шт.", "Zones");
        yield return Row("Помещений исключено", report.Building.ZonesExcluded, "шт.", "Zones");
        yield return Row("Ограждений всего", report.Building.BoundariesTotal, "шт.", "Boundaries");
        yield return Row("Ограждений рассчитано", report.Building.BoundariesVerified, "шт.", "Boundaries");
        yield return Row("Нерешённые проблемы", report.Building.UnresolvedIssues, "шт.", "Issues");
        yield return Row("Qtrans", report.Building.TransmissionW, "Вт", "Zones");
        yield return Row("Qvent", report.Building.VentilationW, "Вт", "Zones");
        yield return Row("Qinf", report.Building.InfiltrationW, "Вт", "Zones");
        yield return Row("Qmaterials", report.Building.MaterialsW, "Вт", "Zones");
        yield return Row("Qgains", report.Building.GainsW, "Вт", "Zones");
        yield return Row("Отопление помещений", report.Building.LocalHeatingW, "Вт", "Zones");
        yield return Row("Системы вентиляции", report.Building.VentilationSystemW, "Вт", "Zones");
        yield return Row("Суммарная проектная нагрузка", report.Building.TotalDesignLoadW, "Вт", "Zones");
    }

    private static object[] Row(string key, object value, string unit, string source) => new[] { key, value, unit, source };

    private static void AddTable(XLWorkbook workbook, string name, HeatLossReportSnapshot report, IReadOnlyList<string> headers, IEnumerable<object[]> rows, CancellationToken cancellationToken)
    {
        var sheet = workbook.Worksheets.Add(name);
        sheet.Cell(1, 1).Value = "Статус";
        sheet.Cell(1, 2).Value = report.Status == HeatLossReportStatus.Verified ? "ПОДТВЕРЖДЁН" : "ПРЕДВАРИТЕЛЬНЫЙ";
        sheet.Cell(2, 1).Value = "Ревизия входа";
        sheet.Cell(2, 2).Value = report.InputRevision;
        sheet.Cell(3, 1).Value = "Нормативный профиль";
        sheet.Cell(3, 2).Value = report.NormativeProfile;
        sheet.Row(1).Style.Font.Bold = true;
        if (report.Status != HeatLossReportStatus.Verified)
            sheet.Row(1).Style.Font.FontColor = XLColor.Red;

        WriteRow(sheet, 5, headers.Cast<object>().ToArray());
        var rowIndex = 6;
        foreach (var row in rows ?? Enumerable.Empty<object[]>())
        {
            if ((rowIndex & 127) == 0) cancellationToken.ThrowIfCancellationRequested();
            WriteRow(sheet, rowIndex, row);
            rowIndex++;
        }
        sheet.Row(5).Style.Font.Bold = true;
        sheet.Range(5, 1, Math.Max(5, rowIndex - 1), headers.Count).SetAutoFilter();
        sheet.SheetView.FreezeRows(5);
        cancellationToken.ThrowIfCancellationRequested();
        sheet.Columns(1, headers.Count).AdjustToContents(5, Math.Min(205, Math.Max(5, rowIndex - 1)));
        foreach (var column in sheet.Columns(1, headers.Count)) column.Width = Math.Min(60.0, Math.Max(12.0, column.Width));
    }

    private static void WriteRow(IXLWorksheet sheet, int rowIndex, IReadOnlyList<object> values)
    {
        for (var index = 0; index < values.Count; index++)
        {
            var value = values[index];
            var cell = sheet.Cell(rowIndex, index + 1);
            if (value == null)
                cell.Clear();
            else
                cell.Value = ClosedXML.Excel.XLCellValue.FromObject(value);
            if (value is double)
                cell.Style.NumberFormat.Format = "0.###";
        }
    }
}
