using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NPlugin.Core.HeatLoss.Domain;

namespace NPlugin.Core.HeatLoss.Rules;

/// <summary>Физический участок ограждения до отображаемой группировки.</summary>
public class ConstructionSegment
{
    public string LevelName { get; set; }
    public string RoomNumber { get; set; }
    public string RoomName { get; set; }
    public string TypeCode { get; set; }
    public Rumb? Orientation { get; set; }
    public double A { get; set; }
    public double B { get; set; }
    public double? FOverride { get; set; }
    public string SourceId { get; set; }
    public string RoomInstanceId { get; set; }
    public string ConstructionName { get; set; }
    public string ClassName { get; set; }
    public string FamilyType { get; set; }
    public string SourceElementId { get; set; }
    public string BoundaryId { get; set; }
    public BoundaryEnvironment? BoundaryEnvironment { get; set; }
    public ThermalRegime AdjacentRegime { get; set; } = ThermalRegime.Unknown;
    public string AdjacentZoneId { get; set; }
    public double? AdjacentTemperature { get; set; }
    public double? RoomTemperature { get; set; }

    public ConstructionSegment Clone() => (ConstructionSegment)MemberwiseClone();
}

public class AggregationResult
{
    public List<ConstructionRow> Rows = new List<ConstructionRow>();
    public List<string> Warnings = new List<string>();
}

/// <summary>Физические строки для расчёта отделены от группировки для просмотра и печати.</summary>
public static class ResultsAggregator
{
    public const double SizeTolerance = 0.001;

    public static AggregationResult Aggregate(IEnumerable<ConstructionSegment> segments)
    {
        var result = new AggregationResult();
        var instances = new Dictionary<string, List<ConstructionSegment>>(StringComparer.OrdinalIgnoreCase);
        foreach (var segment in segments ?? Enumerable.Empty<ConstructionSegment>())
        {
            var key = segment.RoomInstanceId ?? (segment.LevelName + "|" + segment.RoomNumber);
            if (!instances.TryGetValue(key, out var list))
                instances[key] = list = new List<ConstructionSegment>();
            list.Add(segment);
        }

        var roomRows = new Dictionary<string, List<ConstructionRow>>(StringComparer.OrdinalIgnoreCase);
        var roomSignatures = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in instances)
        {
            var rows = AggregateInstance(pair.Value);
            roomRows[pair.Key] = rows;
            roomSignatures[pair.Key] = SignatureOf(rows);
        }

        var groups = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in roomSignatures)
        {
            if (!groups.TryGetValue(pair.Value, out var members))
                groups[pair.Value] = members = new List<string>();
            members.Add(pair.Key);
        }

        foreach (var group in groups)
        {
            var representative = roomRows[group.Value[0]];
            var groupSize = group.Value.Count;
            var numbers = group.Value.Select(member => roomRows[member].Count > 0 ? roomRows[member][0].RoomNumber ?? "" : "")
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var template in representative)
            {
                result.Rows.Add(Copy(template, template.RoomNumber, groupSize == 1 ? group.Value[0] : null,
                    template.F * groupSize, template.Count * groupSize, group.Value));
                if (numbers.Count > 1)
                    result.Rows[result.Rows.Count - 1].RoomNumber = numbers[0] + " (и ещё " + (groupSize - 1) + " пом.)";
            }
        }

        var numbersToSignatures = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in roomSignatures)
        {
            var number = roomRows[pair.Key].Count > 0 ? roomRows[pair.Key][0].RoomNumber ?? "" : "";
            if (!numbersToSignatures.TryGetValue(number, out var set))
                numbersToSignatures[number] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            set.Add(pair.Value);
        }
        foreach (var pair in numbersToSignatures.Where(pair => pair.Value.Count > 1))
            result.Warnings.Add("Помещение №" + pair.Key + ": " + pair.Value.Count + " разных набора конструкций — разбиты на отдельные строки.");

        result.Rows.Sort(CompareRows);
        return result;
    }

    /// <summary>Каждый сегмент остаётся отдельной границей с фактической площадью и SpaceId.</summary>
    public static List<ConstructionRow> PhysicalRows(IEnumerable<ConstructionSegment> segments)
    {
        var result = new List<ConstructionRow>();
        var index = 0;
        foreach (var segment in segments ?? Enumerable.Empty<ConstructionSegment>())
        {
            var row = CreateRow(segment);
            row.BoundaryId = segment.BoundaryId ?? segment.SourceId ?? segment.SourceElementId ?? "boundary:" + index;
            if (result.Any(existing => existing.BoundaryId == row.BoundaryId))
                row.BoundaryId += ":" + index;
            result.Add(row);
            index++;
        }
        result.Sort(CompareRows);
        return result;
    }

    private static List<ConstructionRow> AggregateInstance(List<ConstructionSegment> segments)
    {
        var groups = new Dictionary<RowKey, ConstructionRow>();
        foreach (var segment in segments)
        {
            var key = new RowKey(segment);
            if (groups.TryGetValue(key, out var row))
            {
                row.Count++;
                row.F += ActualArea(segment);
            }
            else
            {
                groups[key] = CreateRow(segment);
            }
        }

        var rows = new List<ConstructionRow>(groups.Values);
        rows.Sort(CompareRows);
        return rows;
    }

    private static ConstructionRow CreateRow(ConstructionSegment segment)
    {
        return new ConstructionRow
        {
            LevelName = segment.LevelName,
            RoomNumber = segment.RoomNumber,
            RoomName = segment.RoomName,
            TypeCode = segment.TypeCode,
            Orientation = segment.Orientation,
            A = segment.A,
            B = segment.B,
            F = ActualArea(segment),
            ConstructionName = segment.ConstructionName,
            ClassName = segment.ClassName,
            FamilyType = segment.FamilyType,
            SourceElementId = segment.SourceElementId,
            RoomInstanceId = segment.RoomInstanceId,
            RoomInstanceIds = string.IsNullOrEmpty(segment.RoomInstanceId) ? new List<string>() : new List<string> { segment.RoomInstanceId },
            BoundaryId = segment.BoundaryId,
            BoundaryEnvironment = segment.BoundaryEnvironment,
            AdjacentRegime = segment.AdjacentRegime,
            AdjacentZoneId = segment.AdjacentZoneId,
            AdjacentTemperature = segment.AdjacentTemperature,
            RoomTemperature = segment.RoomTemperature,
            Count = 1,
        };
    }

    private static ConstructionRow Copy(
        ConstructionRow source,
        string number,
        string instanceId,
        double area,
        int count,
        IEnumerable<string> instanceIds)
    {
        return new ConstructionRow
        {
            LevelName = source.LevelName,
            RoomNumber = number,
            RoomName = source.RoomName,
            TypeCode = source.TypeCode,
            Orientation = source.Orientation,
            A = source.A,
            B = source.B,
            F = area,
            ConstructionName = source.ConstructionName,
            ClassName = source.ClassName,
            FamilyType = source.FamilyType,
            SourceElementId = source.SourceElementId,
            RoomInstanceId = instanceId,
            RoomInstanceIds = instanceIds.ToList(),
            BoundaryId = source.BoundaryId,
            BoundaryEnvironment = source.BoundaryEnvironment,
            AdjacentRegime = source.AdjacentRegime,
            AdjacentZoneId = source.AdjacentZoneId,
            AdjacentTemperature = source.AdjacentTemperature,
            RoomTemperature = source.RoomTemperature,
            Count = count,
        };
    }

    private static double ActualArea(ConstructionSegment segment) => segment.FOverride ?? segment.A * segment.B;

    private static string SignatureOf(List<ConstructionRow> rows)
    {
        var first = rows.FirstOrDefault();
        var parts = rows.Select(row => row.TypeCode + "|" + row.Orientation + "|" + Round3(row.A) + "|" + Round3(row.B)
            + "|" + Round3(row.F) + "|" + row.BoundaryEnvironment + "|" + row.AdjacentZoneId + "|" + Number(row.AdjacentTemperature))
            .OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToList();
        parts.Insert(0, "T=" + Number(first?.RoomTemperature));
        return string.Join(";", parts);
    }

    private static string Number(double? value) => value?.ToString("R", CultureInfo.InvariantCulture) ?? "";
    private static int CompareRows(ConstructionRow x, ConstructionRow y)
    {
        var byLevel = string.CompareOrdinal(x.LevelName, y.LevelName);
        if (byLevel != 0) return byLevel;
        var byRoom = CompareRoomNumbers(x.RoomNumber, y.RoomNumber);
        return byRoom != 0 ? byRoom : string.CompareOrdinal(x.TypeCode, y.TypeCode);
    }

    private static int CompareRoomNumbers(string a, string b)
    {
        var numericA = TryLeadingInt(a, out var numA);
        var numericB = TryLeadingInt(b, out var numB);
        if (numericA && numericB)
        {
            var byNumber = numA.CompareTo(numB);
            if (byNumber != 0) return byNumber;
        }
        return string.CompareOrdinal(a, b);
    }

    private static bool TryLeadingInt(string value, out int number)
    {
        number = 0;
        if (string.IsNullOrEmpty(value)) return false;
        var i = 0;
        while (i < value.Length && value[i] >= '0' && value[i] <= '9') i++;
        return i > 0 && int.TryParse(value.Substring(0, i), out number);
    }

    private static double Round3(double value) => Math.Round(value, 3);

    private struct RowKey : IEquatable<RowKey>
    {
        private readonly string _typeCode;
        private readonly Rumb? _orientation;
        private readonly long _aMilli;
        private readonly long _bMilli;
        private readonly BoundaryEnvironment? _environment;
        private readonly string _adjacentZoneId;
        private readonly double? _adjacentTemperature;

        public RowKey(ConstructionSegment segment)
        {
            _typeCode = segment.TypeCode ?? "";
            _orientation = segment.Orientation;
            _aMilli = (long)Math.Round(segment.A / SizeTolerance);
            _bMilli = (long)Math.Round(segment.B / SizeTolerance);
            _environment = segment.BoundaryEnvironment;
            _adjacentZoneId = segment.AdjacentZoneId;
            _adjacentTemperature = segment.AdjacentTemperature;
        }

        public bool Equals(RowKey other) => _typeCode == other._typeCode && _orientation == other._orientation
            && _aMilli == other._aMilli && _bMilli == other._bMilli && _environment == other._environment
            && _adjacentZoneId == other._adjacentZoneId && Nullable.Equals(_adjacentTemperature, other._adjacentTemperature);
        public override bool Equals(object obj) => obj is RowKey other && Equals(other);
        public override int GetHashCode()
        {
            unchecked
            {
                var hash = 17;
                hash = hash * 31 + (_typeCode?.GetHashCode() ?? 0);
                hash = hash * 31 + _orientation.GetHashCode();
                hash = hash * 31 + _aMilli.GetHashCode();
                hash = hash * 31 + _bMilli.GetHashCode();
                hash = hash * 31 + _environment.GetHashCode();
                hash = hash * 31 + (_adjacentZoneId?.GetHashCode() ?? 0);
                hash = hash * 31 + _adjacentTemperature.GetHashCode();
                return hash;
            }
        }
    }
}
