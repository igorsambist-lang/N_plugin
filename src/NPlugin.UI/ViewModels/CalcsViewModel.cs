using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using NPlugin.Core.Calc;
using NPlugin.Core.Localization;
using NPlugin.UI.Infrastructure;

using Loc = NPlugin.Core.Localization.Loc;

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
        if (Calculators.Count > 0)
            Selected = Calculators[0];
        CalculateCommand = new RelayCommand(_ => RunCurrent());
        LocalizationManager.Instance.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName != nameof(LocalizationManager.CurrentLanguage))
                return;

            var index = _selected != null ? Calculators.IndexOf(_selected) : 0;
            var values = Fields.ToDictionary(f => f.Key, f => f.Value);
            Calculators.Clear();
            foreach (var def in Registry())
                Calculators.Add(def);
            if (Calculators.Count > 0)
                Selected = Calculators[Math.Max(0, Math.Min(index, Calculators.Count - 1))];
            foreach (var field in Fields)
            {
                if (values.TryGetValue(field.Key, out var v) && (field.Options == null || field.Options.Contains(v)))
                    field.Value = v;
            }
        };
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
            Results.Add(new CalcResultRow { Label = Loc.Get("Common_Error"), Value = ex.Message });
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

    private static readonly string[] Rumbs = { Loc.Get("Common_No"), "С", "СВ", "В", "ЮВ", "Ю", "ЮЗ", "З", "СЗ" };
    private static readonly string[] Doors = HeatLoss.Doors.Select(d => d.Key).ToArray();

    /* ---------- реестр калькуляторов ---------- */

    private static List<CalcDef> Registry()
    {
        var list = new List<CalcDef>();

        list.Add(new CalcDef
        {
            Title = Loc.Get("Calc_Title_HeatLossWall"),
            Fields = new[]
            {
                Fld("tIn", Loc.Get("Calc_Fld_TIn"), "°C", "20"),
                Fld("tOut", Loc.Get("Calc_Fld_TOut"), "°C", "-25"),
                Fld("area", Loc.Get("Calc_Fld_AreaA"), Loc.Get("Unit_M2"), "12"),
                Fld("R", Loc.Get("Calc_Fld_ResistanceR"), Loc.Get("Unit_M2CPerW"), "3.15"),
                Fld("n", Loc.Get("Calc_Fld_CoefN"), "", "1"),
                Fld("orient", Loc.Get("Common_Orientation"), "", "С", Rumbs),
                Fld("corner", Loc.Get("Calc_Fld_CornerRoom01"), "", "0"),
                Fld("door", Loc.Get("Calc_Fld_DoorBeta"), "", "none", Doors),
                Fld("H", Loc.Get("Calc_Fld_BuildingHeightDoors"), Loc.Get("Unit_M"), "10")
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
                    Row(Loc.Get("Calc_Fld_AreaA"), i.A, Loc.Get("Unit_M2")),
                    Row("Δt", i.Dt, "°C", 1),
                    Row(Loc.Get("Calc_Fld_BetaOrient"), i.Bo, "", 3),
                    Row(Loc.Get("Calc_Fld_BetaDoor"), i.Bd, "", 3),
                    Row(Loc.Get("Calc_Fld_BetaCorner"), i.Bc, "", 3),
                    Row("1 + Σβ", i.K, "", 3),
                    Row(Loc.Get("Calc_Fld_HeatLossQ"), i.Q, Loc.Get("Unit_Watt"), 1)
                };
            }
        });

        list.Add(new CalcDef
        {
            Title = Loc.Get("Calc_Title_HeatLossGround"),
            Fields = new[]
            {
                Fld("w", Loc.Get("Calc_Fld_RoomWidth"), Loc.Get("Unit_M"), "6"),
                Fld("len", Loc.Get("Calc_Fld_RoomLength"), Loc.Get("Unit_M"), "4"),
                Fld("depth", Loc.Get("Calc_Fld_FloorDepth"), Loc.Get("Unit_M"), "0"),
                Fld("rIns", Loc.Get("Calc_Fld_InsulationDeltaR"), Loc.Get("Unit_M2CPerW"), "0"),
                Fld("joists", Loc.Get("Calc_Fld_OnJoists"), "", "0")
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
                    rows.Add(Row(Loc.Get("Calc_Fld_ZoneArea") + (z + 1), fz.Zones[z], Loc.Get("Unit_M2"), 1));
                var rIns = N(r, "rIns");
                var joists = N(r, "joists") > 0;
                for (var z = 0; z < 4; z++)
                    rows.Add(Row(Loc.Get("Calc_R_ZonePrefix") + (z + 1), HeatLoss.FloorZoneR(z + 1, rIns, joists), Loc.Get("Unit_M2CPerW"), 2));
                return rows;
            }
        });

        list.Add(new CalcDef
        {
            Title = Loc.Get("Calc_Title_InfiltrationHeating"),
            Fields = new[]
            {
                Fld("L", Loc.Get("Calc_AirExchangeL"), Loc.Get("Unit_M3PerH"), "100"),
                Fld("tIn", Loc.Get("Calc_Fld_TInShort"), "°C", "20"),
                Fld("tOut", Loc.Get("Calc_Fld_TOutShort"), "°C", "-25")
            },
            Run = r => new List<CalcResultRow>
            {
                Row(Loc.Get("Calc_FormulaInfiltration"), Infiltration.Vent(N(r, "L", 100), N(r, "tIn", 20), N(r, "tOut", -25)), Loc.Get("Unit_Watt"), 0)
            }
        });

        list.Add(new CalcDef
        {
            Title = Loc.Get("Calc_Title_InfiltrationWindows"),
            Fields = new[]
            {
                Fld("tIn", Loc.Get("Calc_Fld_TInShort"), "°C", "20"),
                Fld("tOut", Loc.Get("Calc_Fld_TOutShort"), "°C", "-29"),
                Fld("H", Loc.Get("Calc_Fld_BuildingHeight"), Loc.Get("Unit_M"), "15"),
                Fld("hw", Loc.Get("Calc_Fld_WindowCenterHeight"), Loc.Get("Unit_M"), "1.5"),
                Fld("A", Loc.Get("Calc_Fld_WindowsArea"), Loc.Get("Unit_M2"), "12"),
                Fld("Gn", Loc.Get("Calc_Fld_AirPermeability"), Loc.Get("Unit_KgPerM2h"), "5"),
                Fld("v", Loc.Get("Calc_Fld_WindSpeed"), Loc.Get("Unit_MPerS"), "4.2")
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
                    Row(Loc.Get("Calc_Fld_DpAppendix10"), res.DP, Loc.Get("Unit_Pa"), 2),
                    Row("R_i", res.Ri, "", 4),
                    Row("ΔP_i", res.DPi, Loc.Get("Unit_Pa"), 2),
                    Row(Loc.Get("Calc_Fld_FlowG"), res.G, Loc.Get("Unit_KgPerH"), 2),
                    Row("Q", res.Q, Loc.Get("Unit_Watt"), 0)
                };
            }
        });

        list.Add(new CalcDef
        {
            Title = Loc.Get("Calc_Title_AirExchangeAssimilation"),
            Fields = new[]
            {
                Fld("Q", Loc.Get("Calc_SensibleHeatQ"), Loc.Get("Unit_Watt"), "1500"),
                Fld("tOut", Loc.Get("Calc_Fld_TExhaustGen"), "°C", "26"),
                Fld("tIn", Loc.Get("Calc_Fld_TSupplyGen"), "°C", "22"),
                Fld("M", Loc.Get("Calc_Fld_ContaminantsM"), Loc.Get("Unit_MgPerH"), "0"),
                Fld("qOut", Loc.Get("Calc_Q_Exhaust"), Loc.Get("Unit_MgPerM3"), "0"),
                Fld("qIn", Loc.Get("Calc_Q_Supply"), Loc.Get("Unit_MgPerM3"), "0")
            },
            Run = r => new List<CalcResultRow>
            {
                Row(Loc.Get("Calc_L_ByHeat"), AirExchange.ByHeat(N(r, "Q"), N(r, "tOut", 26), N(r, "tIn", 22)), Loc.Get("Unit_M3PerH"), 0),
                Row(Loc.Get("Calc_L_ByContaminants"), AirExchange.ByHarm(N(r, "M"), N(r, "qOut"), N(r, "qIn")), Loc.Get("Unit_M3PerH"), 0)
            }
        });

        list.Add(new CalcDef
        {
            Title = Loc.Get("Calc_Title_AirExchangeNorm"),
            Fields = new[]
            {
                Fld("name", Loc.Get("Results_RoomName"), "", Loc.Get("Heat_Kitchen")),
                Fld("area", Loc.Get("Common_Area"), Loc.Get("Unit_M2"), "10"),
                Fld("height", Loc.Get("Common_Height"), Loc.Get("Unit_M"), "3")
            },
            Run = r =>
            {
                var res = AirExchange.Room(new AirExchange.RoomInput
                {
                    Name = S(r, "name", Loc.Get("Heat_Kitchen")), Area = N(r, "area", 10), Height = N(r, "height", 3)
                });
                return new List<CalcResultRow>
                {
                    RowS(Loc.Get("Common_Rule"), res.Rule),
                    Row(Loc.Get("Common_SupplyAir"), res.Sup, Loc.Get("Unit_M3PerH"), 0),
                    Row(Loc.Get("Common_Exhaust"), res.Exh, Loc.Get("Unit_M3PerH"), 0),
                    RowS(Loc.Get("Common_Source"), res.Src)
                };
            }
        });

        list.Add(new CalcDef
        {
            Title = Loc.Get("Calc_Title_HeatGains"),
            Fields = new[]
            {
                Fld("F", Loc.Get("Common_Area"), Loc.Get("Unit_M2"), "20"),
                Fld("h", Loc.Get("Common_Height"), Loc.Get("Unit_M"), "3"),
                Fld("k1", Loc.Get("Calc_Fld_K1"), Loc.Get("Unit_KwPerM3"), "0.03"),
                Fld("Fwin", Loc.Get("Calc_Fld_WindowsArea"), Loc.Get("Unit_M2"), "6"),
                Fld("k2", Loc.Get("Calc_Fld_K2"), Loc.Get("Unit_WattPerM2"), "15"),
                Fld("people", Loc.Get("Heat_People"), Loc.Get("Unit_Persons"), "3"),
                Fld("comp", Loc.Get("Heat_Computers"), Loc.Get("Unit_Pcs"), "2"),
                Fld("light", Loc.Get("Heat_Lighting"), Loc.Get("Unit_WattPerM2"), "18"),
                Fld("reserve", Loc.Get("Calc_Fld_SafetyMargin"), "", "1")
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
                    Row(Loc.Get("Calc_WindowsAndWalls"), res.QWin, Loc.Get("Unit_Kw"), 2),
                    Row(Loc.Get("Common_Roof"), res.QRoof, Loc.Get("Unit_Kw"), 2),
                    Row(Loc.Get("Heat_People"), res.QPeople, Loc.Get("Unit_Kw"), 2),
                    Row(Loc.Get("Category_Equipment"), res.QEquip, Loc.Get("Unit_Kw"), 2),
                    Row(Loc.Get("Heat_Lighting"), res.QLight, Loc.Get("Unit_Kw"), 2),
                    Row(Loc.Get("Calc_Fld_SumWithMargin"), res.Q, Loc.Get("Unit_Kw"), 2)
                };
            }
        });

        list.Add(new CalcDef
        {
            Title = Loc.Get("Calc_Title_HydraulicsSegment"),
            Fields = new[]
            {
                Fld("Q", Loc.Get("Calc_Fld_HeatLoadQ"), Loc.Get("Unit_Watt"), "1500"),
                Fld("dt", Loc.Get("Calc_Fld_DtSupplyReturn"), "K", "20"),
                Fld("d", Loc.Get("Calc_Fld_InnerDiameter"), Loc.Get("Unit_Mm"), "21"),
                Fld("l", Loc.Get("Calc_Fld_SupplyReturnLength"), Loc.Get("Unit_M"), "12"),
                Fld("zeta", Loc.Get("Calc_Fld_SumZeta"), "", "1.5")
            },
            Run = r =>
            {
                var q = N(r, "Q", 1500);
                var dt = N(r, "dt", 20);
                var g = Hydraulics.Flow(q, dt);
                var seg = Hydraulics.Segment(new Hydraulics.SegmentInput { G = g, D = N(r, "d", 21) / 1000, L = N(r, "l", 12), Zeta = N(r, "zeta", 1.5) });
                return new List<CalcResultRow>
                {
                    Row(Loc.Get("Calc_Fld_FlowFormula"), g, Loc.Get("Unit_KgPerH"), 2),
                    Row(Loc.Get("Calc_Fld_VelocityV"), seg.V, Loc.Get("Unit_MPerS"), 3),
                    Row("Re", seg.Re, "", 0),
                    Row("λ", seg.Lambda, "", 5),
                    Row(Loc.Get("Calc_Fld_SpecificResistanceR"), seg.R, Loc.Get("Unit_PaPerM"), 3),
                    Row(Loc.Get("Calc_Fld_PressureLossDp"), seg.DP, Loc.Get("Unit_Pa"), 2)
                };
            }
        });

        list.Add(new CalcDef
        {
            Title = Loc.Get("Calc_Title_HydraulicsKv"),
            Fields = new[]
            {
                Fld("G", Loc.Get("Common_Flow"), Loc.Get("Unit_KgPerH"), "150"),
                Fld("kv", "Kv", Loc.Get("Unit_M3PerH"), "1.2"),
                Fld("dp", "ΔP", Loc.Get("Unit_Pa"), "10000")
            },
            Run = r => new List<CalcResultRow>
            {
                Row(Loc.Get("Calc_Title_KvByGAndDp"), Hydraulics.Kv(N(r, "G", 150), N(r, "dp", 10000)), Loc.Get("Unit_M3PerH"), 3),
                Row(Loc.Get("Calc_Fld_DpByKv"), Hydraulics.DpByKv(N(r, "G", 150), N(r, "kv", 1.2)), Loc.Get("Unit_Pa"), 0)
            }
        });

        list.Add(new CalcDef
        {
            Title = Loc.Get("Calc_Title_AeroSegment"),
            Fields = new[]
            {
                Fld("L", Loc.Get("Calc_Fld_Airflow"), Loc.Get("Unit_M3PerH"), "1200"),
                Fld("shape", Loc.Get("Calc_Fld_ShapeRoundRect"), "", "rect"),
                Fld("a", Loc.Get("Calc_Fld_SideARect"), Loc.Get("Unit_Mm"), "500"),
                Fld("b", Loc.Get("Calc_Fld_SideBRect"), Loc.Get("Unit_Mm"), "250"),
                Fld("d", Loc.Get("Calc_Fld_DiameterRound"), Loc.Get("Unit_Mm"), "200"),
                Fld("l", Loc.Get("Common_LengthLower"), Loc.Get("Unit_M"), "12"),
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
                    Row(Loc.Get("Calc_Fld_SectionAreaF"), seg.F, Loc.Get("Unit_M2"), 4),
                    Row(Loc.Get("Calc_Fld_EquivDiameter"), seg.De * 1000, Loc.Get("Unit_Mm"), 1),
                    Row(Loc.Get("Calc_Fld_VelocityV"), seg.V, Loc.Get("Unit_MPerS"), 3),
                    Row("λ", seg.Lambda, "", 5),
                    Row(Loc.Get("Calc_Fld_SpecificResistanceR"), seg.R, Loc.Get("Unit_PaPerM"), 3),
                    Row(Loc.Get("Calc_Fld_PressureLossDp"), seg.DP, Loc.Get("Unit_Pa"), 2)
                };
            }
        });

        list.Add(new CalcDef
        {
            Title = Loc.Get("Calc_Title_ZetaTee"),
            Fields = new[]
            {
                Fld("mode", Loc.Get("Calc_Fld_ModeSupplyExhaust"), "", "supply"),
                Fld("path", Loc.Get("Calc_Fld_PathPassBranch"), "", "pass"),
                Fld("shape", Loc.Get("Calc_Fld_ShapeRoundRect"), "", "round"),
                Fld("loLc", Loc.Get("Calc_Fld_LoLc"), "", "0.3"),
                Fld("foFc", Loc.Get("Calc_Fld_FoFc"), "", "0.7"),
                Fld("fpFc", Loc.Get("Calc_Fld_FpFc"), "", "0.8")
            },
            Run = r => new List<CalcResultRow>
            {
                Row("ζ", Zeta.Tee(S(r, "mode", "supply"), S(r, "path", "pass"), S(r, "shape", "round"),
                    N(r, "loLc", 0.3), N(r, "foFc", 0.7), N(r, "fpFc", 0.8)), "", 3)
            }
        });

        list.Add(new CalcDef
        {
            Title = Loc.Get("Calc_Title_ZetaElbow"),
            Fields = new[]
            {
                Fld("angle", Loc.Get("Calc_Fld_BendAngle"), "°", "90"),
                Fld("rd", "R/d", "", "1")
            },
            Run = r => new List<CalcResultRow>
            {
                Row("ζ", Zeta.ElbowRound(N(r, "angle", 90), N(r, "rd", 1)), "", 3)
            }
        });

        list.Add(new CalcDef
        {
            Title = Loc.Get("Calc_Title_AhuCooler"),
            Fields = new[]
            {
                Fld("L", Loc.Get("Calc_Fld_Airflow"), Loc.Get("Unit_M3PerH"), "2000"),
                Fld("tN", Loc.Get("Calc_Fld_TOutGen"), "°C", "28"),
                Fld("phiN", Loc.Get("Calc_Fld_PhiOutdoor"), "%", "50"),
                Fld("tSup", Loc.Get("Calc_Fld_TSupplyGen"), "°C", "16"),
                Fld("phiSup", Loc.Get("Calc_Fld_PhiSupply"), "%", "95")
            },
            Run = r =>
            {
                var res = Cooling.FreshAir(N(r, "L", 2000),
                    (N(r, "tN", 28), N(r, "phiN", 50), null, null, null),
                    (N(r, "tSup", 16), N(r, "phiSup", 95), null));
                return new List<CalcResultRow>
                {
                    Row(Loc.Get("Calc_Fld_TotalLoadQ"), res.Q, Loc.Get("Unit_Watt"), 0),
                    Row(Loc.Get("Calc_SensibleLoad"), res.Qsens, Loc.Get("Unit_Watt"), 0),
                    Row(Loc.Get("Common_Condensate"), res.Condensate, Loc.Get("Unit_KgPerH"), 2),
                    Row(Loc.Get("Calc_MassFlow"), res.G, Loc.Get("Unit_KgPerH"), 0)
                };
            }
        });

        list.Add(new CalcDef
        {
            Title = Loc.Get("Calc_Title_Chiller"),
            Fields = new[]
            {
                Fld("rooms", Loc.Get("Calc_RoomLoads"), Loc.Get("Unit_Watt"), "30000"),
                Fld("fresh", Loc.Get("Category_Ahu"), Loc.Get("Unit_Watt"), "8000"),
                Fld("other", Loc.Get("Common_Other"), Loc.Get("Unit_Watt"), "2000"),
                Fld("reserve", Loc.Get("Calc_Fld_SafetyMargin"), "", "1.1"),
                Fld("tS", Loc.Get("Common_Supply"), "°C", "7"),
                Fld("tR", Loc.Get("Common_ReturnPipe"), "°C", "12"),
                Fld("glycol", Loc.Get("Calc_Fld_Glycol"), "%", "0")
            },
            Run = r =>
            {
                var res = Cooling.Chiller(N(r, "rooms"), N(r, "fresh"), N(r, "other"), N(r, "reserve", 1.1),
                    N(r, "tS", 7), N(r, "tR", 12), N(r, "glycol"), "eg");
                return new List<CalcResultRow>
                {
                    Row(Loc.Get("Calc_Fld_PowerQ"), res.Q, Loc.Get("Unit_Watt"), 0),
                    Row(Loc.Get("Common_Flow"), res.G, Loc.Get("Unit_M3PerH"), 2),
                    Row(Loc.Get("Common_Flow"), res.Gkg, Loc.Get("Unit_KgPerH"), 0)
                };
            }
        });

        list.Add(new CalcDef
        {
            Title = Loc.Get("Calc_Title_EnergyEfficiency"),
            Fields = new[]
            {
                Fld("V", Loc.Get("Calc_HeatedVolume"), Loc.Get("Unit_M3"), "1000"),
                Fld("gsop", Loc.Get("Calc_Fld_Hdd"), Loc.Get("Unit_DegreeDays"), "5000")
            },
            Run = r =>
            {
                var res = EnergyEfficiency.KobReq(N(r, "V", 1000), N(r, "gsop", 5000));
                return new List<CalcResultRow>
                {
                    Row(Loc.Get("Calc_Fld_KobTr"), res.K, Loc.Get("Unit_WattPerM3C"), 3),
                    Row(Loc.Get("Calc_Smoke_InclF55"), res.K55, "", 3),
                    Row(Loc.Get("Calc_Smoke_InclMin56"), res.K56, "", 3)
                };
            }
        });

        list.Add(new CalcDef
        {
            Title = Loc.Get("Calc_Title_Radiator"),
            Fields = new[]
            {
                Fld("q70", Loc.Get("Calc_Q70_Appliance"), Loc.Get("Unit_Watt"), "1000"),
                Fld("dT", Loc.Get("Calc_Fld_TempHeadDt"), "°C", "60"),
                Fld("Q", Loc.Get("Calc_Fld_RequiredPowerQ"), Loc.Get("Unit_Watt"), "1450"),
                Fld("tS", Loc.Get("Common_Supply"), "°C", "80"),
                Fld("tR", Loc.Get("Common_ReturnPipe"), "°C", "60"),
                Fld("tIn", Loc.Get("Calc_Fld_TRoom"), "°C", "20")
            },
            Run = r =>
            {
                var row = new Radiators.Row { Q70 = N(r, "q70", 1000), N = 1.3 };
                var power = Radiators.Power(row, N(r, "dT", 60));
                var sel = Radiators.Select(N(r, "Q", 1450), tS: N(r, "tS", 80), tR: N(r, "tR", 60), tIn: N(r, "tIn", 20));
                var rows = new List<CalcResultRow> { Row(Loc.Get("Calc_Fld_HeatFluxAtDt"), power, Loc.Get("Unit_Watt"), 1) };
                if (sel.Ok)
                {
                    rows.Add(RowS(Loc.Get("Common_Selected"), sel.Name));
                    rows.Add(Row(Loc.Get("Common_Power"), sel.P, Loc.Get("Unit_Watt"), 0));
                    rows.Add(Row(Loc.Get("Calc_Fld_SafetyMargin"), sel.Reserve * 100, "%", 1));
                }
                else
                {
                    rows.Add(RowS(Loc.Get("Common_Selection"), sel.Note));
                }
                return rows;
            }
        });

        list.Add(new CalcDef
        {
            Title = Loc.Get("Calc_Title_SmokeRoom"),
            Fields = new[]
            {
                Fld("a", Loc.Get("Calc_Fld_RoomLength"), Loc.Get("Unit_M"), "24"),
                Fld("b", Loc.Get("Common_Width"), Loc.Get("Unit_M"), "15"),
                Fld("H", Loc.Get("Common_Height"), Loc.Get("Unit_M"), "6"),
                Fld("hNZ", Loc.Get("Calc_Fld_SmokeZoneHeight"), Loc.Get("Unit_M"), "2.5"),
                Fld("Fo", Loc.Get("Calc_Fld_FireArea"), Loc.Get("Unit_M2"), "8"),
                Fld("Qn", Loc.Get("Calc_Q_LowerHeating"), Loc.Get("Unit_MjPerKg"), "13.8"),
                Fld("psi", Loc.Get("Calc_Fld_PsiVelocity"), Loc.Get("Unit_KgPerM2s"), "0.0145")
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
                    Row(Loc.Get("Calc_Fld_FirePowerQf"), res.Qf, Loc.Get("Unit_Kw"), 0),
                    RowS(Loc.Get("Calc_Formula"), Loc.Get("Calc_FormulaPrefix") + res.Formula + ")"),
                    Row(Loc.Get("Calc_Fld_SmokeFlowGk"), res.Gk, Loc.Get("Unit_KgPerS"), 3),
                    Row(Loc.Get("Calc_Fld_ConvectiveColumnTemp"), res.Tk - 273, "°C", 1),
                    Row(Loc.Get("Calc_Fld_AvgSmokeTemp"), res.TsmC, "°C", 1),
                    Row(Loc.Get("Calc_VolumetricFlowLsm"), res.Lsm, Loc.Get("Unit_M3PerH"), 0),
                    Row(Loc.Get("Calc_Fld_MakeupAirLa"), res.La, Loc.Get("Unit_M3PerH"), 0),
                    Row(Loc.Get("Calc_Fld_SafetyZoneR"), res.Rsafe, Loc.Get("Unit_M"), 2)
                };
            }
        });

        list.Add(new CalcDef
        {
            Title = Loc.Get("Calc_Title_SmokeStair"),
            Fields = new[]
            {
                Fld("N", Loc.Get("Calc_Fld_FloorsCount"), "", "5"),
                Fld("floorH", Loc.Get("Calc_Fld_FloorHeight"), Loc.Get("Unit_M"), "3"),
                Fld("va", Loc.Get("Calc_Fld_WindSpeed"), Loc.Get("Unit_MPerS"), "5"),
                Fld("Gsm", Loc.Get("Calc_Fld_CorridorSmokeFlow"), Loc.Get("Unit_KgPerS"), "1.2"),
                Fld("q", Loc.Get("Calc_Fld_StairsPerFloor"), "", "2"),
                Fld("Fd", Loc.Get("Calc_Fld_StairDoorArea"), Loc.Get("Unit_M2"), "1.8"),
                Fld("Fs", Loc.Get("Calc_Fld_FlightsArea"), Loc.Get("Unit_M2"), "14")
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
                    Row(Loc.Get("Calc_Fld_GsaFlow"), res.Gsa, Loc.Get("Unit_KgPerS"), 3),
                    Row(Loc.Get("Calc_Fld_TotalFlowG"), res.G, Loc.Get("Unit_KgPerS"), 3),
                    Row(Loc.Get("Calc_VolumetricFlow"), res.L, Loc.Get("Unit_M3PerH"), 0),
                    Row(Loc.Get("Calc_Fld_MaxDoorDp"), res.MaxDoorDp, Loc.Get("Unit_Pa"), 1),
                    RowS(Loc.Get("Calc_Vrf_Le150Pa"), res.Ok150 ? Loc.Get("Common_Yes") : Loc.Get("Common_No"))
                };
            }
        });

        list.Add(new CalcDef
        {
            Title = Loc.Get("Calc_Title_Vrf"),
            Fields = new[]
            {
                Fld("Q", Loc.Get("Calc_CoolingLoad"), Loc.Get("Unit_Watt"), "3000"),
                Fld("reserve", Loc.Get("Calc_Fld_SafetyMargin"), "", "1")
            },
            Run = r =>
            {
                var sel = VrfSystem.SelectIndoor(N(r, "Q", 3000), N(r, "reserve", 1));
                return new List<CalcResultRow>
                {
                    RowS(Loc.Get("Common_Model"), sel.Model),
                    Row(Loc.Get("Calc_CoolingCapacity"), sel.Qc, Loc.Get("Unit_Kw"), 2),
                    Row(Loc.Get("Calc_Fld_BlocksCount"), sel.Units, Loc.Get("Unit_Pcs"), 0)
                };
            }
        });

        list.Add(new CalcDef
        {
            Title = Loc.Get("Calc_Title_GrilleSelection"),
            Fields = new[]
            {
                Fld("L", Loc.Get("Common_Flow"), Loc.Get("Unit_M3PerH"), "450"),
                Fld("noise", Loc.Get("Calc_Fld_AllowedNoise"), Loc.Get("Unit_Dba"), "35"),
                Fld("units", Loc.Get("Calc_Fld_GrillesCount"), Loc.Get("Unit_Pcs"), "1")
            },
            Run = r =>
            {
                var res = EquipmentCatalog.Grille(N(r, "L", 450), noise: N(r, "noise", 35), units: (int)N(r, "units", 1));
                var rows = new List<CalcResultRow>();
                if (res.Ok)
                {
                    rows.Add(RowS(Loc.Get("Aero_Grille"), res.Name));
                    rows.Add(Row(Loc.Get("Calc_Fld_FlowPerGrille"), res.L, Loc.Get("Unit_M3PerH"), 0));
                    rows.Add(Row(Loc.Get("Aero_VelocityLiveSection"), res.V0, Loc.Get("Unit_MPerS"), 2));
                    rows.Add(Row("ΔP", res.Dp, Loc.Get("Unit_Pa"), 1));
                }
                else
                {
                    rows.Add(RowS(Loc.Get("Common_Selection"), res.Note));
                }
                return rows;
            }
        });

        list.Add(new CalcDef
        {
            Title = Loc.Get("Calc_Title_AhuSections"),
            Fields = new[]
            {
                Fld("L", Loc.Get("Calc_Fld_Airflow"), Loc.Get("Unit_M3PerH"), "2500"),
                Fld("tOut", Loc.Get("Calc_Fld_TOutShort"), "°C", "-29"),
                Fld("tSup", Loc.Get("Calc_Fld_TSupplyShort"), "°C", "18"),
                Fld("Pnet", Loc.Get("Calc_Fld_NetworkLoss"), Loc.Get("Unit_Pa"), "250")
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
                    RowS(Loc.Get("Common_Section"), res.Size.Text),
                    Row(Loc.Get("Aero_VelocitySection"), res.V, Loc.Get("Unit_MPerS"), 2),
                    Row(Loc.Get("Calc_Fld_UnitInternalLoss"), res.DpInternal, Loc.Get("Unit_Pa"), 1),
                    Row(Loc.Get("Calc_Fld_TotalPressure"), res.Ptotal, Loc.Get("Unit_Pa"), 0)
                };
                if (res.Heater != null)
                    rows.Add(Row(Loc.Get("Calc_Fld_HeaterPower"), res.Heater.Q, Loc.Get("Unit_Kw"), 2));
                rows.Add(RowS(Loc.Get("Common_Fan"), res.Fan.Ok ? res.Fan.Name : res.Fan.Note));
                rows.Add(RowS(Loc.Get("Common_Tagging"), res.Marking));
                return rows;
            }
        });

        return list;
    }
}
