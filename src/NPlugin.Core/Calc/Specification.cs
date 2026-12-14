using System;
using System.Collections.Generic;

namespace NPlugin.Core.Calc;

/// <summary>
/// Спецификация оборудования, изделий и материалов по ГОСТ 21.110-2013, форма 1.
/// </summary>
public static class Specification
{
    public static readonly string[] Columns =
    {
        "Поз.", "Наименование и техническая характеристика", "Тип, марка, обозначение документа, опросного листа",
        "Код продукции", "Поставщик", "Ед. измерения", "Кол.", "Масса 1 ед., кг", "Примечание"
    };

    public static readonly double[] Widths = { 20, 130, 60, 35, 45, 20, 20, 25, 40 };

    public static readonly string[] Sections =
        { "Оборудование", "Отопительные приборы", "Воздухораспределители", "Арматура", "Трубопроводы", "Воздуховоды", "Изоляция", "Материалы", "Прочее" };

    /// <summary>Масса 1 м стальной трубы, кг (ρ = 7,85 т/м³): m = π·(D − s)·s·0,00785.</summary>
    public static double PipeMass(double dOut, double s) => Math.PI * (dOut - s) * s * 0.00785;

    /// <summary>Площадь поверхности воздуховода на 1 м, м².</summary>
    public static double DuctArea(string shape, double a, double b, double d)
    {
        if (shape == "round" || (d != 0 && a == 0)) return Math.PI * d / 1000;
        return 2 * (a + b) / 1000;
    }

    public class DuctNameResult
    {
        public string Name, Doc;
        public double T;
    }

    public static DuctNameResult DuctName(string shape, double a, double b, double d, double thickness = 0, string material = null)
    {
        var size = shape == "round" ? "Ø" + d : a + "×" + b;
        var t = thickness != 0 ? thickness
            : DesignNorms.DuctThickness(shape == "round" ? "round" : "rect", shape == "round" ? d : Math.Max(a, b));
        return new DuctNameResult
        {
            Name = "Воздуховод из " + (material ?? "тонколистовой оцинкованной стали") + " δ = " + t.ToString("0.###").Replace('.', ',') + " мм, " + size,
            Doc = "ГОСТ 14918-2020",
            T = t
        };
    }

    public class Item
    {
        public string System;
        public string Section;
        public string Pos;
        public string Name;
        public string Type;
        public string Code;
        public string Maker;
        public string Unit;
        public double Qty;
        public double? Mass;
        public string Note;
    }

    public class SpecRow
    {
        public string Kind;      // 'system' | 'section' | 'item'
        public object[] Cells;   // [9]
    }

    public class BuildOptions
    {
        public bool BySystem = true;
        public double ReservePipes;      // доля
        public double ReserveDucts;
        public string[] SectionOrder;
        public string Numbering = "section";   // 'section' | 'global'
        public bool NumberNames;
    }

    private static string KeyOf(Item it)
        => string.Join("|", it.Section ?? string.Empty, it.Name ?? string.Empty, it.Type ?? string.Empty, it.Code ?? string.Empty, it.Maker ?? string.Empty, it.Unit ?? string.Empty, it.Pos ?? string.Empty);

    private static double Rq(double q, string unit)
    {
        var u = (unit ?? string.Empty).ToLowerInvariant();
        if (u == "шт" || u == "шт." || u == "компл" || u == "компл." || u == "к-т")
            return Math.Ceiling(q - 1e-9);
        return OvMath.Round(q, 1);
    }

    /// <summary>Построение строк спецификации: группировка по системам и разделам, резервы, нумерация.</summary>
    public static (string[] Columns, double[] Widths, List<SpecRow> Rows) Build(List<Item> items, BuildOptions opt = null)
    {
        opt = opt ?? new BuildOptions();
        var order = opt.SectionOrder ?? Sections;
        var sys = new Dictionary<string, Dictionary<string, GroupAcc>>();
        var sysList = new List<string>();
        foreach (var it in items ?? new List<Item>())
        {
            var sk = opt.BySystem ? (it.System ?? string.Empty) : string.Empty;
            if (!sys.TryGetValue(sk, out var secs))
            {
                sys[sk] = secs = new Dictionary<string, GroupAcc>();
                sysList.Add(sk);
            }
            var sec = it.Section ?? "Прочее";
            var k = KeyOf(it);
            if (!secs.TryGetValue(sec, out var g))
                secs[sec] = g = new GroupAcc();
            if (!g.Map.TryGetValue(k, out var acc))
            {
                acc = new Item
                {
                    System = it.System, Section = it.Section, Pos = it.Pos, Name = it.Name,
                    Type = it.Type, Code = it.Code, Maker = it.Maker, Unit = it.Unit,
                    Qty = 0, Mass = it.Mass, Note = it.Note
                };
                g.Map[k] = acc;
                g.List.Add(acc);
            }
            acc.Qty += it.Qty;
            if (!string.IsNullOrEmpty(it.Note) && acc.Note != it.Note && (acc.Note ?? string.Empty).IndexOf(it.Note, StringComparison.Ordinal) < 0)
                acc.Note = string.IsNullOrEmpty(acc.Note) ? it.Note : acc.Note + "; " + it.Note;
        }
        sysList.Sort(StringComparer.Ordinal);
        var rows = new List<SpecRow>();
        var n = 0;
        foreach (var sname in sysList)
        {
            if (!string.IsNullOrEmpty(sname))
                rows.Add(new SpecRow { Kind = "system", Cells = new object[] { string.Empty, "Система " + sname, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty } });
            var secs = new List<string>(sys[sname].Keys);
            secs.Sort((a, b) =>
            {
                var ia = OvMath.LowerIndex(order, a);
                var ib = OvMath.LowerIndex(order, b);
                if (ia < 0) ia = 99;
                if (ib < 0) ib = 99;
                return ia != ib ? ia - ib : string.CompareOrdinal(a, b);
            });
            foreach (var sec in secs)
            {
                rows.Add(new SpecRow { Kind = "section", Cells = new object[] { string.Empty, sec, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty } });
                if (opt.Numbering != "global") n = 0;
                var list = sys[sname][sec].List;
                list.Sort((a, b) =>
                    string.Compare(a.Pos ?? string.Empty, b.Pos ?? string.Empty, StringComparison.Ordinal)
                    + (string.Compare(a.Pos ?? string.Empty, b.Pos ?? string.Empty, StringComparison.Ordinal) == 0
                        ? string.Compare(a.Name ?? string.Empty, b.Name ?? string.Empty, StringComparison.Ordinal) : 0));
                foreach (var x in list)
                {
                    var q = x.Qty;
                    var res = 0.0;
                    if (sec == "Трубопроводы") res = opt.ReservePipes;
                    if (sec == "Воздуховоды") res = opt.ReserveDucts;
                    q = Rq(q * (1 + res), x.Unit);
                    n++;
                    var m = x.Mass == null ? (object)string.Empty : OvMath.Round(x.Mass.Value, 2);
                    rows.Add(new SpecRow
                    {
                        Kind = "item",
                        Cells = new object[]
                        {
                            x.Pos ?? string.Empty,
                            (opt.NumberNames ? n + ". " : string.Empty) + x.Name,
                            x.Type ?? string.Empty, x.Code ?? string.Empty, x.Maker ?? string.Empty,
                            string.IsNullOrEmpty(x.Unit) ? "шт." : x.Unit, q, m, x.Note ?? string.Empty
                        }
                    });
                }
            }
        }
        return (Columns, Widths, rows);
    }

    private class GroupAcc
    {
        public List<Item> List = new List<Item>();
        public Dictionary<string, Item> Map = new Dictionary<string, Item>();
    }
}
