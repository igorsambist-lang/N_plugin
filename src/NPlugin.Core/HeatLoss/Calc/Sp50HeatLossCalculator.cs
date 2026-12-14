using System;
using System.Collections.Generic;
using System.Linq;
using Hl = NPlugin.Core.Calc.HeatLoss;
using HlInfil = NPlugin.Core.Calc.Infiltration;
using HlClimate = NPlugin.Core.Calc.Climate;
using NPlugin.Core.HeatLoss.Domain;

namespace NPlugin.Core.HeatLoss.Calc;

/// <summary>
/// Теплопотери по СП 50/СП 60 (методика курса): Q = A/R·(tв − tн)·n·(1 + Σβ) на основе
/// портированного расчётного ядра (NPlugin.Core.Calc.HeatLoss).
/// Тепловые параметры типов конструкций (R, n, добавка на двери) задаются в TypeParams
/// по коду типа (НС1, ОК1…); климат — через TOut (явно) или город (City).
/// </summary>
public sealed class Sp50HeatLossCalculator : IHeatLossCalculator
{
    /// <summary>Тепловые параметры типа конструкции.</summary>
    public class TypeParams
    {
        public double R = 1.0;            // сопротивление теплопередаче, м²·°C/Вт
        public double? N;                 // коэффициент положения (по умолчанию 1)
        public string Door;               // ключ добавки на двери (HeatLoss.Doors)
        public string Kind;               // 'wall', 'window', 'roof', 'floor'…
        public double? TAdj;              // температура смежного помещения (внутренние конструкции)
    }

    /// <summary>Расчётная температура наружного воздуха, °C (если City не задан).</summary>
    public double TOut { get; set; } = -29;

    /// <summary>Город для определения tн (СП 131.13330.2025); имеет приоритет над TOut.</summary>
    public string City { get; set; }

    /// <summary>Высота здания для добавки на открывание дверей, м.</summary>
    public double BuildingH { get; set; } = 10;

    /// <summary>Метод добавки на угловые помещения: 'template' (по умолчанию) | 'snip'.</summary>
    public string CornerMethod { get; set; } = "template";

    /// <summary>Бытовые тепловыделения, Вт/м² (вычитаются из теплопотерь помещения).</summary>
    public double Household { get; set; }

    /// <summary>Режим инфильтрации: 'vent' — нагрев нормативного воздухообмена помещения (Ventilation из экспликации).</summary>
    public bool InfiltrationFromVentilation { get; set; }

    /// <summary>Теплопотери на инфильтрацию, Вт, заданные вручную (приоритет над InfiltrationFromVentilation).</summary>
    public Dictionary<string, double> ManualInfiltration { get; } = new Dictionary<string, double>();

    /// <summary>Тепловые параметры типов по коду (НС1, ОК1…).</summary>
    public Dictionary<string, TypeParams> TypeParamsByCode { get; } = new Dictionary<string, TypeParams>();

    public HeatLossResult Calculate(HeatLossInput input)
    {
        input = input ?? new HeatLossInput();
        var tOut = ResolveTOut();

        var types = new Dictionary<string, Hl.TypeDef>();
        foreach (var kv in TypeParamsByCode)
        {
            var p = kv.Value;
            types[kv.Key] = new Hl.TypeDef
            {
                R = p.R,
                N = p.N,
                Door = p.Door,
                Kind = p.Kind
            };
        }

        var opt = new Hl.RoomOptions
        {
            TOut = tOut,
            H = BuildingH,
            CornerMethod = CornerMethod,
            Household = Household,
            Types = types
        };

        var rooms = new List<Hl.RoomInput>();
        foreach (var ex in input.Rooms ?? new List<RoomExplication>())
        {
            var rows = (input.GeometryRows ?? new List<ConstructionRow>())
                .Where(r => string.Equals(r.RoomNumber, ex.Number, StringComparison.Ordinal))
                .ToList();
            var encl = new List<Hl.Enclosure>();
            foreach (var row in rows)
            {
                var kind = ResolveKind(row);
                TypeParams tp = null;
                if (row.TypeCode != null) TypeParamsByCode.TryGetValue(row.TypeCode, out tp);
                var tAdj = tp?.TAdj;
                /* В расчёт входят наружные конструкции (с ориентацией) и конструкции с более холодным смежным помещением */
                if (row.Orientation == null && tAdj == null)
                    continue;
                encl.Add(new Hl.Enclosure
                {
                    Code = row.TypeCode ?? string.Empty,
                    Kind = kind,
                    Orient = row.Orientation?.ToRussian() ?? "Нет",
                    Area = row.F > 0 ? row.F : row.A * row.B,
                    Count = row.Count > 0 ? row.Count : 1,
                    TAdj = tAdj,
                    R = tp?.R,
                    N = tp?.N,
                    Door = tp?.Door,
                    Name = row.ConstructionName,
                    Id = row.SourceElementId
                });
            }
            double? qInf = null;
            if (ManualInfiltration.TryGetValue(ex.Number ?? string.Empty, out var qm))
                qInf = qm;
            else if (InfiltrationFromVentilation)
                qInf = HlInfil.Vent(ex.Ventilation, ex.Temperature ?? 20, tOut);
            rooms.Add(new Hl.RoomInput
            {
                Id = ex.SpaceId,
                Number = ex.Number,
                Name = ex.Name,
                TIn = ex.Temperature ?? 20,
                Corner = ex.IsCorner ? (object)true : "auto",
                Enclosures = encl,
                QInf = qInf,
                FloorArea = encl.Sum(e => e.Area ?? 0)
            });
        }

        var result = Hl.Building(rooms, opt);
        var losses = new Dictionary<string, double>();
        foreach (var r in result.Rooms)
        {
            if (!string.IsNullOrEmpty(r.Number))
                losses[r.Number] = Math.Max(0, r.Q);
        }
        return new HeatLossResult
        {
            HasCalculation = true,
            LossesByRoom = losses
        };
    }

    private double ResolveTOut()
    {
        if (!string.IsNullOrEmpty(City))
        {
            var rec = HlClimate.Find(City);
            if (rec != null) return rec.TOut;
        }
        return TOut;
    }

    private static string ResolveKind(ConstructionRow row)
    {
        if (row.TypeCode == null) return "wall";
        var prefix = row.TypeCode.Length >= 2 ? row.TypeCode.Substring(0, 2) : row.TypeCode;
        switch (prefix)
        {
            case "НС": return "wall";
            case "ОК":
            case "ФО": return "window";
            case "ПТ": return "roof";
            case "ПР": return "floor";
            case "ПЛ": return "floor";
            case "ДН":
            case "ВР": return "door";
            default: return "wall";
        }
    }
}
