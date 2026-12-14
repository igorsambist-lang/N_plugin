using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using NPlugin.Core.Calc;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.ViewModels;

/// <summary>Поле ввода калькулятора.</summary>
public class CalcFieldVm : ViewModelBase
{
    public string Key { get; }
    public string Label { get; }
    public string Unit { get; }
    public string[] Options { get; }

    private string _value;
    public string Value
    {
        get => _value;
        set => SetProperty(ref _value, value);
    }

    public bool IsSelect => Options != null;

    public CalcFieldVm(string key, string label, string unit, string def, string[] options = null)
    {
        Key = key;
        Label = label;
        Unit = unit;
        Options = options;
        _value = def;
    }
}

/// <summary>Строка результата.</summary>
public class CalcResultRow
{
    public string Label { get; set; }
    public string Value { get; set; }
    public string Unit { get; set; }
}

/// <summary>Описание одного калькулятора.</summary>
public class CalcDef
{
    public string Title { get; set; }
    public CalcField[] Fields { get; set; }

    /// <summary>Запуск: вход — необработанные значения полей; результат — строки [подпись, значение, ед.].</summary>
    public Func<Dictionary<string, string>, List<CalcResultRow>> Run { get; set; }
}

public class CalcField
{
    public string Key { get; set; }
    public string Label { get; set; }
    public string Unit { get; set; }
    public string Def { get; set; }
    public string[] Options { get; set; }
}

/// <summary>
/// Окно инженерных калькуляторов (порт расчётного ядра NPlugin.Core.Calc, сверено с PRO-Z ОВ 2.3):
/// ручная проверка всех расчётных функций внутри Revit без модели.
/// </summary>
public class CalcsViewModel : ViewModelBase
{
    public ObservableCollection<CalcDef> Calculators { get; }
    public ObservableCollection<CalcFieldVm> Fields { get; } = new ObservableCollection<CalcFieldVm>();
    public ObservableCollection<CalcResultRow> Results { get; } = new ObservableCollection<CalcResultRow>();

    private CalcDef _selected;
    public CalcDef Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value) && value != null)
            {
                Fields.Clear();
                Results.Clear();
                foreach (var f in value.Fields)
                    Fields.Add(new CalcFieldVm(f.Key, f.Label, f.Unit, f.Def, f.Options));
            }
        }
    }

    public RelayCommand CalculateCommand { get; }

    public CalcsViewModel()
    {
        Calculators = new ObservableCollection<CalcDef>(Registry());
        CalculateCommand = new RelayCommand(_ => RunCurrent());
    }

    private void RunCurrent()
    {
        Results.Clear();
        if (Selected?.Run == null)
            return;
        try
        {
            var raw = Fields.ToDictionary(f => f.Key, f => f.Value ?? string.Empty);
            foreach (var row in Selected.Run(raw))
                Results.Add(row);
        }
        catch (Exception ex)
        {
            Results.Add(new CalcResultRow { Label = "Ошибка", Value = ex.Message });
        }
    }

    /* ---------- парсинг ---------- */

    private static double N(Dictionary<string, string> r, string key, double def = 0)
    {
        if (!r.TryGetValue(key, out var s) || string.IsNullOrWhiteSpace(s))
            return def;
        s = s.Trim().Replace(',', '.');
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : def;
    }

    private static string S(Dictionary<string, string> r, string key, string def = "")
        => r.TryGetValue(key, out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : def;

    private static CalcResultRow Row(string label, double value, string unit = "", int dec = 2)
        => new CalcResultRow { Label = label, Value = F(value, dec), Unit = unit };

    private static CalcResultRow RowS(string label, string value, string unit = "")
        => new CalcResultRow { Label = label, Value = value, Unit = unit };

    private static string F(double x, int dec)
    {
        if (double.IsNaN(x) || double.IsInfinity(x))
            return "—";
        var s = x.ToString("0." + new string('#', dec), CultureInfo.InvariantCulture);
        return s == "-0" ? "0" : s;
    }

    private static CalcField Fld(string key, string label, string unit, string def, string[] options = null)
        => new CalcField { Key = key, Label = label, Unit = unit, Def = def, Options = options };

    private static readonly string[] Rumbs = { "Нет", "С", "СВ", "В", "ЮВ", "Ю", "ЮЗ", "З", "СЗ" };
    private static readonly string[] Doors = HeatLoss.Doors.Select(d => d.Key).ToArray();

    /* ---------- реестр калькуляторов ---------- */

    private static List<CalcDef> Registry()
    {
        var list = new List<CalcDef>();

        list.Add(new CalcDef
        {
            Title = "Теплопотери: ограждающая конструкция (СП 50)",
            Fields = new[]
            {
                Fld("tIn", "t внутреннего воздуха", "°C", "20"),
                Fld("tOut", "t наружного воздуха", "°C", "-25"),
                Fld("area", "Площадь A", "м²", "12"),
                Fld("R", "Сопротивление R", "м²·°C/Вт", "3.15"),
                Fld("n", "Коэффициент n", "", "1"),
                Fld("orient", "Ориентация", "", "С", Rumbs),
                Fld("corner", "Угловое помещение (0/1)", "", "0"),
                Fld("door", "Добавка на двери", "", "none", Doors),
                Fld("H", "Высота здания (для дверей)", "м", "10")
            },
            Run = r =>
            {
                var room = new HeatLoss.RoomInput
                {
                    TIn = N(r, "tIn", 20),
                    Corner = N(r, "corner") > 0,
                    Enclosures = new List<HeatLoss.Enclosure>
                    {
                        new HeatLoss.Enclosure
                        {
                            Kind = "wall", Orient = S(r, "orient", "С"), Area = N(r, "area"),
                            R = N(r, "R", 3.15), N = N(r, "n", 1), Door = S(r, "door", "none")
                        }
                    }
                };
                var res = HeatLoss.Room(room, new HeatLoss.RoomOptions { TOut = N(r, "tOut", -25), H = N(r, "H", 10) });
                var i = res.Items[0];
                return new List<CalcResultRow>
                {
                    Row("Площадь A", i.A, "м²"),
                    Row("Δt", i.Dt, "°C", 1),
                    Row("β на ориентацию", i.Bo, "", 3),
                    Row("β на двери", i.Bd, "", 3),
                    Row("β на угол", i.Bc, "", 3),
                    Row("1 + Σβ", i.K, "", 3),
                    Row("Теплопотери Q", i.Q, "Вт", 1)
                };
            }
        });

        list.Add(new CalcDef
        {
            Title = "Теплопотери: пол по грунту, зоны I–IV",
            Fields = new[]
            {
                Fld("w", "Ширина помещения", "м", "6"),
                Fld("len", "Длина помещения", "м", "4"),
                Fld("depth", "Заглубление пола", "м", "0"),
                Fld("rIns", "Добавка к R (утеплитель Σδ/λ)", "м²·°C/Вт", "0"),
                Fld("joists", "На лагах (0/1)", "", "0")
            },
            Run = r =>
            {
                var w = N(r, "w", 6);
                var l = N(r, "len", 4);
                var poly = new List<double[]> { new[] { 0.0, 0 }, new[] { l, 0 }, new[] { l, w }, new[] { 0.0, w } };
                var ext = new[] { true, true, true, true };
                var fz = HeatLoss.FloorZones(poly, ext, N(r, "depth"), 0.05);
                var rows = new List<CalcResultRow>();
                for (var z = 0; z < 4; z++)
                    rows.Add(Row("Площадь зоны " + (z + 1), fz.Zones[z], "м²", 1));
                var rIns = N(r, "rIns");
                var joists = N(r, "joists") > 0;
                for (var z = 0; z < 4; z++)
                    rows.Add(Row("R зоны " + (z + 1), HeatLoss.FloorZoneR(z + 1, rIns, joists), "м²·°C/Вт", 2));
                return rows;
            }
        });

        list.Add(new CalcDef
        {
            Title = "Инфильтрация: нагрев вентиляционного воздуха",
            Fields = new[]
            {
                Fld("L", "Воздухообмен L", "м³/ч", "100"),
                Fld("tIn", "t внутренняя", "°C", "20"),
                Fld("tOut", "t наружная", "°C", "-25")
            },
            Run = r => new List<CalcResultRow>
            {
                Row("Q = 0,28·L·ρ·(tв − tн)", Infiltration.Vent(N(r, "L", 100), N(r, "tIn", 20), N(r, "tOut", -25)), "Вт", 0)
            }
        });

        list.Add(new CalcDef
        {
            Title = "Инфильтрация через окна (СНиП 2.04.05-91*, прил. 10)",
            Fields = new[]
            {
                Fld("tIn", "t внутренняя", "°C", "20"),
                Fld("tOut", "t наружная", "°C", "-29"),
                Fld("H", "Высота здания", "м", "15"),
                Fld("hw", "Высота центра окна", "м", "1.5"),
                Fld("A", "Площадь окон", "м²", "12"),
                Fld("Gn", "Воздухопроницаемость Gн", "кг/(м²·ч)", "5"),
                Fld("v", "Скорость ветра", "м/с", "4.2")
            },
            Run = r =>
            {
                var res = Infiltration.Room(new Infiltration.InfilInput
                {
                    TIn = N(r, "tIn", 20), TOut = N(r, "tOut", -29), H = N(r, "H", 15),
                    HWindow = N(r, "hw", 1.5), A = N(r, "A", 12), Gn = N(r, "Gn", 5), V = N(r, "v", 4.2)
                });
                return new List<CalcResultRow>
                {
                    Row("ΔP (по прил. 10)", res.DP, "Па", 2),
                    Row("R_i", res.Ri, "", 4),
                    Row("ΔP_i", res.DPi, "Па", 2),
                    Row("Расход G", res.G, "кг/ч", 2),
                    Row("Q", res.Q, "Вт", 0)
                };
            }
        });

        list.Add(new CalcDef
        {
            Title = "Воздухообмен: ассимиляция теплоты / вредностей",
            Fields = new[]
            {
                Fld("Q", "Явная теплота Q", "Вт", "1500"),
                Fld("tOut", "t уходящего", "°C", "26"),
                Fld("tIn", "t приточного", "°C", "22"),
                Fld("M", "Вредные вещества M", "мг/ч", "0"),
                Fld("qOut", "q уходящего", "мг/м³", "0"),
                Fld("qIn", "q приточного", "мг/м³", "0")
            },
            Run = r => new List<CalcResultRow>
            {
                Row("L по теплоте", AirExchange.ByHeat(N(r, "Q"), N(r, "tOut", 26), N(r, "tIn", 22)), "м³/ч", 0),
                Row("L по вредностям", AirExchange.ByHarm(N(r, "M"), N(r, "qOut"), N(r, "qIn")), "м³/ч", 0)
            }
        });

        list.Add(new CalcDef
        {
            Title = "Воздухообмен помещения по норме (СП 54/СП 60)",
            Fields = new[]
            {
                Fld("name", "Наименование помещения", "", "Кухня"),
                Fld("area", "Площадь", "м²", "10"),
                Fld("height", "Высота", "м", "3")
            },
            Run = r =>
            {
                var res = AirExchange.Room(new AirExchange.RoomInput
                {
                    Name = S(r, "name", "Кухня"), Area = N(r, "area", 10), Height = N(r, "height", 3)
                });
                return new List<CalcResultRow>
                {
                    RowS("Правило", res.Rule),
                    Row("Приток", res.Sup, "м³/ч", 0),
                    Row("Вытяжка", res.Exh, "м³/ч", 0),
                    RowS("Источник", res.Src)
                };
            }
        });

        list.Add(new CalcDef
        {
            Title = "Теплопоступления помещения (упрощённо)",
            Fields = new[]
            {
                Fld("F", "Площадь", "м²", "20"),
                Fld("h", "Высота", "м", "3"),
                Fld("k1", "k1 (окна/стены)", "кВт/м³", "0.03"),
                Fld("Fwin", "Площадь окон", "м²", "6"),
                Fld("k2", "k2 (покрытие)", "Вт/м²", "15"),
                Fld("people", "Люди", "чел", "3"),
                Fld("comp", "Компьютеры", "шт", "2"),
                Fld("light", "Освещение", "Вт/м²", "18"),
                Fld("reserve", "Запас", "", "1")
            },
            Run = r =>
            {
                var res = HeatGain.Room(new HeatGain.HeatGainInput
                {
                    F = N(r, "F", 20), H = N(r, "h", 3), K1 = N(r, "k1", 0.03), Fwin = N(r, "Fwin", 6),
                    K2 = N(r, "k2", 15), People = N(r, "people", 3), Comp = N(r, "comp", 2),
                    Light = N(r, "light", 18), Reserve = N(r, "reserve", 1)
                });
                return new List<CalcResultRow>
                {
                    Row("Окна и стены", res.QWin, "кВт", 2),
                    Row("Покрытие", res.QRoof, "кВт", 2),
                    Row("Люди", res.QPeople, "кВт", 2),
                    Row("Оборудование", res.QEquip, "кВт", 2),
                    Row("Освещение", res.QLight, "кВт", 2),
                    Row("Сумма с запасом", res.Q, "кВт", 2)
                };
            }
        });

        list.Add(new CalcDef
        {
            Title = "Гидравлика: расход и участок",
            Fields = new[]
            {
                Fld("Q", "Тепловая нагрузка Q", "Вт", "1500"),
                Fld("dt", "Δt подача/обратка", "K", "20"),
                Fld("d", "Внутренний диаметр d", "мм", "21"),
                Fld("l", "Длина (подача+обратка)", "м", "12"),
                Fld("zeta", "Σζ участка", "", "1.5")
            },
            Run = r =>
            {
                var q = N(r, "Q", 1500);
                var dt = N(r, "dt", 20);
                var g = Hydraulics.Flow(q, dt);
                var seg = Hydraulics.Segment(new Hydraulics.SegmentInput { G = g, D = N(r, "d", 21) / 1000, L = N(r, "l", 12), Zeta = N(r, "zeta", 1.5) });
                return new List<CalcResultRow>
                {
                    Row("Расход G = Q/(1,163·Δt)", g, "кг/ч", 2),
                    Row("Скорость v", seg.V, "м/с", 3),
                    Row("Re", seg.Re, "", 0),
                    Row("λ", seg.Lambda, "", 5),
                    Row("Удельное сопротивление R", seg.R, "Па/м", 3),
                    Row("Потери ΔP", seg.DP, "Па", 2)
                };
            }
        });

        list.Add(new CalcDef
        {
            Title = "Гидравлика: Kv и перепад на клапане",
            Fields = new[]
            {
                Fld("G", "Расход", "кг/ч", "150"),
                Fld("kv", "Kv", "м³/ч", "1.2"),
                Fld("dp", "ΔP", "Па", "10000")
            },
            Run = r => new List<CalcResultRow>
            {
                Row("Kv по G и ΔP", Hydraulics.Kv(N(r, "G", 150), N(r, "dp", 10000)), "м³/ч", 3),
                Row("ΔP по Kv", Hydraulics.DpByKv(N(r, "G", 150), N(r, "kv", 1.2)), "Па", 0)
            }
        });

        list.Add(new CalcDef
        {
            Title = "Аэродинамика: участок воздуховода",
            Fields = new[]
            {
                Fld("L", "Расход воздуха", "м³/ч", "1200"),
                Fld("shape", "Сечение (round/rect)", "", "rect"),
                Fld("a", "Сторона a (rect)", "мм", "500"),
                Fld("b", "Сторона b (rect)", "мм", "250"),
                Fld("d", "Диаметр d (round)", "мм", "200"),
                Fld("l", "Длина", "м", "12"),
                Fld("zeta", "Σζ", "", "2.5")
            },
            Run = r =>
            {
                var round = S(r, "shape", "rect") == "round";
                var seg = Aerodynamics.Segment(new Aerodynamics.SegmentInput
                {
                    L = N(r, "L", 1200),
                    Shape = round ? "round" : "rect",
                    A = N(r, "a", 500), B = N(r, "b", 250), D = N(r, "d", 200),
                    Len = N(r, "l", 12), Zeta = N(r, "zeta", 2.5)
                });
                return new List<CalcResultRow>
                {
                    Row("Площадь сечения F", seg.F, "м²", 4),
                    Row("Эквивалентный диаметр dэ", seg.De * 1000, "мм", 1),
                    Row("Скорость v", seg.V, "м/с", 3),
                    Row("λ", seg.Lambda, "", 5),
                    Row("Удельное сопротивление R", seg.R, "Па/м", 3),
                    Row("Потери ΔP", seg.DP, "Па", 2)
                };
            }
        });

        list.Add(new CalcDef
        {
            Title = "КМС: тройник воздуховода",
            Fields = new[]
            {
                Fld("mode", "Режим (supply/exhaust)", "", "supply"),
                Fld("path", "Направление (pass/branch)", "", "pass"),
                Fld("shape", "Сечение (round/rect)", "", "round"),
                Fld("loLc", "Lо/Lс", "", "0.3"),
                Fld("foFc", "fо/fс", "", "0.7"),
                Fld("fpFc", "fп/fс", "", "0.8")
            },
            Run = r => new List<CalcResultRow>
            {
                Row("ζ", Zeta.Tee(S(r, "mode", "supply"), S(r, "path", "pass"), S(r, "shape", "round"),
                    N(r, "loLc", 0.3), N(r, "foFc", 0.7), N(r, "fpFc", 0.8)), "", 3)
            }
        });

        list.Add(new CalcDef
        {
            Title = "КМС: отвод круглый (Идельчик)",
            Fields = new[]
            {
                Fld("angle", "Угол поворота", "°", "90"),
                Fld("rd", "R/d", "", "1")
            },
            Run = r => new List<CalcResultRow>
            {
                Row("ζ", Zeta.ElbowRound(N(r, "angle", 90), N(r, "rd", 1)), "", 3)
            }
        });

        list.Add(new CalcDef
        {
            Title = "Холод: нагрузка на воздухоохладитель приточной установки",
            Fields = new[]
            {
                Fld("L", "Расход воздуха", "м³/ч", "2000"),
                Fld("tN", "t наружного", "°C", "28"),
                Fld("phiN", "φ наружного", "%", "50"),
                Fld("tSup", "t приточного", "°C", "16"),
                Fld("phiSup", "φ приточного", "%", "95")
            },
            Run = r =>
            {
                var res = Cooling.FreshAir(N(r, "L", 2000),
                    (N(r, "tN", 28), N(r, "phiN", 50), null, null, null),
                    (N(r, "tSup", 16), N(r, "phiSup", 95), null));
                return new List<CalcResultRow>
                {
                    Row("Полная нагрузка Q", res.Q, "Вт", 0),
                    Row("Явная нагрузка", res.Qsens, "Вт", 0),
                    Row("Конденсат", res.Condensate, "кг/ч", 2),
                    Row("Массовый расход", res.G, "кг/ч", 0)
                };
            }
        });

        list.Add(new CalcDef
        {
            Title = "Холод: мощность чиллера и расход холодоносителя",
            Fields = new[]
            {
                Fld("rooms", "Нагрузка помещений", "Вт", "30000"),
                Fld("fresh", "Приточные установки", "Вт", "8000"),
                Fld("other", "Прочее", "Вт", "2000"),
                Fld("reserve", "Запас", "", "1.1"),
                Fld("tS", "Подача", "°C", "7"),
                Fld("tR", "Обратка", "°C", "12"),
                Fld("glycol", "Гликоль, %", "%", "0")
            },
            Run = r =>
            {
                var res = Cooling.Chiller(N(r, "rooms"), N(r, "fresh"), N(r, "other"), N(r, "reserve", 1.1),
                    N(r, "tS", 7), N(r, "tR", 12), N(r, "glycol"), "eg");
                return new List<CalcResultRow>
                {
                    Row("Мощность Q", res.Q, "Вт", 0),
                    Row("Расход", res.G, "м³/ч", 2),
                    Row("Расход", res.Gkg, "кг/ч", 0)
                };
            }
        });

        list.Add(new CalcDef
        {
            Title = "Энергоэффективность: требуемая kоб (СП 50)",
            Fields = new[]
            {
                Fld("V", "Отапливаемый объём", "м³", "1000"),
                Fld("gsop", "ГСОП", "°C·сут", "5000")
            },
            Run = r =>
            {
                var res = EnergyEfficiency.KobReq(N(r, "V", 1000), N(r, "gsop", 5000));
                return new List<CalcResultRow>
                {
                    Row("kоб тр (ф. 5.5/5.6)", res.K, "Вт/(м³·°C)", 3),
                    Row("  в т.ч. по ф. 5.5", res.K55, "", 3),
                    Row("  в т.ч. минимум (5.6)", res.K56, "", 3)
                };
            }
        });

        list.Add(new CalcDef
        {
            Title = "Радиатор: тепловой поток и подбор (Prado/Rifar)",
            Fields = new[]
            {
                Fld("q70", "q70 прибора", "Вт", "1000"),
                Fld("dT", "Температурный напор ΔT", "°C", "60"),
                Fld("Q", "Требуемая мощность Q", "Вт", "1450"),
                Fld("tS", "Подача", "°C", "80"),
                Fld("tR", "Обратка", "°C", "60"),
                Fld("tIn", "t помещения", "°C", "20")
            },
            Run = r =>
            {
                var row = new Radiators.Row { Q70 = N(r, "q70", 1000), N = 1.3 };
                var power = Radiators.Power(row, N(r, "dT", 60));
                var sel = Radiators.Select(N(r, "Q", 1450), tS: N(r, "tS", 80), tR: N(r, "tR", 60), tIn: N(r, "tIn", 20));
                var rows = new List<CalcResultRow> { Row("Тепловой поток при ΔT", power, "Вт", 1) };
                if (sel.Ok)
                {
                    rows.Add(RowS("Подобран", sel.Name));
                    rows.Add(Row("Мощность", sel.P, "Вт", 0));
                    rows.Add(Row("Запас", sel.Reserve * 100, "%", 1));
                }
                else
                {
                    rows.Add(RowS("Подбор", sel.Note));
                }
                return rows;
            }
        });

        list.Add(new CalcDef
        {
            Title = "Дымоудаление: горящее помещение (МР ВНИИПО)",
            Fields = new[]
            {
                Fld("a", "Длина помещения", "м", "24"),
                Fld("b", "Ширина", "м", "15"),
                Fld("H", "Высота", "м", "6"),
                Fld("hNZ", "Высота незадымляемой зоны", "м", "2.5"),
                Fld("Fo", "Площадь очага", "м²", "8"),
                Fld("Qn", "Q низшая теплота", "МДж/кг", "13.8"),
                Fld("psi", "ψ удельная скорость", "кг/(м²·с)", "0.0145")
            },
            Run = r =>
            {
                var res = SmokeRemoval.Room(new SmokeRemoval.RoomInput
                {
                    A = N(r, "a", 24), B = N(r, "b", 15), H = N(r, "H", 6), HNZ = N(r, "hNZ", 2.5),
                    Fo = N(r, "Fo", 8), Qn = N(r, "Qn", 13.8), Psi = N(r, "psi", 0.0145)
                });
                return new List<CalcResultRow>
                {
                    Row("Мощность пожара Qf", res.Qf, "кВт", 0),
                    RowS("Формула", "ф. (" + res.Formula + ")"),
                    Row("Расход дымовых газов Gk", res.Gk, "кг/с", 3),
                    Row("Температура в конвективной колонке", res.Tk - 273, "°C", 1),
                    Row("Средняя t дымового слоя", res.TsmC, "°C", 1),
                    Row("Объёмный расход Lsm", res.Lsm, "м³/ч", 0),
                    Row("Компенсирующая подача La", res.La, "м³/ч", 0),
                    Row("Зона безопасности R", res.Rsafe, "м", 2)
                };
            }
        });

        list.Add(new CalcDef
        {
            Title = "Дымоудаление: лестничная клетка Н2",
            Fields = new[]
            {
                Fld("N", "Число этажей", "", "5"),
                Fld("floorH", "Высота этажа", "м", "3"),
                Fld("va", "Скорость ветра", "м/с", "5"),
                Fld("Gsm", "Расход дымоудаления коридора", "кг/с", "1.2"),
                Fld("q", "Число ЛК на этаже", "", "2"),
                Fld("Fd", "Площадь двери ЛК", "м²", "1.8"),
                Fld("Fs", "Площадь маршей/площадок (гориз. проекция)", "м²", "14")
            },
            Run = r =>
            {
                var res = SmokeRemoval.Stair(new SmokeRemoval.StairInput
                {
                    Ta = -25, Tr = 20, Va = N(r, "va", 5), N = (int)N(r, "N", 5),
                    FloorH = N(r, "floorH", 3), Gsm = N(r, "Gsm", 1.2), Q = N(r, "q", 2),
                    Fd = N(r, "Fd", 1.8), Fs = N(r, "Fs", 14)
                });
                return new List<CalcResultRow>
                {
                    Row("Расход на 2-м этаже Gsa (наружный выход)", res.Gsa, "кг/с", 3),
                    Row("Итоговый расход G", res.G, "кг/с", 3),
                    Row("Объёмный расход", res.L, "м³/ч", 0),
                    Row("Макс. перепад на двери", res.MaxDoorDp, "Па", 1),
                    RowS("≤ 150 Па", res.Ok150 ? "Да" : "Нет")
                };
            }
        });

        list.Add(new CalcDef
        {
            Title = "VRF: подбор внутреннего блока Daikin FXFQ-B",
            Fields = new[]
            {
                Fld("Q", "Холодильная нагрузка", "Вт", "3000"),
                Fld("reserve", "Запас", "", "1")
            },
            Run = r =>
            {
                var sel = VrfSystem.SelectIndoor(N(r, "Q", 3000), N(r, "reserve", 1));
                return new List<CalcResultRow>
                {
                    RowS("Модель", sel.Model),
                    Row("Холодопроизводительность", sel.Qc, "кВт", 2),
                    Row("Число блоков", sel.Units, "шт", 0)
                };
            }
        });

        list.Add(new CalcDef
        {
            Title = "Оборудование: подбор решётки (Арктос АМН-К)",
            Fields = new[]
            {
                Fld("L", "Расход", "м³/ч", "450"),
                Fld("noise", "Допустимый шум", "дБА", "35"),
                Fld("units", "Число решёток", "шт", "1")
            },
            Run = r =>
            {
                var res = EquipmentCatalog.Grille(N(r, "L", 450), noise: N(r, "noise", 35), units: (int)N(r, "units", 1));
                var rows = new List<CalcResultRow>();
                if (res.Ok)
                {
                    rows.Add(RowS("Решётка", res.Name));
                    rows.Add(Row("Расход на решётку", res.L, "м³/ч", 0));
                    rows.Add(Row("Скорость в живом сечении", res.V0, "м/с", 2));
                    rows.Add(Row("ΔP", res.Dp, "Па", 1));
                }
                else
                {
                    rows.Add(RowS("Подбор", res.Note));
                }
                return rows;
            }
        });

        list.Add(new CalcDef
        {
            Title = "Приточная установка: расчёт по секциям",
            Fields = new[]
            {
                Fld("L", "Расход воздуха", "м³/ч", "2500"),
                Fld("tOut", "t наружная", "°C", "-29"),
                Fld("tSup", "t приточная", "°C", "18"),
                Fld("Pnet", "Потери сети", "Па", "250")
            },
            Run = r =>
            {
                var res = AirHandlingUnit.Select(N(r, "L", 2500), new AirHandlingUnit.SelectOptions
                {
                    Kind = "supply", TOut = N(r, "tOut", -29), TSup = N(r, "tSup", 18),
                    Heater = "water", Pnet = N(r, "Pnet", 250)
                });
                var rows = new List<CalcResultRow>
                {
                    RowS("Сечение", res.Size.Text),
                    Row("Скорость в сечении", res.V, "м/с", 2),
                    Row("Потери внутри установки", res.DpInternal, "Па", 1),
                    Row("Полное давление", res.Ptotal, "Па", 0)
                };
                if (res.Heater != null)
                    rows.Add(Row("Мощность нагревателя", res.Heater.Q, "кВт", 2));
                rows.Add(RowS("Вентилятор", res.Fan.Ok ? res.Fan.Name : res.Fan.Note));
                rows.Add(RowS("Маркировка", res.Marking));
                return rows;
            }
        });

        return list;
    }
}
