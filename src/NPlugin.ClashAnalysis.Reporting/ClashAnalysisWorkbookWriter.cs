using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using ClosedXML.Excel;
using NPlugin.Core.ClashAnalysis;

namespace NPlugin.ClashAnalysis.Reporting;

public static class ClashAnalysisWorkbookWriter
{
    public static string Write(ClashAnalysisSnapshot snapshot, string directory)
    {
        if (snapshot?.Manifest == null) throw new ArgumentNullException(nameof(snapshot));
        if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentNullException(nameof(directory));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "analysis.xlsx");
        var temporary = Path.Combine(directory, "analysis." + Guid.NewGuid().ToString("N") + ".tmp.xlsx");
        try
        {
            using (var workbook = new XLWorkbook())
            {
                Summary(workbook, snapshot);
                Results(workbook, "Активные", snapshot.Results.Where(ClashAnalysisReportWriter.IsActive));
                Results(workbook, "Согласованные", snapshot.Results.Where(ClashAnalysisReportWriter.IsAuthorizedException));
                Results(workbook, "Решённые", snapshot.Results.Where(ClashAnalysisReportWriter.IsVerifiedResolved));
                Candidates(workbook, snapshot);
                Openings(workbook, snapshot);
                Groups(workbook, snapshot);
                Warnings(workbook, snapshot);
                workbook.SaveAs(temporary);
            }
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
            return path;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static void Summary(XLWorkbook workbook, ClashAnalysisSnapshot snapshot)
    {
        var sheet = workbook.Worksheets.Add("Сводка");
        Header(sheet, "Показатель", "Значение");
        var manifest = snapshot.Manifest;
        var results = snapshot.Results;
        var candidates = results.SelectMany(item => item.Candidates).ToList();
        var rows = new[]
        {
            Row("ProjectId", manifest.ProjectId), Row("SourceRunId", manifest.SourceRunId), Row("AnalysisRunId", manifest.AnalysisRunId),
            Row("Профиль", manifest.AnalysisProfileId + " v" + manifest.AnalysisProfileVersion),
            Row("Feature schema", manifest.FeatureSchemaVersion), Row("ML", manifest.MlModelVersion ?? "Rule-only / Shadow"),
            Row("Состояние", manifest.State), Row("Неполный анализ", manifest.IsIncomplete), Row("Публикация разрешена", manifest.PublicationAllowed),
            Row("Исходных результатов", results.Count), Row("Активных", results.Count(ClashAnalysisReportWriter.IsActive)),
            Row("Согласованные исключения", results.Count(ClashAnalysisReportWriter.IsAuthorizedException)),
            Row("VerifiedResolved", results.Count(ClashAnalysisReportWriter.IsVerifiedResolved)),
            Row("Critical", results.Count(item => item.EffectiveSeverity == ClashSeverity.Critical)),
            Row("ActionableReal", results.Count(item => item.EffectiveClassification == ClashClassification.ActionableReal)),
            Row("SuspectedFalsePositive", results.Count(item => item.EffectiveClassification == ClashClassification.SuspectedFalsePositive)),
            Row("PlannedOpening", results.Count(item => item.EffectiveClassification == ClashClassification.PlannedOpening)),
            Row("Без решения", results.Count(item => item.Assessment.Disposition == ClashDisposition.NoFeasibleSolution)),
            Row("NeedsData", results.Count(item => item.Candidates.Any(candidate => candidate.GeometryValidation == ProposalValidation.NeedsData))),
            Row("VerifiedWithinSnapshot", candidates.Count(item => item.GeometryValidation == ProposalValidation.VerifiedWithinSnapshot)),
            Row("Execution handoff", candidates.Count(item => item.EligibleForExecutionHandoff)),
            Row("PendingSync", results.Count(item => item.Review.SynchronizationState == "PendingSync")),
            Row("Stale", results.Count(item => item.IsStale)), Row("Групп", snapshot.Groups.Count),
            Row("Source snapshot SHA-256", manifest.SourceSnapshotSha256), Row("NWF SHA-256", manifest.SourceNwfSha256),
            Row("Создан UTC", manifest.CreatedAtUtc), Row("Завершён UTC", manifest.CompletedAtUtc),
        };
        WriteRows(sheet, rows);
        Finish(sheet, 2, rows.Length);
    }

    private static void Results(XLWorkbook workbook, string name, IEnumerable<AnalyticalResult> source)
    {
        var sheet = workbook.Worksheets.Add(name);
        Header(sheet, "ResultId", "Группа", "TestId", "Тип теста", "Класс", "Срочность", "Метод", "Элемент A", "UniqueId A", "Model A",
            "Система A", "Элемент B", "UniqueId B", "Model B", "Система B", "Уровень", "Зона", "X мм", "Y мм", "Z мм",
            "Review", "Resolution", "Native до", "Native после", "Синхронизация", "Код причины", "Комментарий", "Доказательство",
            "Автор", "Решение UTC", "Scope", "Предупреждения");
        var row = 2;
        foreach (var result in source)
        {
            var record = result.Record;
            var a = record.ElementA;
            var b = record.ElementB;
            var review = result.Review;
            WriteRow(sheet, row++, result.ResultId, result.AnalyticalGroupId, record.Source.TestId, record.Source.Kind,
                result.EffectiveClassification, result.EffectiveSeverity, result.Assessment.Disposition,
                a.Identity?.DisplayName, a.Identity?.UniqueId, a.Identity?.ModelId, a.System,
                b.Identity?.DisplayName, b.Identity?.UniqueId, b.Identity?.ModelId, b.System,
                First(record.ElementA.Level, record.ElementB.Level), First(record.ElementA.Zone, record.ElementB.Zone),
                record.PointMillimeters?.X, record.PointMillimeters?.Y, record.PointMillimeters?.Z,
                review.State, review.Resolution, result.NativeStatusBefore, result.NativeStatusAfter, review.SynchronizationState,
                review.ReasonCode, review.Comment, review.EvidenceReference, review.Author, review.AtUtc, review.Scope,
                string.Join(" | ", record.DataWarnings.Concat(result.Assessment.Warnings).Concat(record.ElementA.DataWarnings).Concat(record.ElementB.DataWarnings).Distinct()));
        }
        Finish(sheet, 32, row - 2);
    }

    private static void Candidates(XLWorkbook workbook, ClashAnalysisSnapshot snapshot)
    {
        var sheet = workbook.Worksheets.Add("Кандидаты");
        Header(sheet, "ResultId", "CandidateId", "Выбран", "Тип", "Target UniqueId", "Target ModelId", "ΔX мм", "ΔY мм", "ΔZ мм",
            "Добавленная длина мм", "GeometryValidation", "Execution handoff", "Cost", "EngineeringRisk", "Fittings",
            "ConstraintChecks", "DisciplineChecks", "Причины отказа", "SourceRevisionHash");
        var row = 2;
        foreach (var result in snapshot.Results)
            foreach (var candidate in result.Candidates)
                WriteRow(sheet, row++, result.ResultId, candidate.CandidateId, result.Review.SelectedCandidateId == candidate.CandidateId,
                    candidate.Kind, candidate.Target?.UniqueId, candidate.Target?.ModelId,
                    candidate.Translation?.X, candidate.Translation?.Y, candidate.Translation?.Z, candidate.AddedLengthMillimeters,
                    candidate.GeometryValidation, candidate.EligibleForExecutionHandoff, candidate.Cost, candidate.EngineeringRisk,
                    string.Join(" | ", candidate.RequiredFittings),
                    string.Join(" | ", candidate.ConstraintChecks.Select(check => check.CheckId + "=" + check.State + ": " + check.Details)),
                    string.Join(" | ", candidate.RequiredDisciplineChecks), string.Join(" | ", candidate.RejectionReasons), candidate.SourceRevisionHash);
        Finish(sheet, 19, row - 2);
    }

    private static void Openings(XLWorkbook workbook, ClashAnalysisSnapshot snapshot)
    {
        var sheet = workbook.Worksheets.Add("Отверстия");
        Header(sheet, "ResultId", "CandidateId", "RequestId", "HostStableKey", "X мм", "Y мм", "Z мм", "Ширина мм", "Высота мм",
            "Статус", "Ответственная дисциплина", "Срок UTC", "Firestop review", "Доказательство");
        var row = 2;
        foreach (var result in snapshot.Results)
            foreach (var candidate in result.Candidates.Where(item => item.OpeningRequest != null))
            {
                var opening = candidate.OpeningRequest;
                WriteRow(sheet, row++, result.ResultId, candidate.CandidateId, opening.RequestId, opening.HostStableKey,
                    opening.Point?.X, opening.Point?.Y, opening.Point?.Z, opening.WidthMillimeters, opening.HeightMillimeters,
                    opening.Status, opening.ResponsibleDiscipline, opening.DueAtUtc, opening.RequiresFirestopReview, opening.EvidenceReference);
            }
        Finish(sheet, 14, row - 2);
    }

    private static void Groups(XLWorkbook workbook, ClashAnalysisSnapshot snapshot)
    {
        var sheet = workbook.Worksheets.Add("Группы");
        Header(sheet, "GroupId", "Название", "Тип", "ResultId", "Исходные группы", "Основания", "Ручное разбиение", "Изменена координатором");
        var row = 2;
        foreach (var group in snapshot.Groups)
            WriteRow(sheet, row++, group.GroupId, group.DisplayName, group.Kind, string.Join(", ", group.ResultIds),
                string.Join(", ", group.SourceGroupIds), string.Join(" | ", group.Reasons), group.RequiresManualSplit, group.IsManuallyEdited);
        Finish(sheet, 8, row - 2);
    }

    private static void Warnings(XLWorkbook workbook, ClashAnalysisSnapshot snapshot)
    {
        var sheet = workbook.Worksheets.Add("Предупреждения");
        Header(sheet, "ResultId", "Предупреждение");
        var row = 2;
        foreach (var warning in snapshot.Warnings) WriteRow(sheet, row++, "", warning);
        foreach (var result in snapshot.Results)
            foreach (var warning in result.Record.DataWarnings.Concat(result.Assessment.Warnings).Distinct())
                WriteRow(sheet, row++, result.ResultId, warning);
        Finish(sheet, 2, row - 2);
    }

    private static object[] Row(params object[] values) => values;

    private static void WriteRows(IXLWorksheet sheet, IEnumerable<object[]> rows)
    {
        var index = 2;
        foreach (var row in rows) WriteRow(sheet, index++, row);
    }

    private static void WriteRow(IXLWorksheet sheet, int row, params object[] values)
    {
        for (var index = 0; index < values.Length; index++) Set(sheet.Cell(row, index + 1), values[index]);
    }

    private static void Set(IXLCell cell, object value)
    {
        if (value == null) return;
        if (value is string text) cell.Value = text;
        else if (value is bool boolean) cell.Value = boolean;
        else if (value is int integer) cell.Value = integer;
        else if (value is long longInteger) cell.Value = longInteger;
        else if (value is double number) cell.Value = number;
        else if (value is float single) cell.Value = single;
        else if (value is DateTime date) cell.Value = date;
        else cell.Value = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
    }

    private static void Header(IXLWorksheet sheet, params string[] headers)
    {
        for (var index = 0; index < headers.Length; index++) sheet.Cell(1, index + 1).Value = headers[index];
        sheet.Row(1).Style.Font.Bold = true;
        sheet.Row(1).Style.Fill.BackgroundColor = XLColor.FromHtml("#DCE6F1");
        sheet.Row(1).Style.Alignment.WrapText = true;
    }

    private static void Finish(IXLWorksheet sheet, int columns, int rows)
    {
        sheet.SheetView.FreezeRows(1);
        sheet.Range(1, 1, Math.Max(1, rows + 1), columns).SetAutoFilter();
        sheet.Columns().Width = 18;
        sheet.Column(1).Width = 28;
    }

    private static string First(params string[] values) => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? "";
}
