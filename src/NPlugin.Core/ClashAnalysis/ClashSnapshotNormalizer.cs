using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using NPlugin.Core.Coordination;

namespace NPlugin.Core.ClashAnalysis;

public static class ClashSnapshotNormalizer
{
    public static List<AnalyticalResult> Normalize(ClashRunSnapshot source, CoordinationTask configuration, ClashAnalysisProfile profile,
        CancellationToken cancellationToken = default)
    {
        if (source == null) throw new ArgumentNullException(nameof(source));
        if (configuration == null) throw new ArgumentNullException(nameof(configuration));
        var tests = configuration.Tests.ToDictionary(test => test.TestId, test => test, StringComparer.Ordinal);
        var results = new List<AnalyticalResult>();
        foreach (var item in source.Results.OrderBy(result => result.TestId, StringComparer.Ordinal).ThenBy(result => result.ResultId, StringComparer.Ordinal))
        {
            if (results.Count % 500 == 0) cancellationToken.ThrowIfCancellationRequested();
            var copy = Json.Deserialize<ClashResultRecord>(Json.Serialize(item));
            tests.TryGetValue(item.TestId, out var test);
            var tolerance = test?.Tolerance ?? configuration.DefaultHardTolerance ?? LinearTolerance.FromMillimeters(0);
            var record = new ClashRecord
            {
                Source = copy,
                ElementA = Element(item, item.ElementA, item.GroupingValuesA, configuration, "A"),
                ElementB = Element(item, item.ElementB, item.GroupingValuesB, configuration, "B"),
                ToleranceMillimeters = tolerance.ToMillimeters(),
                SourceToleranceUnit = "m",
                PointMillimeters = Point(item.Point),
            };
            record.Opening = Opening(record, item.GroupingValuesA, item.GroupingValuesB);
            record.HasVerifiedSolidGeometry = Bool(Value(item.GroupingValuesA, "analysis:VerifiedSolidGeometry")) == true &&
                                              Bool(Value(item.GroupingValuesB, "analysis:VerifiedSolidGeometry")) == true;
            record.HasCompleteNeighborGeometry = Bool(Value(item.GroupingValuesA, "analysis:CompleteNeighborGeometry")) == true;
            if (record.PointMillimeters == null) record.DataWarnings.Add("Точка коллизии отсутствует или содержит некорректные координаты.");
            if (test == null) record.DataWarnings.Add("Допуск взят из DefaultHardTolerance: исходный PlannedClashTest не найден.");
            results.Add(new AnalyticalResult
            {
                ResultId = item.ResultId,
                Record = record,
                NativeStatusBefore = item.Status,
                NativeStatusAfter = item.Status,
            });
        }
        return results;
    }

    private static ClashElementAnalysis Element(ClashResultRecord result, ClashElementIdentity identity,
        Dictionary<string, string> values, CoordinationTask configuration, string side)
    {
        identity = identity ?? new ClashElementIdentity();
        values = values ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var model = configuration.Models.FirstOrDefault(item => item.Selected &&
            (item.ModelId == identity.ModelId || item.RepresentationId == identity.ModelId));
        var element = new ClashElementAnalysis
        {
            Identity = Json.Deserialize<ClashElementIdentity>(Json.Serialize(identity)),
            LinkInstancePath = identity.LinkInstancePath != null && identity.LinkInstancePath.Count > 0 ? identity.LinkInstancePath.ToList() :
                string.IsNullOrWhiteSpace(identity.LinkInstanceId) ? new List<string>() : new List<string> { identity.LinkInstanceId },
            Category = Value(values, "builtin:Category"),
            Discipline = model?.SectionCode ?? "",
            SourceSection = model?.SectionCode ?? "",
            System = Value(values, "builtin:System"),
            Level = Value(values, "builtin:Level"),
            Zone = Value(values, "builtin:Zone"),
            FamilyAndType = Value(values, "analysis:FamilyAndType"),
            IfcGuid = Value(values, "analysis:IfcGuid"),
            IsPinned = Bool(Value(values, "analysis:Pinned")),
            IsHosted = Bool(Value(values, "analysis:Hosted")),
            HasConnectorTopology = Bool(Value(values, "analysis:ConnectorTopology")),
            IsGravityFlow = Bool(Value(values, "analysis:GravityFlow")),
            ExplicitMobility = Value(values, "analysis:Mobility"),
            OuterWidthMillimeters = Number(Value(values, "analysis:OuterWidthMm")),
            OuterHeightMillimeters = Number(Value(values, "analysis:OuterHeightMm")),
            OuterDiameterMillimeters = Number(Value(values, "analysis:OuterDiameterMm")),
        };
        if (model == null) element.DataWarnings.Add("ModelId не сопоставлен с исходным шаблоном; раздел и дисциплина неизвестны.");
        if (string.IsNullOrWhiteSpace(element.Category)) element.DataWarnings.Add("Категория не извлечена из сохранённых свойств NWC.");
        if (string.IsNullOrWhiteSpace(element.System)) element.DataWarnings.Add("Система не извлечена; весь раздел ВК не считается самотёчным.");
        if (!element.HasConnectorTopology.HasValue) element.DataWarnings.Add("Read-only sidecar топологии Revit отсутствует.");
        element.SourceQuality["identity"] = !string.IsNullOrWhiteSpace(identity.UniqueId) && !string.IsNullOrWhiteSpace(identity.ModelId) ? "VerifiedSnapshot" :
            !string.IsNullOrWhiteSpace(identity.StableItemGuid) && identity.StableItemGuid != Guid.Empty.ToString() && !string.IsNullOrWhiteSpace(identity.ModelId) ? "NativeInstanceGuid" :
            !string.IsNullOrWhiteSpace(identity.InstancePath) && !string.IsNullOrWhiteSpace(identity.ModelId) ? "NativePathOnly" : "Incomplete";
        element.SourceQuality["properties"] = values.Count == 0 ? "Missing" : "NavisworksSnapshot";
        element.SourceQuality["connectors"] = element.HasConnectorTopology.HasValue ? "RevitSidecar" : "Missing";
        return element;
    }

    private static OpeningEvidence Opening(ClashRecord record, Dictionary<string, string> a, Dictionary<string, string> b)
    {
        var expected = Bool(Value(a, "analysis:OpeningExpected")) == true || Bool(Value(b, "analysis:OpeningExpected")) == true;
        var reference = First(Value(a, "analysis:OpeningReference"), Value(b, "analysis:OpeningReference"));
        var hostA = Bool(Value(a, "analysis:OpeningExpected")) == true;
        return new OpeningEvidence
        {
            IsExpected = expected,
            Reference = reference,
            IsApprovedByResponsibleDiscipline = Bool(First(Value(a, "analysis:OpeningApproved"), Value(b, "analysis:OpeningApproved"))) == true,
            ResponsibleDiscipline = First(Value(a, "analysis:OpeningDiscipline"), Value(b, "analysis:OpeningDiscipline")),
            HostStableKey = expected ? (hostA ? record.ElementA.StableKey() : record.ElementB.StableKey()) : "",
            RequiredWidthMillimeters = Number(First(Value(a, "analysis:OpeningWidthMm"), Value(b, "analysis:OpeningWidthMm"))),
            RequiredHeightMillimeters = Number(First(Value(a, "analysis:OpeningHeightMm"), Value(b, "analysis:OpeningHeightMm"))),
        };
    }

    private static ClashPointMillimeters Point(ClashPointMeters point)
    {
        if (point == null || !Finite(point.X) || !Finite(point.Y) || !Finite(point.Z)) return null;
        return new ClashPointMillimeters { X = point.X * 1000, Y = point.Y * 1000, Z = point.Z * 1000 };
    }

    private static string Value(Dictionary<string, string> values, string key) =>
        values != null && values.TryGetValue(key, out var value) ? (value ?? "").Trim() : "";

    private static string First(string left, string right) => !string.IsNullOrWhiteSpace(left) ? left : right ?? "";

    private static bool? Bool(string value)
    {
        if (bool.TryParse(value, out var parsed)) return parsed;
        if (value == "1") return true;
        if (value == "0") return false;
        return null;
    }

    private static double? Number(string value)
    {
        if (double.TryParse((value ?? "").Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && Finite(parsed)) return parsed;
        return null;
    }

    private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
}
