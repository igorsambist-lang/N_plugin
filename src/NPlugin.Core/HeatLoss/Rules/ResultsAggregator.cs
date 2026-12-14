using System;
using System.Collections.Generic;
using NPlugin.Core.HeatLoss.Domain;

namespace NPlugin.Core.HeatLoss.Rules;

/// <summary>
/// Вход агрегатора: геометрический сегмент конструкции (элемент или участок сектора сложной конструкции).
/// </summary>
public class ConstructionSegment
{
    public string LevelName { get; set; }
    public string RoomNumber { get; set; }
    public string RoomName { get; set; }
    public string TypeCode { get; set; }
    public Rumb? Orientation { get; set; }
    public double A { get; set; }
    public double B { get; set; }

    /// <summary>Явная площадь вместо A×B (пол/стена по грунту, новая редакция СП 50).</summary>
    public double? FOverride { get; set; }

    /// <summary>Источник сегмента (UniqueId элемента) — группировка участков сложных конструкций по секторам.</summary>
    public string SourceId { get; set; }

    /// <summary>Экземпляр помещения (UniqueId пространства) — ключ агрегации (П2: не по номеру!).</summary>
    public string RoomInstanceId { get; set; }

    /// <summary>Наименование конструкции (П7).</summary>
    public string ConstructionName { get; set; }

    /// <summary>Класс: «наружная»/«внутренняя».</summary>
    public string ClassName { get; set; }

    /// <summary>Исходный тип АР (имя типа Revit).</summary>
    public string FamilyType { get; set; }

    /// <summary>Id элемента Revit (трассировка).</summary>
    public string SourceElementId { get; set; }
}

/// <summary>Результат агрегации: строки таблицы + предупреждения о неоднородных группах.</summary>
public class AggregationResult
{
    public List<ConstructionRow> Rows = new List<ConstructionRow>();
    public List<string> Warnings = new List<string>();
}

/// <summary>
/// Сборка таблицы результатов (ТЗ п. 3.10.4 + правка П2): сначала строки внутри каждого помещения-экземпляра,
/// затем помещения группируются по хэшу геометрии (набор конструкций + размеры); «Кол-во» = число таких
/// конструкций с учётом размера группы. Неоднородные помещения под одним номером — раздельные строки
/// и предупреждение в журнал.
/// </summary>
public static class ResultsAggregator
{
    /// <summary>Сегменты с размерами, совпадающими с точностью до миллиметра, объединяются в одну строку.</summary>
    public const double SizeTolerance = 0.001;

    public static AggregationResult Aggregate(IEnumerable<ConstructionSegment> segments)
    {
        var result = new AggregationResult();

        // Фаза 1: строки внутри каждого помещения-экземпляра.
        var instances = new Dictionary<string, List<ConstructionSegment>>(StringComparer.OrdinalIgnoreCase);
        foreach (var segment in segments)
        {
            var key = segment.RoomInstanceId ?? (segment.LevelName + "|" + segment.RoomNumber);
            if (!instances.TryGetValue(key, out var list))
            {
                list = new List<ConstructionSegment>();
                instances[key] = list;
            }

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

        // Фаза 2: группы идентичных помещений по хэшу геометрии.
        var groups = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in roomSignatures)
        {
            if (!groups.TryGetValue(pair.Value, out var members))
            {
                members = new List<string>();
                groups[pair.Value] = members;
            }

            members.Add(pair.Key);
        }

        foreach (var group in groups)
        {
            var representative = roomRows[group.Value[0]];
            var groupSize = group.Value.Count;
            var numbers = new List<string>();
            foreach (var member in group.Value)
            {
                var num = roomRows[member].Count > 0 ? roomRows[member][0].RoomNumber ?? "" : "";
                if (!numbers.Contains(num))
                    numbers.Add(num);
            }

            foreach (var template in representative)
            {
                result.Rows.Add(new ConstructionRow
                {
                    LevelName = template.LevelName,
                    RoomNumber = numbers.Count == 1 ? numbers[0] : numbers[0] + " (и ещё " + (groupSize - 1) + " пом.)",
                    RoomName = template.RoomName,
                    TypeCode = template.TypeCode,
                    Orientation = template.Orientation,
                    A = template.A,
                    B = template.B,
                    F = template.F,
                    ConstructionName = template.ConstructionName,
                    ClassName = template.ClassName,
                    FamilyType = template.FamilyType,
                    SourceElementId = template.SourceElementId,
                    Count = template.Count * groupSize,
                });
            }
        }

        // Предупреждения: один номер — разная геометрия.
        var numbersToSignatures = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in roomSignatures)
        {
            var number = roomRows[pair.Key].Count > 0 ? roomRows[pair.Key][0].RoomNumber ?? "" : "";
            if (!numbersToSignatures.TryGetValue(number, out var set))
            {
                set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                numbersToSignatures[number] = set;
            }

            set.Add(pair.Value);
        }

        foreach (var pair in numbersToSignatures)
        {
            if (pair.Value.Count > 1)
                result.Warnings.Add("Помещение №" + pair.Key + ": " + pair.Value.Count
                                    + " разных набора конструкций — разбиты на отдельные строки.");
        }

        result.Rows.Sort(CompareRows);
        return result;
    }

    /// <summary>Строки одного помещения: группировка по типу+румбу+размерам (±1 мм).</summary>
    private static List<ConstructionRow> AggregateInstance(List<ConstructionSegment> segments)
    {
        var groups = new Dictionary<RowKey, ConstructionRow>();
        foreach (var segment in segments)
        {
            var key = new RowKey(segment.TypeCode ?? "", segment.Orientation, Round3(segment.A), Round3(segment.B));
            if (groups.TryGetValue(key, out var row))
            {
                row.Count++;
            }
            else
            {
                groups[key] = new ConstructionRow
                {
                    LevelName = segment.LevelName,
                    RoomNumber = segment.RoomNumber,
                    RoomName = segment.RoomName,
                    TypeCode = segment.TypeCode,
                    Orientation = segment.Orientation,
                    A = segment.A,
                    B = segment.B,
                    F = segment.FOverride ?? segment.A * segment.B,
                    ConstructionName = segment.ConstructionName,
                    ClassName = segment.ClassName,
                    FamilyType = segment.FamilyType,
                    SourceElementId = segment.SourceElementId,
                    Count = 1,
                };
            }
        }

        var rows = new List<ConstructionRow>(groups.Values);
        rows.Sort(CompareRows);
        return rows;
    }

    private static string SignatureOf(List<ConstructionRow> rows)
    {
        var parts = new List<string>();
        foreach (var row in rows)
            parts.Add(row.TypeCode + "|" + row.Orientation + "|" + Round3(row.A) + "|" + Round3(row.B) + "|" + Round3(row.F));
        parts.Sort(StringComparer.OrdinalIgnoreCase);
        return string.Join(";", parts);
    }

    private static int CompareRows(ConstructionRow x, ConstructionRow y)
    {
        var byLevel = string.CompareOrdinal(x.LevelName, y.LevelName);
        if (byLevel != 0)
            return byLevel;

        var byRoom = CompareRoomNumbers(x.RoomNumber, y.RoomNumber);
        if (byRoom != 0)
            return byRoom;

        return string.CompareOrdinal(x.TypeCode, y.TypeCode);
    }

    /// <summary>Числовые номера помещений сравниваются по числу (2 перед 10), остальные — по строке.</summary>
    private static int CompareRoomNumbers(string a, string b)
    {
        var numericA = TryLeadingInt(a, out var numA);
        var numericB = TryLeadingInt(b, out var numB);
        if (numericA && numericB)
        {
            var byNumber = numA.CompareTo(numB);
            if (byNumber != 0)
                return byNumber;
        }

        return string.CompareOrdinal(a, b);
    }

    private static bool TryLeadingInt(string value, out int number)
    {
        number = 0;
        if (string.IsNullOrEmpty(value))
            return false;

        var i = 0;
        while (i < value.Length && value[i] >= '0' && value[i] <= '9')
            i++;
        if (i == 0)
            return false;

        return int.TryParse(value.Substring(0, i), out number);
    }

    private static double Round3(double value)
    {
        return Math.Round(value, 3);
    }

    private struct RowKey : IEquatable<RowKey>
    {
        private readonly string _typeCode;
        private readonly Rumb? _orientation;
        private readonly long _aMilli;
        private readonly long _bMilli;

        public RowKey(string typeCode, Rumb? orientation, double a, double b)
        {
            _typeCode = typeCode;
            _orientation = orientation;
            _aMilli = (long)Math.Round(a / SizeTolerance);
            _bMilli = (long)Math.Round(b / SizeTolerance);
        }

        public bool Equals(RowKey other)
        {
            return _typeCode == other._typeCode
                && _orientation == other._orientation
                && _aMilli == other._aMilli
                && _bMilli == other._bMilli;
        }

        public override bool Equals(object obj)
        {
            return obj is RowKey other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                var hash = 17;
                hash = hash * 31 + (_typeCode?.GetHashCode() ?? 0);
                hash = hash * 31 + _orientation.GetHashCode();
                hash = hash * 31 + _aMilli.GetHashCode();
                hash = hash * 31 + _bMilli.GetHashCode();
                return hash;
            }
        }
    }
}
