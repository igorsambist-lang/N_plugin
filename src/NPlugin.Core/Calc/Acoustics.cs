using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NPlugin.Core.Calc;

/// <summary>
/// Акустический расчёт систем вентиляции и кондиционирования по СП 271.1325800.2016
/// и «Пособию по акустическим расчётам оборудования систем ОВК» (Минстрой России, ФАУ ФЦС, 2020).
/// Октавные полосы 63…8000 Гц.
/// </summary>
public static class Acoustics
{
    public static readonly double[] Oct = { 63, 125, 250, 500, 1000, 2000, 4000, 8000 };
    private static readonly double[] Aw = { -26.2, -16.1, -8.6, -3.2, 0, 1.2, 1.0, -1.1 };

    private static double Lg(double x) => Math.Log(x) / Math.Log(10);

    private static double[] Zeros() => new double[8];

    private static double[] Pad(double[] r)
    {
        var o = Zeros();
        for (var i = 0; i < 8 && r != null && i < r.Length; i++) o[i] = r[i];
        return o;
    }

    /* Строка таблицы по размеру: линейная интерполяция между строками [[size, [..]], ...] */
    private static double[] ByRow(double[][] rows, double x, string mode = null)
    {
        if (x <= rows[0][0]) return Pad(Tail(rows[0]));
        var last = rows[rows.Length - 1];
        if (x >= last[0]) return Pad(Tail(last));
        for (var i = 1; i < rows.Length; i++)
        {
            if (x <= rows[i][0])
            {
                var a = Pad(Tail(rows[i - 1]));
                var b = Pad(Tail(rows[i]));
                if (mode == "floor") return x == rows[i][0] ? b : a;
                var t = (x - rows[i - 1][0]) / (rows[i][0] - rows[i - 1][0]);
                var o = Zeros();
                for (var k = 0; k < 8; k++) o[k] = a[k] + (b[k] - a[k]) * t;
                return o;
            }
        }
        return Pad(Tail(last));
    }

    /* rows в JS: [size, [значения]] — в C# храним как массив, где элемент 0 — size, остальные — значения */
    private static double[] Tail(double[] row)
    {
        var o = new double[row.Length - 1];
        Array.Copy(row, 1, o, 0, o.Length);
        return o;
    }

    /* Строка по диапазону «до x включительно» */
    private static double[] ByRange(double[][] rows, double x)
    {
        foreach (var r in rows)
            if (x <= r[0]) return Pad(Tail(r));
        return Pad(Tail(rows[rows.Length - 1]));
    }

    /* Таблица 7.1: снижение на 1 м прямых металлических воздуховодов (по Dг, мм) */
    private static readonly double[][] T71Rect =
    {
        new[] { 200.0, 0.6, 0.6, 0.45, 0.3, 0.3, 0.3, 0.3, 0.3 },
        new[] { 400.0, 0.6, 0.6, 0.45, 0.3, 0.2, 0.2, 0.2, 0.2 },
        new[] { 800.0, 0.6, 0.6, 0.3, 0.15, 0.15, 0.15, 0.15, 0.15 },
        new[] { 1600.0, 0.45, 0.3, 0.15, 0.1, 0.06, 0.06, 0.06, 0.06 }
    };
    private static readonly double[][] T71Round =
    {
        new[] { 200.0, 0.1, 0.1, 0.15, 0.15, 0.3, 0.3, 0.3, 0.3 },
        new[] { 400.0, 0.06, 0.1, 0.1, 0.15, 0.2, 0.2, 0.2, 0.2 },
        new[] { 800.0, 0.03, 0.06, 0.06, 0.1, 0.15, 0.15, 0.15, 0.15 },
        new[] { 1600.0, 0.03, 0.03, 0.03, 0.06, 0.06, 0.06, 0.06, 0.06 }
    };

    /* Таблица 7.2: прямоугольные повороты (ширина D, мм) */
    private static readonly double[][] T72None =
    {
        new[] { 125.0, 0, 0, 0, 1, 5, 7, 5, 3 }, new[] { 250.0, 0, 0, 1, 5, 7, 5, 3, 3 },
        new[] { 500.0, 0, 1, 5, 7, 5, 3, 3, 3 }, new[] { 1000.0, 1, 5, 7, 5, 3, 3, 3, 3 },
        new[] { 2000.0, 5, 7, 5, 3, 3, 3, 3, 3 }
    };
    private static readonly double[][] T72Before =
    {
        new[] { 125.0, 0, 0, 0, 1, 5, 8, 6, 8 }, new[] { 250.0, 0, 0, 1, 5, 8, 6, 8, 11 },
        new[] { 500.0, 0, 1, 5, 8, 6, 8, 11, 11 }, new[] { 1000.0, 1, 5, 8, 6, 8, 11, 11, 11 }
    };
    private static readonly double[][] T72After =
    {
        new[] { 125.0, 0, 0, 0, 1, 6, 11, 10, 10 }, new[] { 250.0, 0, 0, 1, 6, 11, 10, 10, 10 },
        new[] { 500.0, 0, 1, 6, 11, 10, 10, 10, 10 }, new[] { 1000.0, 1, 6, 11, 10, 10, 10, 10, 10 },
        new[] { 2000.0, 6, 11, 10, 10, 10, 10, 10, 10 }
    };

    /* Таблица 7.3: плавные повороты и колена с направляющими лопатками */
    private static readonly double[][] T73 =
    {
        new[] { 250.0, 0, 0, 0, 0, 1, 2, 3, 3 }, new[] { 500.0, 0, 0, 0, 1, 2, 3, 3, 3 },
        new[] { 1000.0, 0, 0, 1, 2, 3, 3, 3, 3 }, new[] { 2000.0, 0, 1, 2, 3, 3, 3, 3, 3 }
    };

    /* Таблица 7.4: граничный размер, мм, ниже которого изменение сечения считается по (16) */
    private static readonly double[] T74 = { 5000, 2500, 1400, 700, 400, 200, 100, 50 };

    /* Таблицы 7.5, 7.6: отражение от открытого конца (по √F, мм) */
    private static readonly double[][] T75 =
    {
        new[] { 25.0, 24, 22, 19, 15, 10, 6, 2, 0 }, new[] { 50.0, 22, 19, 15, 10, 5, 2, 0, 0 },
        new[] { 80.0, 20, 16, 11, 7, 3, 0 }, new[] { 100.0, 19, 14, 10, 5, 2 },
        new[] { 125.0, 18, 13, 8, 4, 1 }, new[] { 140.0, 16, 12, 8, 4, 1 },
        new[] { 160.0, 16, 11, 7, 3, 0 }, new[] { 180.0, 15, 11, 6, 2 },
        new[] { 200.0, 14, 10, 6, 2 }, new[] { 225.0, 14, 9, 5, 1 },
        new[] { 250.0, 13, 8, 4, 1 }, new[] { 280.0, 12, 8, 3, 1 },
        new[] { 315.0, 11, 7, 3, 0 }, new[] { 400.0, 10, 5, 2 },
        new[] { 450.0, 8, 5, 1 }, new[] { 500.0, 8, 4, 1 },
        new[] { 560.0, 8, 3, 1 }, new[] { 630.0, 7, 3, 1 },
        new[] { 710.0, 6, 2, 0 }, new[] { 800.0, 5, 2 },
        new[] { 900.0, 5, 2 }, new[] { 1000.0, 4, 1 }, new[] { 1250.0, 3, 0 }
    };
    private static readonly double[][] T76 =
    {
        new[] { 25.0, 37, 31, 25, 19, 13, 8, 3, 0 }, new[] { 50.0, 31, 26, 20, 14, 8, 4, 0, 0 },
        new[] { 80.0, 26, 20, 14, 8, 4, 1 }, new[] { 100.0, 24, 18, 13, 8, 3 },
        new[] { 125.0, 22, 16, 11, 6, 2 }, new[] { 140.0, 21, 15, 9, 6, 2 },
        new[] { 160.0, 20, 14, 10, 4, 1 }, new[] { 180.0, 19, 14, 8, 4, 1 },
        new[] { 200.0, 18, 13, 8, 3, 1 }, new[] { 225.0, 17, 12, 7, 2 },
        new[] { 250.0, 16, 11, 6, 2 }, new[] { 280.0, 16, 10, 6, 2 },
        new[] { 315.0, 14, 10, 4, 1 }, new[] { 400.0, 12, 8, 3 },
        new[] { 450.0, 12, 6, 2 }, new[] { 500.0, 11, 6, 2 },
        new[] { 560.0, 10, 6, 2 }, new[] { 630.0, 10, 5, 1 },
        new[] { 710.0, 8, 4, 1 }, new[] { 800.0, 8, 3, 1 },
        new[] { 900.0, 7, 3 }, new[] { 1000.0, 6, 2 }, new[] { 1250.0, 4, 1 }
    };

    /* Таблица 7.7: секции установок */
    private static readonly Dictionary<string, double[]> T77 = new Dictionary<string, double[]>
    {
        ["filter"] = new[] { 0.0, 0, 0, 0, 0, 1, 1, 1 },
        ["humidifier"] = new[] { 1.0, 3, 4, 7, 10, 11, 14, 14 },
        ["heater"] = new[] { 1.0, 1, 1, 1, 1, 1, 1, 1 },
        ["cooler"] = new[] { 1.0, 2, 3, 3, 3, 4, 3, 3 }
    };
    private static readonly Dictionary<string, string> T77N = new Dictionary<string, string>
    {
        ["filter"] = "Фильтр", ["humidifier"] = "Увлажнитель (камера орошения)",
        ["heater"] = "Воздухонагреватель", ["cooler"] = "Воздухоохладитель"
    };

    /* Таблица 6.2: поправка на присоединение воздуховода к вентилятору (по Dэ, мм) */
    private static readonly double[][] T62 =
    {
        new[] { 100.0, 19, 14, 10, 5, 2 }, new[] { 125.0, 18, 13, 8, 4, 1 },
        new[] { 140.0, 16, 12, 7, 3 }, new[] { 160.0, 15, 11, 6, 2 },
        new[] { 180.0, 15, 11, 6, 2 }, new[] { 200.0, 14, 10, 6, 2 },
        new[] { 225.0, 14, 9, 5, 1 }, new[] { 250.0, 13, 8, 4, 1 },
        new[] { 280.0, 12, 8, 3, 1 }, new[] { 315.0, 11, 7, 3 },
        new[] { 350.0, 11, 6, 2 }, new[] { 400.0, 10, 5, 2 },
        new[] { 450.0, 8, 5, 1 }, new[] { 500.0, 8, 4, 1 },
        new[] { 560.0, 8, 3, 1 }, new[] { 630.0, 7, 3, 1 },
        new[] { 710.0, 6, 2 }, new[] { 800.0, 5, 2 }, new[] { 900.0, 5, 2 },
        new[] { 1000.0, 4, 1 }, new[] { 1250.0, 3 }, new[] { 1400.0, 2 },
        new[] { 1600.0, 1 }, new[] { 2000.0, 1 }
    };

    /* Таблица А.1 (критерий шумности L) и таблица 6.1 (ΔL1 по частоте вращения) */
    public class FanDef
    {
        public string Name;
        public double[] L;          // [нагнетание, всасывание, корпус]
        public double[][] Rpm;      // [об/мин, [ΔL1 × 8]]
    }

    public static readonly Dictionary<string, FanDef> Fans = new Dictionary<string, FanDef>
    {
        ["vr80-small"] = new FanDef
        {
            Name = "ВР-80-70, ВЦ 4-70 № 2,5–4", L = new[] { 50.0, 47, 49 },
            Rpm = new[]
            {
                new[] { 1120.0, 6, 5, 7, 13, 14, 20, 25, 31 },
                new[] { 1700.0, 6, 5, 5, 10, 14, 17, 22, 27 },
                new[] { 3360.0, 7, 7, 6, 6, 11, 15, 18, 23 }
            }
        },
        ["vr80-big"] = new FanDef
        {
            Name = "ВР-80-70, ВЦ 4-70 № 5–12,5", L = new[] { 50.0, 47, 49 },
            Rpm = new[]
            {
                new[] { 450.0, 4, 6, 9, 12, 16, 23, 30, 38 },
                new[] { 600.0, 5, 5, 8, 11, 15, 20, 27, 34 },
                new[] { 800.0, 5, 4, 7, 10, 15, 18, 24, 30 },
                new[] { 1000.0, 6, 5, 5, 9, 11, 16, 22, 28 },
                new[] { 1290.0, 6, 5, 4, 8, 11, 15, 19, 27 },
                new[] { 1620.0, 7, 6, 5, 8, 11, 15, 19, 25 }
            }
        },
        ["vr86"] = new FanDef
        {
            Name = "ВР-86-77, ВЦ 4-76 № 5–12,5", L = new[] { 47.0, 44, 46 },
            Rpm = new[]
            {
                new[] { 450.0, 4, 6, 9, 12, 16, 23, 30, 38 },
                new[] { 600.0, 5, 5, 8, 11, 15, 20, 27, 34 },
                new[] { 800.0, 5, 4, 7, 10, 15, 18, 24, 30 },
                new[] { 1000.0, 6, 5, 5, 9, 11, 16, 22, 28 },
                new[] { 1290.0, 6, 5, 4, 8, 11, 15, 19, 27 },
                new[] { 1620.0, 7, 6, 5, 8, 11, 15, 19, 25 }
            }
        },
        ["vr300"] = new FanDef
        {
            Name = "ВР-300-45, ВЦ 14-46", L = new[] { 51.0, 48, 50 },
            Rpm = new[]
            {
                new[] { 720.0, 8, 6, 5, 6, 14, 18, 22, 27 },
                new[] { 985.0, 9, 7, 6, 5, 13, 17, 21, 25 },
                new[] { 1455.0, 10, 8, 6, 5, 7, 14, 18, 23 },
                new[] { 2900.0, 12, 10, 8, 6, 5, 7, 14, 18 }
            }
        },
        ["vr100"] = new FanDef
        {
            Name = "ВР-100-45, ЦП 7-40", L = new[] { 55.0, 50, 53 },
            Rpm = new[]
            {
                new[] { 700.0, 4, 6, 9, 13, 17, 21, 26, 31 },
                new[] { 1400.0, 6, 6, 6, 9, 13, 17, 21, 26 },
                new[] { 2600.0, 9, 6, 6, 6, 9, 13, 17, 21 }
            }
        },
        ["vr132"] = new FanDef
        {
            Name = "ВР-132-30, ВВД", L = new[] { 57.0, 49, 53 },
            Rpm = new[]
            {
                new[] { 700.0, 4, 6, 9, 13, 17, 21, 26, 31 },
                new[] { 1400.0, 6, 6, 6, 9, 13, 17, 21, 26 },
                new[] { 1900.0, 9, 6, 6, 6, 9, 13, 17, 21 }
            }
        },
        ["vr10"] = new FanDef
        {
            Name = "ВЦ 10-28 (ВР-10-28)", L = new[] { 55.0, 50, 53 },
            Rpm = new[] { new[] { 3000.0, 12, 4, 11, 8, 9, 10, 14, 18 } }
        },
        ["vo14"] = new FanDef
        {
            Name = "Осевой ВО-14-320, ВО-06-300", L = new[] { 49.0, 49, 49 },
            Rpm = new[]
            {
                new[] { 1400.0, 13, 8, 8, 5, 7, 9, 15, 23 },
                new[] { 2800.0, 18, 13, 8, 8, 5, 7, 9, 15 },
                new[] { 3000.0, 23, 18, 13, 8, 8, 5, 7, 9 }
            }
        }
    };

    /* Множитель μ (ф. (22)) по объёму помещения */
    private static readonly double[][] Mu =
    {
        new[] { 200.0, 0.8, 0.75, 0.7, 0.8, 1, 1.4, 1.8, 2.5 },
        new[] { 1000.0, 0.65, 0.62, 0.64, 0.75, 1, 1.5, 2.4, 4.2 },
        new[] { 1e12, 0.5, 0.5, 0.55, 0.7, 1, 1.6, 3, 6 }
    };
    private static readonly Dictionary<string, double> B1000 = new Dictionary<string, double> { ["1"] = 20, ["2"] = 10, ["3"] = 6, ["4"] = 1.5 };

    public static readonly string[][] RoomTypes =
    {
        new[] { "1", "С небольшим количеством людей, жёсткая мебель (V/20)" },
        new[] { "2", "С жёсткой мебелью и людьми, небольшим количеством мягкой мебели (V/10)" },
        new[] { "3", "С большим количеством людей и мягкой мебелью; кабинеты (V/6)" },
        new[] { "4", "С звукопоглощающей облицовкой потолка и части стен (V/1,5)" }
    };

    /* Таблица 5.1: допустимые уровни (63…8000, LAэкв, LAмакс) */
    private static readonly Dictionary<string, double[]> R = new Dictionary<string, double[]>
    {
        ["r1"] = new[] { 74.0, 65, 58, 53, 50, 47, 45, 44, 55, 70 },
        ["r2"] = new[] { 78.0, 69, 63, 58, 55, 52, 50, 49, 60, 75 },
        ["r5d"] = new[] { 54.0, 43, 35, 29, 25, 22, 20, 18, 30, 45 },
        ["r5n"] = new[] { 46.0, 34, 26, 19, 15, 12, 9, 8, 20, 35 },
        ["r7"] = new[] { 58.0, 47, 40, 34, 30, 27, 25, 23, 35, 50 },
        ["r9n"] = new[] { 50.0, 39, 30, 24, 20, 17, 15, 13, 25, 40 },
        ["r10d"] = new[] { 62.0, 52, 44, 39, 35, 32, 30, 28, 40, 55 },
        ["r13"] = new[] { 66.0, 56, 49, 44, 40, 37, 35, 33, 45, 60 },
        ["r14"] = new[] { 70.0, 61, 54, 49, 45, 42, 40, 38, 50, 65 },
        ["r16"] = new[] { 50.0, 39, 30, 24, 20, 17, 15, 13, 25, 0 }
    };

    public class RoomCat
    {
        public string Key, Title;
        public double[] L;      // 8 октав + LAэкв + LAмакс
    }

    public static readonly List<RoomCat> Cats = new List<RoomCat>
    {
        new RoomCat { Key = "office", Title = "Офисы, рабочие помещения, конструкторские бюро (п. 13)", L = R["r13"] },
        new RoomCat { Key = "admin", Title = "Административные, лаборатории, кабинеты управлений (п. 1)", L = R["r1"] },
        new RoomCat { Key = "dispatch", Title = "Диспетчерские, кабины наблюдения (п. 2)", L = R["r2"] },
        new RoomCat { Key = "ward", Title = "Палаты больниц, санаториев — день (п. 5)", L = R["r5d"] },
        new RoomCat { Key = "ward-n", Title = "Палаты больниц, санаториев — ночь (п. 5)", L = R["r5n"] },
        new RoomCat { Key = "med", Title = "Операционные, кабинеты врачей (п. 6)", L = R["r5d"] },
        new RoomCat { Key = "class", Title = "Классы, учебные аудитории, конференц-залы (п. 7)", L = R["r7"] },
        new RoomCat { Key = "music", Title = "Музыкальные классы (п. 8)", L = R["r5d"] },
        new RoomCat { Key = "flat", Title = "Жилые комнаты квартир — день (п. 9)", L = R["r7"] },
        new RoomCat { Key = "flat-n", Title = "Жилые комнаты квартир — ночь (п. 9)", L = R["r9n"] },
        new RoomCat { Key = "dorm", Title = "Общежития — день (п. 10)", L = R["r10d"] },
        new RoomCat { Key = "dorm-n", Title = "Общежития — ночь (п. 10)", L = R["r5d"] },
        new RoomCat { Key = "hotelA", Title = "Номера гостиниц категории А (п. 11)", L = R["r5d"] },
        new RoomCat { Key = "hotelB", Title = "Номера гостиниц категории Б (п. 11)", L = R["r7"] },
        new RoomCat { Key = "hotelC", Title = "Номера гостиниц категории В (п. 11)", L = R["r10d"] },
        new RoomCat { Key = "kinder", Title = "Спальни детских садов, домов отдыха — день (п. 12)", L = R["r7"] },
        new RoomCat { Key = "cafe", Title = "Кафе, рестораны, столовые (п. 14)", L = R["r14"] },
        new RoomCat { Key = "foyer", Title = "Фойе театров и концертных залов (п. 15)", L = new[] { 62.0, 52, 44, 39, 35, 32, 30, 28, 40, 0 } },
        new RoomCat { Key = "theatre", Title = "Зрительные залы театров, концертные залы (п. 16)", L = R["r16"] },
        new RoomCat { Key = "hall", Title = "Многоцелевые залы, кинотеатры (п. 17)", L = new[] { 54.0, 43, 35, 29, 25, 22, 20, 18, 30, 0 } },
        new RoomCat { Key = "sport", Title = "Спортивные залы, бассейны (п. 19)", L = new[] { 62.0, 52, 44, 39, 35, 32, 30, 28, 40, 45 } },
        new RoomCat { Key = "shop", Title = "Торговые залы, вокзалы, залы ожидания (п. 20)", L = new[] { 74.0, 65, 58, 53, 50, 47, 45, 44, 55, 65 } }
    };

    public static RoomCat Cat(string key)
    {
        foreach (var c in Cats)
            if (c.Key == key) return c;
        return Cats[0];
    }

    /// <summary>Категория по названию помещения (автоподстановка).</summary>
    public static string GuessCat(string name)
    {
        var s = (name ?? string.Empty).ToLowerInvariant();
        var rules = new (string Pattern, string Cat)[]
        {
            ("операц|врач|процедур|приёмн|приемн", "med"), ("палат", "ward"),
            ("класс|аудитор|конференц|переговор|лекц|учебн", "class"), ("музык", "music"),
            ("спальн|жил|гостин(?!иц)|детск", "flat"), ("номер|гостиниц", "hotelB"),
            ("общежит", "dorm"), ("кафе|ресторан|столов|бар|обеден", "cafe"), ("фойе", "foyer"),
            ("зрительн|концерт|театр", "theatre"), ("кинозал|кинотеатр|многоцел|актов", "hall"),
            ("спорт|бассейн|тренаж", "sport"), ("торгов|магазин|вокзал|ожидан", "shop"),
            ("диспетч", "dispatch"), ("лаборат|директор|руководит|администр", "admin"),
            ("офис|кабинет|рабоч|бюро|open|опен", "office")
        };
        foreach (var r in rules)
            if (Regex.IsMatch(s, r.Pattern)) return r.Cat;
        return string.Empty;
    }

    /* ---------- Источник: вентилятор ---------- */
    public class FanInput
    {
        public double[] Lw;        // каталог [8]
        public string Type;
        public string Side;        // 'out' | 'in' | 'case'
        public double P = 300;
        public double Q = 1000;    // м³/ч
        public double Rpm;
        public string Mode;        // 'max' | 'near' | 'far'
        public double De;          // мм — для поправки ΔL2
        public bool NoDL2;
        public bool Ceil = true;
    }

    public class FanResult
    {
        public double[] Lw = Zeros();
        public double[] DL2 = Zeros();
        public double[] DL1;
        public double LwTot;
        public string Src;
    }

    public static FanResult Fan(FanInput f)
    {
        f = f ?? new FanInput();
        var outp = new FanResult();
        if (f.Lw != null && f.Lw.Length > 0)
        {
            for (var k = 0; k < 8; k++) outp.Lw[k] = f.Lw[k];
            outp.Src = "каталог";
        }
        else
        {
            var fan = f.Type != null && Fans.TryGetValue(f.Type, out var ff) ? ff : Fans["vr80-big"];
            var side = f.Side == "in" ? 1 : f.Side == "case" ? 2 : 0;
            var P = Math.Max(1, f.P);
            var Q = Math.Max(1e-3, f.Q / 3600);
            var dReg = f.Mode == "near" ? 2 : f.Mode == "far" ? 4 : 0;
            var lwTot = fan.L[side] + 25 * Lg(P) + 10 * Lg(Q) + dReg;
            var rpmDefault = fan.Rpm[Math.Min(1, fan.Rpm.Length - 1)][0];
            var dL1 = ByRange(fan.Rpm, f.Rpm != 0 ? f.Rpm : rpmDefault);
            for (var k = 0; k < 8; k++) outp.Lw[k] = lwTot - dL1[k];
            outp.LwTot = lwTot;
            outp.DL1 = dL1;
            outp.Src = "критерий шумности " + fan.Name + " (СП 271, ф. (1), табл. А.1, 6.1)";
        }
        if (f.De > 0 && !f.NoDL2)
        {
            outp.DL2 = ByRow(T62, f.De);
            if (f.Ceil)
                for (var k = 0; k < 8; k++) outp.DL2[k] = Math.Ceiling(outp.DL2[k] - 1e-6);
            for (var k = 0; k < 8; k++) outp.Lw[k] += outp.DL2[k];
        }
        return outp;
    }

    /* ---------- Элементы сети ---------- */
    public static double Dh(El e)
    {
        if (e.Shape == "round" || (e.D != 0 && e.A == 0)) return e.D;
        var a = e.A;
        var b = e.B == 0 ? a : e.B;
        return a + b > 0 ? 2 * a * b / (a + b) : 0;
    }

    public static double Area(El e)
    {
        if (e.F != 0) return e.F;
        if (e.Shape == "round" || (e.D != 0 && e.A == 0))
        {
            var d = e.D / 1000;
            return Math.PI * d * d / 4;
        }
        return e.A / 1000 * (e.B == 0 ? e.A : e.B) / 1000;
    }

    private static double MinSide(El e)
    {
        if (e.Shape == "round" || (e.D != 0 && e.A == 0)) return e.D;
        return Math.Min(e.A, e.B == 0 ? e.A : e.B);
    }

    /// <summary>Элемент сети для расчёта УЗМ.</summary>
    public class El
    {
        public string Kind;     // duct | bend | smooth | change | branch | end | ahu | silencer | custom
        public string Shape;
        public double A, B, D;
        public double F;
        public double L;        // длина воздуховода, м
        public bool Insulated;
        public double Angle = 90;
        public double W;
        public string Lining;   // 'none' | 'before' | 'after'
        public double N = 1;
        public double M;        // change: F1/F2
        public El From, To;     // change
        public double S;
        public double Fsum, Fn, F0;   // branch
        public bool Turn;
        public double Sq;       // end: √F, мм
        public string Mount;    // end: 'out' — наружный
        public string Part;     // ahu
        public double[] DL;     // silencer/custom
        public string Title;
        public bool Ceil = true;
    }

    public class ElementResult
    {
        public string Name;
        public double[] DL;
    }

    /// <summary>Снижение УЗМ в элементе, дБ по 8 октавам.</summary>
    public static ElementResult Element(El e)
    {
        var o = Zeros();
        var name = string.Empty;
        switch (e.Kind)
        {
            case "duct":
            {
                var round = e.Shape == "round" || (e.D != 0 && e.A == 0);
                var D = Dh(e);
                var row = ByRange(round ? T71Round : T71Rect, D);
                var l = e.L;
                var f2 = e.Insulated ? 2 : 1;
                for (var k = 0; k < 8; k++) o[k] = row[k] * l * f2;
                name = "Воздуховод " + (round ? "Ø" + e.D : e.A + "×" + (e.B == 0 ? e.A : e.B)) + ", " + OvMath.Round(l, 1) + " м" + (e.Insulated ? " (с изоляцией)" : string.Empty);
                break;
            }
            case "bend":
            {
                var ang = e.Angle == 0 ? 90 : e.Angle;
                var w = e.W;
                name = "Поворот прямоугольный " + OvMath.Round(w, 0) + " мм, " + OvMath.Round(ang, 0) + "°";
                if (ang > 45 + 1e-6)
                    o = ByRow(e.Lining == "before" ? T72Before : e.Lining == "after" ? T72After : T72None, w, "floor");
                break;
            }
            case "smooth":
            {
                var ang2 = e.Angle == 0 ? 90 : e.Angle;
                var w2 = e.W;
                var n = Math.Max(1, e.N == 0 ? 1 : e.N);
                name = (n > 1 ? n + " плавных поворота " : "Плавный поворот ") + OvMath.Round(w2, 0) + " мм";
                if (ang2 > 45 + 1e-6)
                {
                    var r3 = ByRange(T73, w2);
                    for (var k = 0; k < 8; k++) o[k] = r3[k] * n;
                }
                break;
            }
            case "change":
            {
                var m = e.M != 0 ? e.M : Area(e.From) / Area(e.To);
                var s = e.S != 0 ? e.S : MinSide(e.From ?? new El());
                name = (m > 1 ? "Сужение" : "Расширение") + " m = " + OvMath.Round(m, 2);
                for (var k = 0; k < 8; k++)
                    o[k] = s < T74[k] ? 10 * Lg((m + 1) * (m + 1) / (4 * m)) : (m > 1 ? 10 * Lg(m) : 0);
                break;
            }
            case "branch":
            {
                var fs = e.Fsum;
                var fn = e.Fn;
                var m2 = e.M != 0 ? e.M : e.F0 / fs;
                var v = 10 * Lg((m2 + 1) * (m2 + 1) / (4 * m2)) + 10 * Lg(fs / fn);
                for (var k = 0; k < 8; k++) o[k] = v;
                name = "Разветвление m = " + OvMath.Round(m2, 2) + ", Fотв = " + OvMath.Round(fn, 3) + " м²";
                if (e.Turn)
                {
                    var rb = ByRow(T72None, e.W, "floor");
                    for (var k = 0; k < 8; k++) o[k] += rb[k];
                    name += " с поворотом";
                }
                break;
            }
            case "end":
            {
                var sq = e.Sq != 0 ? e.Sq : Math.Sqrt(Area(e)) * 1000;
                o = ByRow(e.Mount == "out" ? T76 : T75, sq);
                name = "Отражение от конца " + (e.Title ?? string.Empty) + " (√F = " + OvMath.Round(sq, 0) + " мм)";
                break;
            }
            case "ahu":
                o = Pad(T77.TryGetValue(e.Part ?? string.Empty, out var tv) ? tv : Zeros());
                name = "Секция установки: " + (T77N.TryGetValue(e.Part ?? string.Empty, out var tn) ? tn : e.Part);
                break;
            case "silencer":
            case "custom":
                o = Pad(e.DL);
                name = e.Title ?? (e.Kind == "silencer" ? "Шумоглушитель" : "Элемент");
                break;
            default:
                name = e.Kind;
                break;
        }
        if (e.Ceil)
            for (var k = 0; k < 8; k++) o[k] = Math.Ceiling(Math.Max(0, o[k]) - 1e-6);
        return new ElementResult { Name = e.Kind == "end" ? name : (e.Title ?? name), DL = o };
    }

    public class PathResult
    {
        public List<ElementResult> Rows = new List<ElementResult>();
        public double[] Total = Zeros();
        public double[] Out = Zeros();
    }

    public static PathResult Path(double[] lw, List<El> els, bool ceil = true)
    {
        var outp = new PathResult();
        foreach (var e in els ?? new List<El>())
        {
            e.Ceil = ceil;
            var r = Element(e);
            outp.Rows.Add(r);
            for (var k = 0; k < 8; k++) outp.Total[k] += r.DL[k];
        }
        for (var k = 0; k < 8; k++) outp.Out[k] = lw[k] - outp.Total[k];
        return outp;
    }

    /* ---------- Помещение ---------- */
    public static double[] BOf(double v, string type)
    {
        var b0 = v / (B1000.TryGetValue(type ?? "3", out var b) ? b : 6);
        var mu = ByRange(Mu, v);
        var o = Zeros();
        for (var k = 0; k < 8; k++) o[k] = b0 * mu[k];
        return o;
    }

    private static readonly Dictionary<string, double> Spos = new Dictionary<string, double>
    {
        ["free"] = 4, ["wall"] = 2, ["edge"] = 1, ["corner"] = 0.5
    };

    public static readonly string[][] Pos =
    {
        new[] { "wall", "В середине стены или потолка (S = 2πr²)" },
        new[] { "edge", "У ребра — стык стены и потолка (S = πr²)" },
        new[] { "corner", "В углу (S = πr²/2)" },
        new[] { "free", "В пространстве (S = 4πr²)" }
    };

    private static double Sof(double r, string pos) => (Spos.TryGetValue(pos ?? "wall", out var k) ? k : 2) * Math.PI * r * r;

    public class RoomInput
    {
        public double V = 100;
        public string Type;
        public object Phi;      // double или double[8]
        public string Pos;
        public bool Small;
    }

    public class Source
    {
        public double[] Lw;
        public double R = 2;
        public string Pos;
        public object Phi;
        public double X, Y;
    }

    public class RoomResult
    {
        public double[] L = Zeros();
        public double[] B;
        public bool Small;
    }

    /// <summary>Уровни в помещении: (21)/(25) — один источник, (26) — несколько.</summary>
    public static RoomResult RoomAc(RoomInput room, List<Source> srcs)
    {
        var V = room.V == 0 ? 100 : room.V;
        var B = BOf(V, room.Type ?? "3");
        var L = Zeros();
        var rmin = double.PositiveInfinity;
        foreach (var s in srcs ?? new List<Source>())
            rmin = Math.Min(rmin, Math.Max(0.1, s.R == 0 ? 2 : s.R));
        var small = room.Small && V <= 120 && rmin >= 2 && (srcs?.Count ?? 0) == 1;
        for (var k = 0; k < 8; k++)
        {
            var e = 0.0;
            foreach (var s in srcs ?? new List<Source>())
            {
                var r = Math.Max(0.1, s.R == 0 ? 2 : s.R);
                var w = Math.Pow(10, s.Lw[k] / 10);
                object phi = s.Phi ?? room.Phi;
                double ph = 1;
                if (phi is double[] arr) ph = k < arr.Length ? arr[k] : 1;
                else if (phi is double one) ph = one;
                var dir = r <= 5 * rmin + 1e-9 ? ph / Sof(r, s.Pos ?? room.Pos) : 0;
                e += w * (dir + 4 / B[k]);
            }
            L[k] = small ? srcs[0].Lw[k] - 10 * Lg(B[k]) + 6 : 10 * Lg(e);
        }
        return new RoomResult { L = L, B = B, Small = small };
    }

    public static double LA(double[] l)
    {
        var s = 0.0;
        for (var k = 0; k < 8; k++) s += Math.Pow(10, (l[k] + Aw[k]) / 10);
        return 10 * Lg(s);
    }

    public static double Sum(double[] arr)
    {
        var s = 0.0;
        foreach (var x in arr) s += Math.Pow(10, x / 10);
        return 10 * Lg(s);
    }

    public class CalcResult
    {
        public FanResult Fan;
        public PathResult Path;
        public RoomResult Room;
        public double[] L = new double[8];
        public double[] Lexact = new double[8];
        public double LA;
        public double[] Allowed = new double[8];
        public double LAallowed, LAmax;
        public RoomCat Cat;
        public double[] Req = new double[8];
        public bool Ok;
        public double Worst;
    }

    /// <summary>Полный расчёт одной ветви: вентилятор → элементы → помещение → сравнение с нормой.</summary>
    public static CalcResult Calc(FanInput fanIn, List<El> elements, RoomInput room, string cat,
        List<Source> grilles = null, double r = 2, string pos = null, object phi = null)
    {
        var fan = Fan(fanIn);
        var path = Path(fan.Lw, elements ?? new List<El>());
        var srcs = grilles != null && grilles.Count > 0
            ? grilles
            : new List<Source> { new Source { Lw = path.Out, R = r == 0 ? 2 : r, Pos = pos, Phi = phi } };
        var rm = RoomAc(room ?? new RoomInput(), srcs);
        var c = Cat(cat);
        var Lr = new double[8];
        var req = new double[8];
        var worst = 0.0;
        for (var k = 0; k < 8; k++)
        {
            Lr[k] = Math.Round(rm.L[k]);
            req[k] = Math.Max(0, Lr[k] - c.L[k]);
            worst = Math.Max(worst, req[k]);
        }
        var la = LA(rm.L);
        var outp = new CalcResult
        {
            Fan = fan, Path = path, Room = rm, L = Lr, Lexact = rm.L, LA = la,
            Allowed = new double[8], LAallowed = c.L[8], LAmax = c.L[9], Cat = c, Req = req,
            Ok = worst <= 0 && la <= c.L[8] + 0.5, Worst = worst
        };
        Array.Copy(c.L, 0, outp.Allowed, 0, 8);
        return outp;
    }

    /* ---------- Шумоглушители: приложение В СП 271 (таблицы — JSON-ресурсы) ---------- */
    public class PlateDef
    {
        public double T, S, P;              // толщина пластин, просвет, фактор свободной площади
        public Dictionary<string, double[]> L;   // длина → ΔL [8 октав]
    }

    public static class Silencers
    {
        private static Dictionary<int, Dictionary<string, double[]>> _round;
        private static Dictionary<string, Dictionary<string, double[]>> _rect;
        private static List<PlateDef> _plates;
        private static Dictionary<string, double> _channelTh;
        private static Dictionary<string, double[]> _channelDl;

        public static Dictionary<int, Dictionary<string, double[]>> Round
        {
            get
            {
                if (_round == null) Load();
                return _round;
            }
        }

        public static Dictionary<string, Dictionary<string, double[]>> Rect
        {
            get
            {
                if (_rect == null) Load();
                return _rect;
            }
        }

        public static List<PlateDef> Plates
        {
            get
            {
                if (_plates == null) Load();
                return _plates;
            }
        }

        public static Dictionary<string, double> ChannelTh
        {
            get
            {
                if (_channelTh == null) Load();
                return _channelTh;
            }
        }

        public static Dictionary<string, double[]> ChannelDl
        {
            get
            {
                if (_channelDl == null) Load();
                return _channelDl;
            }
        }

        private static void Load()
        {
            lock (typeof(Silencers))
            {
                if (_round != null) return;
                var round = new Dictionary<int, Dictionary<string, double[]>>();
                foreach (var kv in CalcData.SilencersRound.RootElement.EnumerateObject())
                {
                    var table = new Dictionary<string, double[]>();
                    foreach (var len in kv.Value.EnumerateObject())
                        table[len.Name] = ToArr(len.Value);
                    round[int.Parse(kv.Name)] = table;
                }
                _round = round;

                var rect = new Dictionary<string, Dictionary<string, double[]>>();
                foreach (var kv in CalcData.SilencersRect.RootElement.EnumerateObject())
                {
                    var table = new Dictionary<string, double[]>();
                    foreach (var len in kv.Value.EnumerateObject())
                        table[len.Name] = ToArr(len.Value);
                    rect[kv.Name] = table;
                }
                _rect = rect;

                var plates = new List<PlateDef>();
                foreach (var p in CalcData.SilencersPlate.RootElement.EnumerateArray())
                {
                    var table = new Dictionary<string, double[]>();
                    foreach (var len in p.GetProperty("L").EnumerateObject())
                        table[len.Name] = ToArr(len.Value);
                    plates.Add(new PlateDef
                    {
                        T = p.GetProperty("t").GetDouble(),
                        S = p.GetProperty("s").GetDouble(),
                        P = p.GetProperty("p").GetDouble(),
                        L = table
                    });
                }
                _plates = plates;

                var chTh = new Dictionary<string, double>();
                var chDl = new Dictionary<string, double[]>();
                foreach (var kv in CalcData.SilencersChannel.RootElement.EnumerateObject())
                {
                    // значение: [толщина ЗПМ, [ΔL × 8]]
                    chTh[kv.Name] = kv.Value[0].GetDouble();
                    chDl[kv.Name] = ToArr(kv.Value[1]);
                }
                _channelTh = chTh;
                _channelDl = chDl;
            }
        }

        private static double[] ToArr(JsonElement el)
        {
            var a = new double[el.GetArrayLength()];
            for (var i = 0; i < a.Length; i++) a[i] = el[i].GetDouble();
            return a;
        }
    }

    /// <summary>Таблица В.5: допустимая скорость в глушителе перед помещением.</summary>
    public static double VAllow(double dBA)
        => OvMath.Interp(new[] { 25.0, 30, 40, 50, 55, 70 }, new[] { 2.5, 3, 5, 7, 9, 14 }, Math.Max(25, Math.Min(70, dBA == 0 ? 40 : dBA)));

    private static double ZetaPlate(double p, bool fair)
        => OvMath.Interp(new[] { 0.25, 0.3, 0.4, 0.5, 0.6 }, fair ? new[] { 0.72, 0.64, 0.49, 0.38, 0.27 } : new[] { 0.95, 0.85, 0.65, 0.5, 0.35 }, p);

    private static double LamOf(double dg)
        => OvMath.Interp(new[] { 0.1, 0.2, 0.4, 0.6, 1.0, 1.5 }, new[] { 0.06, 0.05, 0.04, 0.03, 0.025, 0.025 }, Math.Max(0.1, Math.Min(1.5, dg)));

    private static bool Meets(double[] dL, double[] req)
    {
        for (var k = 0; k < 8; k++)
            if (dL[k] + 1e-9 < req[k]) return false;
        return true;
    }

    private static double[] SumArr(double[] a, int n)
    {
        var o = Zeros();
        for (var k = 0; k < 8; k++) o[k] = a[k] * n;
        return o;
    }

    public class SilencerCand
    {
        public string Type, Size, Src;
        public double Len, Ffree, Dg, Zeta;
        public int Sections, Plates;
        public double[] DL;
        public double V, DP;
        public bool Vok;
    }

    public class SilencerResult
    {
        public bool Need;
        public double[] Req = new double[8];
        public List<SilencerCand> List = new List<SilencerCand>();
        public SilencerCand Best;
        public double Vmax;
        public string Note;
    }

    /// <summary>Подбор шумоглушителя по требуемому снижению (прил. В СП 271).</summary>
    public static SilencerResult Silencer(double[] reqIn, string shape = null, double a = 0, double b = 0,
        double d = 0, double l = 1000, double dBA = 40, double margin = 0, double vmax = 0, bool fair = false)
    {
        var req = Zeros();
        var marginV = margin;
        var L = l / 3600;
        const double rho = 1.2;
        for (var k = 0; k < 8; k++)
        {
            var r0 = reqIn != null && k < reqIn.Length ? reqIn[k] : 0;
            req[k] = Math.Max(0, r0 + (r0 > 0 ? marginV : 0));
        }
        var vmaxV = vmax != 0 ? vmax : VAllow(dBA);
        var round = shape == "round";
        var any = false;
        foreach (var r in req) if (r > 0) any = true;
        if (!any)
            return new SilencerResult { Need = false, Req = req, Vmax = vmaxV, Note = "Снижение шума не требуется." };
        var cands = new List<SilencerCand>();
        void Push(SilencerCand c)
        {
            c.V = L / c.Ffree;
            c.DP = (c.Zeta + LamOf(c.Dg) * c.Len / c.Dg) * rho * c.V * c.V / 2;
            c.Vok = c.V <= vmaxV + 1e-9;
            cands.Add(c);
        }
        if (round)
        {
            var dd = 0;
            foreach (var x in new[] { 125, 200, 250, 315, 400, 500 })
                if (x >= d - 1e-6) { dd = x; break; }
            if (dd > 0)
            {
                foreach (var len in new[] { 0.5, 1.0, 1.5, 2.0 })
                {
                    if (!Silencers.Round.TryGetValue(dd, out var table)) break;
                    if (!table.TryGetValue(Lk(len), out var f)) continue;
                    if (Meets(f, req))
                    {
                        Push(new SilencerCand
                        {
                            Type = "Трубчатый круглый", Size = "Ø" + dd, Len = len, DL = (double[])f.Clone(),
                            Ffree = Math.PI * dd * dd / 4e6, Dg = dd / 1000.0, Zeta = 0, Sections = 1,
                            Src = "СП 271, табл. В.1"
                        });
                        break;
                    }
                }
            }
        }
        else
        {
            var sk = Math.Max(a, b) + "x" + Math.Min(a, b);
            if (Silencers.Rect.TryGetValue(sk, out var table2))
            {
                foreach (var len in new[] { 0.5, 1.0, 1.5, 2.0 })
                {
                    if (!table2.TryGetValue(Lk(len), out var f2)) continue;
                    if (Meets(f2, req))
                    {
                        Push(new SilencerCand
                        {
                            Type = "Трубчатый прямоугольный", Size = sk.Replace('x', '×'), Len = len,
                            DL = (double[])f2.Clone(), Ffree = a * b / 1e6, Dg = 2 * a * b / (a + b) / 1000,
                            Zeta = 0, Sections = 1, Src = "СП 271, табл. В.2"
                        });
                        break;
                    }
                }
            }
            if (Silencers.ChannelDl.TryGetValue(sk, out var chDl) && Silencers.ChannelTh.TryGetValue(sk, out var chTh))
            {
                for (var n = 1; n <= 3; n++)
                {
                    var f4 = SumArr(chDl, n);
                    if (!Meets(f4, req)) continue;
                    var hh = Math.Min(a, b);
                    var ww = Math.Max(a, b);
                    var half = ww - chTh;
                    Push(new SilencerCand
                    {
                        Type = "Канальный", Size = sk.Replace('x', '×') + (n > 1 ? " × " + n + " секции" : string.Empty),
                        Len = 0.9 * n, DL = f4, Ffree = half * hh / 1e6,
                        Dg = 2 * half * hh / (half + hh) / 1000, Zeta = ZetaPlate(half / ww, fair),
                        Sections = n, Src = "СП 271, табл. В.4"
                    });
                    break;
                }
            }
        }
        /* пластинчатые — для любого сечения */
        foreach (var pl in Silencers.Plates)
        {
            foreach (var len in new[] { 0.75, 1.0, 1.5, 2.0, 2.5, 3.0 })
            {
                if (!pl.L.TryGetValue(Lk(len), out var f3)) continue;
                var sec = 1;
                if (!Meets(f3, req))
                {
                    if (len == 3 && Meets(SumArr(f3, 2), req)) sec = 2;
                    else continue;
                }
                var fBody = L / (vmaxV * pl.P);
                var h0 = round ? Math.Max(d, 200) : Math.Max(b, 200);
                var wd = Math.Max(round ? d : a, fBody * 1e6 / h0);
                var pitch = pl.T + pl.S;
                var nCh = Math.Max(1, (int)Math.Ceiling(wd / pitch));
                var w = nCh * pitch;
                var fFree = nCh * pl.S * h0 / 1e6;
                Push(new SilencerCand
                {
                    Type = "Пластинчатый " + pl.T + "/" + pl.S, Size = w + "×" + h0,
                    Len = len * sec, DL = SumArr(f3, sec), Ffree = fFree,
                    Dg = 2 * pl.S * h0 / (pl.S + h0) / 1000, Zeta = ZetaPlate(pl.P, fair),
                    Sections = sec, Plates = nCh,
                    Src = "СП 271, табл. В.3" + (sec > 1 ? " (2 секции по 3 м с разрывом)" : string.Empty)
                });
                break;
            }
        }
        cands.Sort((x, y) =>
        {
            if (x.Vok != y.Vok) return x.Vok ? -1 : 1;
            var sx = x.Len + x.DP / 100;
            var sy = y.Len + y.DP / 100;
            return sx.CompareTo(sy);
        });
        var best = cands.Count > 0 ? cands[0] : null;
        var note = best != null ? string.Empty
            : "Требуемое снижение больше, чем дают глушители приложения В: увеличьте сечение, снизьте скорость или разнесите глушители по ветвям.";
        if (best != null && !best.Vok)
            note = "Скорость в глушителе " + OvMath.Round(best.V, 1) + " м/с больше допустимой " + OvMath.Round(vmaxV, 1) + " м/с (табл. В.5) — нужен корпус большего сечения.";
        return new SilencerResult { Need = true, Req = req, List = cands, Best = best, Vmax = vmaxV, Note = note };
    }

    private static string Lk(double x)
        => x == 0.5 ? "0.5" : x == 0.75 ? "0.75" : x == 1.5 ? "1.5" : x == 2.5 ? "2.5" : ((int)Math.Round(x)).ToString();
}
