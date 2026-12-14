using System;
using System.Collections.Generic;

namespace NPlugin.Core.Calc;

/// <summary>
/// Энергоэффективность и энергетический паспорт проекта здания по СП 50.13330.2024:
/// удельная теплозащитная характеристика kоб (прил. Д), удельная характеристика расхода тепловой
/// энергии qот (прил. Б), нормируемые значения по табл. 14–15, понижение по приказу Минстроя № 1550/пр,
/// класс эффективности по приказу № 399/пр, паспорт по прил. В.
/// </summary>
public static class EnergyEfficiency
{
    /* Табл. 14: малоэтажные жилые одноквартирные здания, Вт/(м³·°C) */
    private static readonly double[] T14A = { 50, 100, 150, 250, 400, 600, 1000 };
    private static readonly double?[][] T14F =
    {
        new double?[] { 0.579, 0.517, 0.455, 0.414, 0.372, 0.359, 0.336 },
        new double?[] { null, 0.558, 0.496, 0.434, 0.372, 0.359, 0.336 },
        new double?[] { null, null, 0.538, 0.455, 0.393, 0.359, 0.336 },
        new double?[] { null, null, null, 0.476, 0.414, 0.372, 0.336 }
    };

    /* Табл. 15: столбцы этажности 1, 2, 3, 4–5, 6–7, 8–9, 10–11, 12+ */
    private static readonly Dictionary<string, double?[]> T15 = new Dictionary<string, double?[]>
    {
        ["res"] = new double?[] { 0.455, 0.414, 0.372, 0.359, 0.336, 0.319, 0.301, 0.290 },
        ["pub"] = new double?[] { 0.487, 0.440, 0.417, 0.371, 0.359, 0.342, 0.324, 0.311 },
        ["clinic"] = new double?[] { 0.394, 0.382, 0.371, 0.359, 0.348, 0.336, 0.324, 0.311 },
        ["kinder"] = new double?[] { 0.521, 0.521, 0.521, null, null, null, null, null },
        ["service"] = new double?[] { 0.266, 0.255, 0.243, 0.232, 0.232, null, null, null },
        ["office"] = new double?[] { 0.417, 0.394, 0.382, 0.313, 0.278, 0.255, 0.232, 0.232 }
    };

    public static readonly Dictionary<string, string> TypeNames = new Dictionary<string, string>
    {
        ["single"] = "Малоэтажные жилые одноквартирные (табл. 14)",
        ["res"] = "Жилые многоквартирные, гостиницы, общежития (табл. 15)",
        ["pub"] = "Общественные и производственные (табл. 15)",
        ["clinic"] = "Поликлиники и лечебные учреждения, дома-интернаты (табл. 15)",
        ["kinder"] = "Дошкольные образовательные организации, хосписы (табл. 15)",
        ["service"] = "Сервисного обслуживания, культурно-досуговой деятельности, технопарки, склады (табл. 15)",
        ["office"] = "Административного назначения (офисы) (табл. 15)"
    };

    private static int Col15(double n)
    {
        n = Math.Max(1, (int)Math.Round(n));
        return n <= 3 ? (int)n - 1 : n <= 5 ? 3 : n <= 7 ? 4 : n <= 9 ? 5 : n <= 11 ? 6 : 7;
    }

    public class QBaseResult
    {
        public double Q, Q0, K5;
        public string Note, Src;
    }

    /// <summary>Базовое (нормируемое) значение qот тр, Вт/(м³·°C).</summary>
    public static QBaseResult QBase(string type, double floors, double area, double gsop)
    {
        double q;
        var note = string.Empty;
        string src;
        if (type == "single")
        {
            var f = (int)Math.Min(4, Math.Max(1, Math.Round(floors == 0 ? 1 : floors)));
            var row = T14F[f - 1];
            var xs = new List<double>();
            var ys = new List<double>();
            for (var i = 0; i < row.Length; i++)
                if (row[i].HasValue) { xs.Add(T14A[i]); ys.Add(row[i].Value); }
            q = OvMath.Interp(xs, ys, Math.Max(xs[0], area));
            if (area < xs[0]) note = "площадь меньше минимальной в табл. 14 для " + f + " эт. — принято значение для " + xs[0] + " м²";
            if (floors > 4) note = "табл. 14 — до 4 этажей; принято для 4 этажей";
            src = "СП 50.13330.2024, табл. 14";
        }
        else
        {
            var t = T15.TryGetValue(type ?? "res", out var row2) ? row2 : T15["res"];
            var c = Col15(floors);
            double? qN = t[c];
            if (qN == null)
            {
                var j = c;
                while (j > 0 && t[j] == null) j--;
                qN = t[j];
                note = "для этой этажности в табл. 15 значения нет — принято ближайшее меньшей этажности";
            }
            q = qN.Value;
            src = "СП 50.13330.2024, табл. 15";
        }
        var k5 = gsop >= 8000 ? 0.95 : 1;
        return new QBaseResult { Q = q * k5, Q0 = q, K5 = k5, Note = note, Src = src };
    }

    public class ReductionResult
    {
        public double K;
        public string Src;
    }

    /// <summary>Понижение по приказу № 1550/пр (п. 7 — новые здания, п. 8 — реконструкция).</summary>
    public static ReductionResult Reduction(string date, string kind)
    {
        var d = (date ?? string.Empty).Length >= 10 ? (date ?? string.Empty).Substring(0, 10) : ((date ?? string.Empty) + "0000-00-00").Substring(0, 10);
        if (d.Length < 10 || string.IsNullOrEmpty(date)) d = "2026-01-01";
        if (kind == "repair") return new ReductionResult { K = string.CompareOrdinal(d, "2018-07-01") >= 0 ? 0.2 : 0, Src = "Приказ Минстроя России № 1550/пр, п. 8" };
        if (kind == "mkd-repair") return new ReductionResult { K = 0, Src = "Приказ № 1550/пр, п. 8 (для МКД при капремонте не применяется)" };
        var k = string.CompareOrdinal(d, "2028-01-01") >= 0 ? 0.5
            : string.CompareOrdinal(d, "2023-01-01") >= 0 ? 0.4
            : string.CompareOrdinal(d, "2018-07-01") >= 0 ? 0.2 : 0;
        return new ReductionResult { K = k, Src = "Приказ Минстроя России № 1550/пр, п. 7" };
    }

    /// <summary>Требуемая удельная теплозащитная характеристика (ф. 5.5, 5.6 СП 50).</summary>
    public static (double K, double K55, double K56) KobReq(double v, double gsop)
    {
        var d = 0.00013 * gsop + 0.61;
        var k = v <= 960 ? 4.74 / d / Math.Pow(v, 1 / 3.0) : (0.16 + 10 / Math.Sqrt(v)) / d;
        var kmin = 8.5 / Math.Sqrt(gsop);
        return (Math.Max(k, kmin), k, kmin);
    }

    public class Fragment
    {
        public string Name;
        public double A;
        public double R;
        public double? Rreq;
        public double? Nt;
    }

    public class KobRow
    {
        public string Name;
        public double A, R, Nt, H;
    }

    public class KobResult
    {
        public double K, H, Asum, Kobsh, Kkomp;
        public List<KobRow> Rows = new List<KobRow>();
    }

    /// <summary>Теплозащитная характеристика по фрагментам оболочки: kоб = Σ(nt·A/R)/V.</summary>
    public static KobResult Kob(List<Fragment> fr, double v)
    {
        var s = 0.0;
        var area = 0.0;
        var outp = new KobResult();
        foreach (var f in fr ?? new List<Fragment>())
        {
            var nt = f.Nt ?? 1;
            var a = f.A;
            var r = Math.Max(1e-6, f.R);
            var h = nt * a / r;
            s += h;
            area += a;
            outp.Rows.Add(new KobRow { Name = f.Name, A = a, R = r, Nt = nt, H = h });
        }
        outp.H = s;
        outp.Asum = area;
        outp.Kobsh = area > 0 ? s / area : 0;
        outp.Kkomp = v > 0 ? area / v : 0;
        outp.K = v > 0 ? s / v : 0;
        return outp;
    }

    /// <summary>Разность давлений для инфильтрации (ф. 7.2/7.3 СП 50).</summary>
    public static double Dp(double h, double tIn, double tOt, double v, double k = 0.28)
    {
        var gn = 3463.0 / (273.0 + tOt);
        var gv = 3463.0 / (273.0 + tIn);
        return k * h * (gn - gv) + 0.03 * gn * v * v;
    }

    public class VentInput
    {
        public double L;
        public double NVent = 168;
        public double KEf;
        public bool Balanced;
    }

    public class InfilInput
    {
        public string Mode;      // 'windows' | 'llu' | 'public' | 'direct'
        public double Aok, Rok;  // окна
        public double Adv, Rdv;  // двери
        public double Vllu, Vpub;
        public bool NoBalcony;
        public double G;
    }

    public class PubInput
    {
        public double N;
        public double LightW;
        public double Hours = 168;
    }

    public class BuildingInput
    {
        public string Type = "res";       // 'single' | 'res' | 'pub' | ...
        public double Floors = 1;
        public string Kind = "new";       // 'new' | 'repair' | 'mkd-repair'
        public string Date;
        public double V, Aot, Aliv, Ar, Aflat;
        public double People;
        public double HFloor = 2.7;
        public double H;                  // высота здания до верха вытяжной шахты
        public double TIn = 20, TOt, ZOt, Gsop;
        public double TN;
        public double VWind;              // скорость ветра
        public double TAttic, TUnder;
        public List<Fragment> Fragments = new List<Fragment>();
        public VentInput Vent = new VentInput();
        public InfilInput Infil = new InfilInput();
        public double? QByt;              // Вт/м²
        public PubInput Pub = new PubInput();
        public double KReg = 0.9;
        public double Qrad;               // МДж/год
        public double BetaV = 0.85;
        public double Price;
        /* для паспорта */
        public string DateFill, Address, Designer, DesignerAddr, Code, Purpose, Sections, Flats, Placement, Structure, Glazing;
    }

    public class ClassResult
    {
        public string Cls, Name;
        public double Dev;
        public string Src;
    }

    private static readonly (string Cls, double From, double To, string Name)[] Classes =
    {
        ("A++", -1e9, -60, "Очень высокий"),
        ("A+", -60, -50, "Очень высокий"),
        ("A", -50, -40, "Очень высокий"),
        ("B", -40, -30, "Высокий"),
        ("C", -30, -15, "Повышенный"),
        ("D", -15, 0, "Нормальный"),
        ("E", 0, 25, "Пониженный"),
        ("F", 25, 50, "Низкий"),
        ("G", 50, 1e9, "Очень низкий")
    };

    /// <summary>Класс энергетической эффективности (приказ № 399/пр, табл. 2).</summary>
    public static ClassResult Cls(double dev)
    {
        for (var i = 0; i < Classes.Length; i++)
        {
            var c = Classes[i];
            if (dev <= c.To + 1e-9 && (dev > c.From || i == 0))
                return new ClassResult { Cls = c.Cls, Name = c.Name, Dev = dev, Src = "Приказ Минстроя России № 399/пр, табл. 2 (оценка на стадии проекта)" };
        }
        return new ClassResult { Cls = "G", Name = "Очень низкий", Dev = dev };
    }

    public class EnergyResult
    {
        public double Gsop, V, Aot;
        public double Kob, KobReq;
        public bool KobOk;
        public double Kobsh, Kkomp, Asum, H;
        public List<KobRow> Fragments;
        public double Rho, L, NVent, KEf, G, NInf, DpOk, DpDv, Nv, KVent;
        public double QByt, KByt, KRad, KReg, Beta;
        public double Q, QBase, QReq, Reduction;
        public bool Ok, ROk;
        public string QBaseNote, QBaseSrc, ReductionSrc;
        public double Deviation;
        public ClassResult ClsResult;
        public double QYearV, QYearA, Qyear, Qtotal, HBuilding;
        public List<string> Notes = new List<string>();
        public PassportResult Passport;
    }

    public class PassportResult
    {
        public List<string[]> Info = new List<string[]>();
        public List<object[]> Rows = new List<object[]>();
        public string Title = "Энергетический паспорт проекта здания (форма по приложению В СП 50.13330.2024)";
    }

    /// <summary>Полный расчёт энергоэффективности (прил. Б, В, Д СП 50.13330.2024).</summary>
    public static EnergyResult Calc(BuildingInput b)
    {
        b = b ?? new BuildingInput();
        var V = b.V;
        var Aot = b.Aot;
        var tIn = b.TIn == 0 ? 20 : b.TIn;
        var tOt = b.TOt;
        var gsop = b.Gsop != 0 ? b.Gsop : (tIn - tOt) * b.ZOt;
        var notes = new List<string>();
        var type = b.Type ?? "res";
        var res = type == "res" || type == "single";
        var ko = Kob(b.Fragments, V);
        var kr = KobReq(V, gsop);
        var rho = 353.0 / (273.0 + tOt);
        var bv = b.BetaV == 0 ? 0.85 : b.BetaV;
        var vent = b.Vent ?? new VentInput();
        var inf = b.Infil ?? new InfilInput();
        var nVent = vent.NVent == 0 ? 168 : vent.NVent;
        var kEf = vent.KEf;
        var L = vent.L;
        var people = b.People;
        var perPerson = people > 0 ? b.Aflat / people : 0;
        if (L == 0 && res)
        {
            if (perPerson > 0 && perPerson < 20) { L = 3 * b.Aliv; notes.Add("Lвент = 3·Аж (заселённость менее 20 м²/чел., Б.3 а)"); }
            else { L = Math.Max(0.35 * (b.HFloor == 0 ? 2.7 : b.HFloor) * b.Aflat, 30 * people); notes.Add("Lвент = 0,35·hэт·Аоб, но не менее 30·m (Б.3 б)"); }
        }
        /* Инфильтрация, кг/ч */
        var G = 0.0;
        var mode = inf.Mode ?? (inf.Vllu != 0 ? "llu" : inf.Vpub != 0 ? "public" : inf.G != 0 ? "direct" : "windows");
        var fl = b.Floors == 0 ? 1 : b.Floors;
        var dpOk = Dp(b.H, tIn, tOt, b.VWind, 0.28);
        var dpDv = Dp(b.H, tIn, tOt, b.VWind, 0.55);
        if (mode == "direct") G = inf.G;
        else if (mode == "llu" || mode == "public")
        {
            var kf = mode == "llu" ? (fl <= 3 ? 0.3 : fl <= 9 ? 0.45 : 0.6) : fl <= 3 ? 0.1 : fl <= 9 ? 0.15 : 0.2;
            G = kf * bv * (mode == "llu" ? inf.Vllu : inf.Vpub) * rho;
            if (mode == "llu" && inf.NoBalcony) G /= 2;
            notes.Add("Gинф по упрощённой формуле Б.4 (" + (mode == "llu" ? "ЛЛУ" : "нерабочее время общественного здания") + "), м³/ч переведены в кг/ч умножением на ρ при tот");
        }
        else
        {
            if (inf.Aok > 0 && inf.Rok > 0) G += inf.Aok / inf.Rok * Math.Pow(Math.Max(0, dpOk) / 10, 2.0 / 3.0);
            if (inf.Adv > 0 && inf.Rdv > 0) G += inf.Adv / inf.Rdv * Math.Pow(Math.Max(0, dpDv) / 10, 0.5);
        }
        var nInf = vent.Balanced ? 168 : nVent >= 168 ? 168 : 168 - nVent;
        var nv = V > 0 ? (L * nVent / 168.0 + G * nInf / (168.0 * rho)) / (bv * V) : 0;
        var kVent = V > 0 ? 0.28 * 1 * (L * rho * nVent * (1 - kEf) + G * nInf) / (168.0 * V) : 0;
        /* Бытовые тепловыделения */
        double? qByt = b.QByt;
        if (qByt == null)
        {
            if (res) qByt = perPerson > 0 ? OvMath.Interp(new[] { 20.0, 45.0 }, new[] { 17.0, 10.0 }, perPerson) : 17;
            else
            {
                var pb = b.Pub ?? new PubInput();
                var ar = Math.Max(1, b.Ar);
                qByt = (90 * pb.N / ar + pb.LightW + 10) * (pb.Hours == 0 ? 168 : pb.Hours) / 168.0;
            }
        }
        var Aq = res ? b.Aliv : b.Ar;
        var kByt = V > 0 && tIn > tOt ? qByt.Value * Aq / (V * (tIn - tOt)) : 0;
        var kRad = V > 0 && gsop > 0 ? 11.6 * b.Qrad / (V * gsop) : 0;
        if (b.Qrad == 0) notes.Add("Теплопоступления от солнечной радиации не учтены (kрад = 0) — в запас");
        var kReg = b.KReg == 0 ? 0.9 : b.KReg;
        var beta = kReg / (1 + 0.5 * nv);
        var q = ko.K + kVent - beta * (kByt + kRad);
        var qBase = QBase(type, fl, Aot, gsop);
        var red = Reduction(b.Date, b.Kind ?? "new");
        var qReq = qBase.Q * (1 - red.K);
        var dev = qBase.Q > 0 ? (q - qBase.Q) / qBase.Q * 100 : 0;
        var h = Aot > 0 ? V / Aot : (b.HFloor == 0 ? 3 : b.HFloor);
        var outp = new EnergyResult
        {
            Gsop = gsop, V = V, Aot = Aot, Kob = ko.K, KobReq = kr.K, KobOk = ko.K <= kr.K + 1e-9,
            Kobsh = ko.Kobsh, Kkomp = ko.Kkomp, Asum = ko.Asum, H = ko.H, Fragments = ko.Rows,
            Rho = rho, L = L, NVent = nVent, KEf = kEf, G = G, NInf = nInf, DpOk = dpOk, DpDv = dpDv,
            Nv = nv, KVent = kVent, QByt = qByt.Value, KByt = kByt, KRad = kRad, KReg = kReg, Beta = beta,
            Q = q, QBase = qBase.Q, QBaseNote = qBase.Note, QBaseSrc = qBase.Src,
            Reduction = red.K, ReductionSrc = red.Src, QReq = qReq, Ok = q <= qReq + 1e-9,
            Deviation = dev, ClsResult = Cls(dev),
            QYearV = 0.024 * gsop * q, QYearA = 0.024 * gsop * q * h,
            Qyear = 0.024 * gsop * V * q, Qtotal = 0.024 * gsop * V * (ko.K + kVent),
            HBuilding = h, Notes = notes
        };
        var rOk = true;
        foreach (var fr in b.Fragments ?? new List<Fragment>())
            if (fr.Rreq != null && fr.R < fr.Rreq.Value - 1e-9) rOk = false;
        outp.ROk = rOk;
        outp.Passport = Passport(b, outp);
        return outp;
    }

    private static object F(double? x, int d = 3)
    {
        if (x == null) return (object)string.Empty;
        return OvMath.Round(x.Value, d);
    }

    private static object F(double x, int d = 3) => OvMath.Round(x, d);

    /// <summary>Энергетический паспорт по форме прил. В СП 50.13330.2024: строки [№, показатель, обозначение, ед., нормируемое, расчётное].</summary>
    public static PassportResult Passport(BuildingInput b, EnergyResult r)
    {
        var fr = r.Fragments ?? new List<KobRow>();
        var rows = new List<object[]>();
        var info = new List<string[]>
        {
            new[] { "Дата заполнения", b.DateFill ?? b.Date ?? string.Empty },
            new[] { "Адрес здания", b.Address ?? string.Empty },
            new[] { "Разработчик проекта", b.Designer ?? string.Empty },
            new[] { "Адрес и телефон разработчика", b.DesignerAddr ?? string.Empty },
            new[] { "Шифр проекта", b.Code ?? string.Empty },
            new[] { "Назначение здания, серия", b.Purpose ?? string.Empty },
            new[] { "Этажность, количество секций", (b.Floors == 0 ? string.Empty : b.Floors.ToString()) + (b.Sections != null ? ", " + b.Sections : string.Empty) },
            new[] { "Количество квартир", b.Flats ?? string.Empty },
            new[] { "Расчётное количество жителей или служащих", b.People == 0 ? string.Empty : b.People.ToString() },
            new[] { "Размещение в застройке", b.Placement ?? string.Empty },
            new[] { "Конструктивное решение", b.Structure ?? string.Empty }
        };
        rows.Add(new object[] { string.Empty, "2 Расчётные условия", string.Empty, string.Empty, string.Empty, string.Empty });
        rows.Add(new object[] { 1, "Расчётная температура наружного воздуха для проектирования теплозащиты", "tн", "°C", string.Empty, F(b.TN, 0) });
        rows.Add(new object[] { 2, "Средняя температура наружного воздуха за отопительный период", "tот", "°C", string.Empty, F(b.TOt, 1) });
        rows.Add(new object[] { 3, "Продолжительность отопительного периода", "zот", "сут/год", string.Empty, F(b.ZOt, 0) });
        rows.Add(new object[] { 4, "Градусо-сутки отопительного периода", "ГСОП", "°C·сут/год", string.Empty, F(r.Gsop, 0) });
        rows.Add(new object[] { 5, "Расчётная температура внутреннего воздуха для проектирования теплозащиты", "tв", "°C", string.Empty, F(b.TIn, 0) });
        rows.Add(new object[] { 6, "Расчётная температура чердака", "tчерд", "°C", string.Empty, F(b.TAttic, 0) });
        rows.Add(new object[] { 7, "Расчётная температура технического подполья", "tподп", "°C", string.Empty, F(b.TUnder, 0) });
        rows.Add(new object[] { string.Empty, "3 Показатели геометрические", string.Empty, string.Empty, string.Empty, string.Empty });
        rows.Add(new object[] { 8, "Сумма площадей этажей здания", "Аот", "м²", string.Empty, F(b.Aot, 1) });
        rows.Add(new object[] { 9, "Площадь жилых помещений", "Аж", "м²", string.Empty, F(b.Aliv, 1) });
        rows.Add(new object[] { 10, "Расчётная площадь (общественных зданий)", "Ар", "м²", string.Empty, F(b.Ar, 1) });
        rows.Add(new object[] { 11, "Отапливаемый объём", "Vот", "м³", string.Empty, F(r.V, 0) });
        rows.Add(new object[] { 12, "Коэффициент остеклённости фасада здания", "f", string.Empty, string.Empty, b.Glazing != null ? (object)b.Glazing : string.Empty });
        rows.Add(new object[] { 13, "Показатель компактности здания", "Kкомп", "1/м", string.Empty, F(r.Kkomp, 3) });
        rows.Add(new object[] { 14, "Общая площадь наружных ограждающих конструкций здания", "Ансум", "м²", string.Empty, F(r.Asum, 1) });
        for (var i = 0; i < fr.Count; i++)
        {
            var rr = i < (b.Fragments?.Count ?? 0) ? b.Fragments[i].Rreq : null;
            rows.Add(new object[] { string.Empty, "   " + fr[i].Name, "А", "м²", string.Empty, F(fr[i].A, 1) });
        }
        rows.Add(new object[] { string.Empty, "4 Показатели теплотехнические", string.Empty, string.Empty, string.Empty, string.Empty });
        rows.Add(new object[] { 15, "Приведённое сопротивление теплопередаче наружных ограждений, в том числе:", "Rо пр", "м²·°С/Вт", string.Empty, string.Empty });
        for (var i = 0; i < fr.Count; i++)
        {
            double? rreq = null;
            if (b.Fragments != null && i < b.Fragments.Count) rreq = b.Fragments[i].Rreq;
            rows.Add(new object[] { string.Empty, "   " + fr[i].Name, "Rо пр", "м²·°С/Вт", F(rreq, 2), F(fr[i].R, 2) });
        }
        rows.Add(new object[] { string.Empty, "5 Показатели вспомогательные", string.Empty, string.Empty, string.Empty, string.Empty });
        rows.Add(new object[] { 16, "Общий коэффициент теплопередачи здания", "Kобщ", "Вт/(м²·°С)", string.Empty, F(r.Kobsh, 3) });
        rows.Add(new object[] { 17, "Средняя кратность воздухообмена здания за отопительный период", "nв", "1/ч", string.Empty, F(r.Nv, 3) });
        rows.Add(new object[] { 18, "Удельные бытовые тепловыделения в здании", "qбыт", "Вт/м²", string.Empty, F(r.QByt, 2) });
        rows.Add(new object[] { 19, "Тарифная цена тепловой энергии для проектируемого здания", "Степл", "руб/кВт·ч", string.Empty, F(b.Price, 2) });
        rows.Add(new object[] { string.Empty, "6 Удельные характеристики", string.Empty, string.Empty, string.Empty, string.Empty });
        rows.Add(new object[] { 20, "Удельная теплозащитная характеристика здания", "kоб", "Вт/(м³·°С)", F(r.KobReq, 3), F(r.Kob, 3) });
        rows.Add(new object[] { 21, "Удельная вентиляционная характеристика здания", "kвент", "Вт/(м³·°С)", string.Empty, F(r.KVent, 3) });
        rows.Add(new object[] { 22, "Удельная характеристика бытовых тепловыделений здания", "kбыт", "Вт/(м³·°С)", string.Empty, F(r.KByt, 3) });
        rows.Add(new object[] { 23, "Удельная характеристика теплопоступлений в здание от солнечной радиации", "kрад", "Вт/(м³·°С)", string.Empty, F(r.KRad, 3) });
        rows.Add(new object[] { string.Empty, "7 Коэффициенты", string.Empty, string.Empty, string.Empty, string.Empty });
        rows.Add(new object[] { 24, "Коэффициент эффективности рекуператора", "kэф", string.Empty, string.Empty, F(r.KEf, 2) });
        rows.Add(new object[] { string.Empty, "8 Комплексные показатели расхода тепловой энергии", string.Empty, string.Empty, string.Empty, string.Empty });
        rows.Add(new object[] { 25, "Расчётная удельная характеристика расхода тепловой энергии на отопление и вентиляцию здания за отопительный период", "qот р", "Вт/(м³·°С)", string.Empty, F(r.Q, 3) });
        rows.Add(new object[] { 26, "Нормируемая удельная характеристика расхода тепловой энергии на отопление и вентиляцию здания за отопительный период", "qот тр", "Вт/(м³·°С)", F(r.QReq, 3), string.Empty });
        rows.Add(new object[] { 27, "Класс энергетической эффективности", string.Empty, string.Empty, string.Empty, r.ClsResult.Cls + " (" + r.ClsResult.Name + ")" });
        rows.Add(new object[] { 28, "Соответствует ли проект здания нормативному требованию по теплозащите", string.Empty, string.Empty, string.Empty, r.KobOk && r.ROk ? "Да" : "Нет" });
        rows.Add(new object[] { string.Empty, "9 Энергетические нагрузки здания", string.Empty, string.Empty, string.Empty, string.Empty });
        rows.Add(new object[] { 29, "Удельный расход тепловой энергии на отопление и вентиляцию здания за отопительный период", "q", "кВт·ч/(м³·год)", string.Empty, F(r.QYearV, 2) });
        rows.Add(new object[] { string.Empty, string.Empty, "q", "кВт·ч/(м²·год)", string.Empty, F(r.QYearA, 2) });
        rows.Add(new object[] { 30, "Расход тепловой энергии на отопление и вентиляцию здания за отопительный период", "Qот год", "кВт·ч/год", string.Empty, F(r.Qyear, 0) });
        rows.Add(new object[] { 31, "Общие теплопотери здания за отопительный период", "Qобщ год", "кВт·ч/год", string.Empty, F(r.Qtotal, 0) });
        return new PassportResult { Info = info, Rows = rows };
    }
}
