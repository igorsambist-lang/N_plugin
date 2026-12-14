using System;
using System.Collections.Generic;

namespace NPlugin.Core.Calc;

/// <summary>
/// Теплопотери помещений по СП 50/СП 60 (методика учебного курса):
/// Q = A/R·(tв − tн)·n·(1 + Σβ); добавки β на ориентацию, угловое помещение, открывание дверей, прочие.
/// </summary>
public static class HeatLoss
{
    /// <summary>Добавки на ориентацию: [одиночная стена, при 2-х и более наружных стенах].</summary>
    public static readonly Dictionary<string, double[]> Orient = new Dictionary<string, double[]>
    {
        ["Нет"] = new[] { 0.0, 0.0 },
        ["С"] = new[] { 0.1, 0.05 },
        ["СВ"] = new[] { 0.1, 0.05 },
        ["В"] = new[] { 0.1, 0.05 },
        ["ЮВ"] = new[] { 0.05, 0.1 },
        ["Ю"] = new[] { 0.0, 0.1 },
        ["ЮЗ"] = new[] { 0.0, 0.1 },
        ["З"] = new[] { 0.05, 0.1 },
        ["СЗ"] = new[] { 0.1, 0.05 }
    };

    public static readonly string[] OrientKeys = { "С", "СВ", "В", "ЮВ", "Ю", "ЮЗ", "З", "СЗ" };

    /// <summary>Добавка на открывание наружных дверей (СНиП 2.04.05-91* прил. 9): coef · H или abs.</summary>
    public class DoorBetaDef
    {
        public string Key;
        public string Label;
        public double? Coef;
        public double? Abs;
    }

    public static readonly List<DoorBetaDef> Doors = new List<DoorBetaDef>
    {
        new DoorBetaDef { Key = "none", Label = "Нет", Coef = 0 },
        new DoorBetaDef { Key = "single", Label = "Дверь наружная одинарная", Coef = 0.22 },
        new DoorBetaDef { Key = "summer", Label = "Дверь, ворота наружные летние, запасные", Coef = 0 },
        new DoorBetaDef { Key = "spare2v", Label = "Дверь наружная запасная двойная с тамбуром", Coef = 0 },
        new DoorBetaDef { Key = "double", Label = "Дверь наружная двойная", Coef = 0.34 },
        new DoorBetaDef { Key = "double_v", Label = "Дверь наружная двойная с тамбуром", Coef = 0.27 },
        new DoorBetaDef { Key = "isolated", Label = "Дверь наружная в изолированное помещение", Coef = 0 },
        new DoorBetaDef { Key = "curtain", Label = "Дверь наружная с тепловой завесой", Coef = 0 },
        new DoorBetaDef { Key = "triple", Label = "Дверь наружная тройная с двумя тамбурами", Coef = 0.2 },
        new DoorBetaDef { Key = "balcony", Label = "Дверь балконная", Coef = 0 },
        new DoorBetaDef { Key = "shop", Label = "Дверь наружная для покупателей, персонала, приёмочной без тепловой завесы", Abs = 5 },
        new DoorBetaDef { Key = "gate", Label = "Ворота наружные без тепловой завесы", Abs = 3 },
        new DoorBetaDef { Key = "gate_curtain", Label = "Ворота наружные с тепловой завесой", Coef = 0 },
        new DoorBetaDef { Key = "gate_v", Label = "Ворота наружные с тамбуром без тепловой завесы", Abs = 1 }
    };

    /// <summary>Коэффициент n (положение наружной поверхности относительно наружного воздуха).</summary>
    public class NCoefDef
    {
        public double N;
        public string Label;
    }

    public static readonly List<NCoefDef> NCoefs = new List<NCoefDef>
    {
        new NCoefDef { N = 1, Label = "Наружные стены и покрытия, зенитные фонари, чердачные перекрытия и перекрытия над проездами" },
        new NCoefDef { N = 0.9, Label = "Перекрытия над холодными подвалами, сообщающимися с наружным воздухом; чердачные перекрытия (рулонная кровля)" },
        new NCoefDef { N = 0.75, Label = "Перекрытия над неотапливаемыми подвалами со световыми проёмами в стенах" },
        new NCoefDef { N = 0.6, Label = "Перекрытия над неотапливаемыми подвалами без световых проёмов, выше уровня земли" },
        new NCoefDef { N = 0.4, Label = "Перекрытия над неотапливаемыми техническими подпольями ниже уровня земли" }
    };

    /// <summary>Условные сопротивления зон пола на грунте (неутеплённый пол), м²·°C/Вт.</summary>
    public static readonly double[] FloorZonesR = { 2.1, 4.3, 8.6, 14.2 };

    /// <summary>Добавка β на открывание дверей: abs — абсолютное значение, иначе coef · высота здания.</summary>
    public static double DoorBeta(string key, double buildingH, List<DoorBetaDef> doors = null)
    {
        if (string.IsNullOrEmpty(key)) return 0;
        var list = doors ?? Doors;
        foreach (var d in list)
            if (d.Key == key || d.Label == key)
                return d.Abs ?? ((d.Coef ?? 0) * buildingH);
        return 0;
    }

    /// <summary>Сопротивление утеплённого пола по зонам: Rу = Rн.п + Σδ/λ; на лагах Rл = 1,18·Rу.</summary>
    public static double FloorZoneR(int zone, double rIns, bool onJoists, double[] zonesR = null)
    {
        var r = (zonesR ?? FloorZonesR)[(int)OvMath.Clamp(zone, 1, 4) - 1] + rIns;
        return onJoists ? 1.18 * r : r;
    }

    /// <summary>Ограждающая конструкция помещения.</summary>
    public class Enclosure
    {
        public string Code;
        public string Kind;            // 'wall', 'roof', 'window', 'floor'...
        public string Orient;          // румб или 'Нет'
        public double? Len;
        public double? Hgt;
        public double? Area;           // если задана — используется вместо len·hgt
        public double? R;
        public double? N;
        public double? TAdj;           // температура смежного помещения (внутренняя конструкция)
        public string Door;            // ключ добавки на двери
        public double? Other;          // прочие добавки β
        public double? Count = 1;
        public string Name;
        public string Id;
    }

    /// <summary>Тип конструкции из справочника проекта.</summary>
    public class TypeDef
    {
        public string Name;
        public string Kind;
        public double? R;
        public double? N = 1;
        public string Door;
    }

    /// <summary>Ввод помещения.</summary>
    public class RoomInput
    {
        public string Id;
        public string Number;
        public string Name;
        public double TIn;
        public object Corner;          // null/'auto' → авто; bool; "Да"/"Нет"
        public List<Enclosure> Enclosures = new List<Enclosure>();
        public double? QInf;           // заданная вручную теплопотеря на инфильтрацию, Вт
        public Infiltration.InfilInput Infiltration;
        public double FloorArea;
    }

    public class RoomOptions
    {
        public double TOut;
        public double H;               // высота здания для добавки на двери
        public string CornerMethod = "template"; // 'template' | 'snip'
        public double Household;       // бытовые тепловыделения, Вт/м²
        public Dictionary<string, TypeDef> Types = new Dictionary<string, TypeDef>();
        public List<DoorBetaDef> Doors;
    }

    public class ItemResult
    {
        public string Code;
        public string Name;
        public string Orient = "Нет";
        public double? Len;
        public double? Hgt;
        public double A;
        public double R;
        public double Dt;
        public double N;
        public double Bo;
        public double Bd;
        public double Bc;
        public double Bp;
        public double K;
        public double Q;
        public string Id;
    }

    public class RoomResult
    {
        public string Id;
        public string Number;
        public string Name;
        public double TIn;
        public bool Corner;
        public List<ItemResult> Items = new List<ItemResult>();
        public double QEnv;
        public double QInf;
        public Infiltration.InfilResult Inf;
        public double QHouse;
        public double Q;
    }

    private static bool IsExternalVertical(Enclosure e)
        => !string.IsNullOrEmpty(e.Orient) && e.Orient != "Нет" && e.TAdj == null;

    /// <summary>Расчёт одного помещения.</summary>
    public static RoomResult Room(RoomInput room, RoomOptions opt)
    {
        opt = opt ?? new RoomOptions();
        var tOut = opt.TOut;
        var hb = opt.H;
        var types = opt.Types ?? new Dictionary<string, TypeDef>();
        var method = opt.CornerMethod ?? "template";
        var items = new List<ItemResult>();
        var encl = room.Enclosures ?? new List<Enclosure>();

        object corner = room.Corner;
        if (corner == null || corner as string == "auto" || corner as string == "")
        {
            var dirs = new HashSet<string>();
            foreach (var e in encl)
            {
                types.TryGetValue(e.Code ?? string.Empty, out var t);
                if (((e.Kind ?? t?.Kind) == "wall") && IsExternalVertical(e))
                    dirs.Add(e.Orient);
            }
            corner = dirs.Count >= 2;
        }
        else if (corner as string == "Да" || corner as string == "да") corner = true;
        else if (corner as string == "Нет" || corner as string == "нет") corner = false;
        var isCorner = corner is bool b && b;

        /* Для метода СНиП: 0,05 при ориентации на С/В/СВ/СЗ, иначе 0,1 */
        var snipCorner = 0.1;
        foreach (var e2 in encl)
        {
            var o = e2.Orient;
            if (IsExternalVertical(e2) && (o == "С" || o == "В" || o == "СВ" || o == "СЗ")) { snipCorner = 0.05; break; }
        }

        foreach (var e in encl)
        {
            types.TryGetValue(e.Code ?? string.Empty, out var t);
            var R = e.R ?? t?.R ?? 0;
            var n = e.N ?? t?.N ?? 1;
            var count = e.Count ?? 1;
            if (count == 0) count = 1;
            var A = e.Area ?? ((e.Len ?? 0) * (e.Hgt ?? 0));
            A *= count;
            var tRef = e.TAdj ?? tOut;
            var dt = room.TIn - tRef;
            if (!Orient.TryGetValue(e.Orient ?? "Нет", out var or)) or = Orient["Нет"];
            var bo = or[0];
            double bc = 0;
            if (isCorner)
                bc = method == "snip" ? (IsExternalVertical(e) ? snipCorner : 0) : or[1];
            var bd = DoorBeta(e.Door ?? t?.Door, hb, opt.Doors);
            var bp = e.Other ?? 0;
            var kk = 1 + bo + bd + bc + bp;
            var Q = R > 0 ? A / R * dt * n * kk : 0;
            items.Add(new ItemResult
            {
                Code = e.Code, Name = e.Name ?? t?.Name ?? string.Empty, Orient = e.Orient ?? "Нет",
                Len = e.Len, Hgt = e.Hgt, A = A, R = R, Dt = dt, N = n,
                Bo = bo, Bd = bd, Bc = bc, Bp = bp, K = kk, Q = Q, Id = e.Id
            });
        }

        double qEnv = 0;
        foreach (var x in items) qEnv += x.Q;
        double qInf;
        Infiltration.InfilResult inf = null;
        if (room.Infiltration != null)
        {
            var p = room.Infiltration;
            p.TIn = room.TIn;
            p.TOut = tOut;
            if (p.H == 0) p.H = hb;
            inf = Infiltration.Room(p);
            qInf = inf.Q;
        }
        else qInf = room.QInf ?? 0;
        var qHouse = opt.Household * (room.FloorArea);
        return new RoomResult
        {
            Id = room.Id, Number = room.Number, Name = room.Name, TIn = room.TIn,
            Corner = isCorner, Items = items, QEnv = qEnv, QInf = qInf, Inf = inf,
            QHouse = qHouse, Q = qEnv + qInf - qHouse
        };
    }

    /// <summary>Расчёт списка помещений здания.</summary>
    public static (List<RoomResult> Rooms, double Q) Building(List<RoomInput> rooms, RoomOptions opt)
    {
        var outp = new List<RoomResult>();
        var sum = 0.0;
        foreach (var r in rooms)
        {
            var res = Room(r, opt);
            outp.Add(res);
            sum += res.Q;
        }
        return (outp, sum);
    }

    /* ---- Геометрия: зоны пола по грунту ---- */

    private static double DistSeg(double px, double py, double ax, double ay, double bx, double by)
    {
        var dx = bx - ax; var dy = by - ay;
        var l2 = dx * dx + dy * dy;
        var t = 0.0;
        if (l2 > 0) t = OvMath.Clamp(((px - ax) * dx + (py - ay) * dy) / l2, 0, 1);
        var x = ax + t * dx - px; var y = ay + t * dy - py;
        return Math.Sqrt(x * x + y * y);
    }

    private static bool Inside(double px, double py, IList<double[]> poly)
    {
        var c = false;
        var j = poly.Count - 1;
        for (var i = 0; i < poly.Count; j = i++)
        {
            var xi = poly[i][0]; var yi = poly[i][1];
            var xj = poly[j][0]; var yj = poly[j][1];
            if (((yi > py) != (yj > py)) && (px < (xj - xi) * (py - yi) / (yj - yi) + xi)) c = !c;
        }
        return c;
    }

    /// <summary>Площадь многоугольника (контур [[x,y],...], м).</summary>
    public static double PolyArea(IList<double[]> poly)
    {
        var s = 0.0;
        var j = poly.Count - 1;
        for (var i = 0; i < poly.Count; j = i++)
            s += (poly[j][0] + poly[i][0]) * (poly[j][1] - poly[i][1]);
        return Math.Abs(s) / 2;
    }

    /// <summary>
    /// Площади зон I–IV пола по грунту (полосы по 2 м от наружных стен; СНиП 2.04.05-91* прил. 9).
    /// poly — контур помещения, ext[i] — ребро i→i+1 является наружной стеной, depth — заглубление.
    /// Участок зоны I у каждого наружного угла (2×2 м) учитывается дважды.
    /// </summary>
    public static (double[] Zones, double Area, int Corners) FloorZones(IList<double[]> poly, bool[] ext, double depth, double step = 0)
    {
        var n = poly.Count;
        var minx = 1e9; var miny = 1e9; var maxx = -1e9; var maxy = -1e9;
        var zones = new double[4];
        var segs = new List<double[]>();
        for (var i = 0; i < n; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % n];
            if (a[0] < minx) minx = a[0];
            if (a[0] > maxx) maxx = a[0];
            if (a[1] < miny) miny = a[1];
            if (a[1] > maxy) maxy = a[1];
            if (ext[i]) segs.Add(new[] { a[0], a[1], b[0], b[1] });
        }
        var area = PolyArea(poly);
        if (segs.Count == 0)
        {
            var z0 = (int)OvMath.Clamp(Math.Floor(depth / 2) + 1, 1, 4);
            zones[z0 - 1] = area;
            return (zones, area, 0);
        }
        if (step <= 0) step = Math.Max(0.1, Math.Sqrt(area) / 150);
        var counts = new int[4];
        var cells = 0;
        for (var x = minx + step / 2; x < maxx; x += step)
        {
            for (var y = miny + step / 2; y < maxy; y += step)
            {
                if (!Inside(x, y, poly)) continue;
                var d = 1e9;
                foreach (var s in segs)
                {
                    var dd = DistSeg(x, y, s[0], s[1], s[2], s[3]);
                    if (dd < d) d = dd;
                }
                var z = (int)OvMath.Clamp(Math.Floor((d + depth) / 2) + 1, 1, 4);
                counts[z - 1]++;
                cells++;
            }
        }
        for (var i = 0; i < 4; i++) zones[i] = cells > 0 ? area * counts[i] / cells : 0;

        /* угловые участки: выпуклые вершины, где сходятся две наружные стены */
        var corners = 0;
        var sgn = 0.0;
        for (var i = 0; i < n; i++)
        {
            var p0 = poly[(i + n - 1) % n]; var p1 = poly[i]; var p2 = poly[(i + 1) % n];
            sgn += (p1[0] - p0[0]) * (p2[1] - p1[1]) - (p1[1] - p0[1]) * (p2[0] - p1[0]);
        }
        for (var i = 0; i < n; i++)
        {
            if (!(ext[(i + n - 1) % n] && ext[i])) continue;
            var q0 = poly[(i + n - 1) % n]; var q1 = poly[i]; var q2 = poly[(i + 1) % n];
            var cr = (q1[0] - q0[0]) * (q2[1] - q1[1]) - (q1[1] - q0[1]) * (q2[0] - q1[0]);
            if (cr * sgn > 1e-9 && depth < 2) corners++;
        }
        zones[0] += 4 * corners;
        return (zones, area, corners);
    }

    /// <summary>Стены подвала ниже уровня земли по зонам (полосы по 2 м вниз от земли). perim — длина наружных стен, м.</summary>
    public static double[] BasementWallZones(double perim, double depth)
    {
        var zones = new double[4];
        var top = 0.0;
        for (var z = 0; z < 4 && top < depth; z++)
        {
            var h = z < 3 ? Math.Min(2, depth - top) : depth - top;
            zones[z] = h * perim;
            top += h;
        }
        return zones;
    }
}
