using System;
using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.Calc;
using NPlugin.Core.HeatLoss.Calc;
using Xunit;

namespace NPlugin.Core.Tests.Calc;

/// <summary>Контрольные расчёты портированного ядра: значения вычислены вручную по формулам СП/МР.</summary>
public class CalcCoreTests
{
    [Fact]
    public void Interp_ЛинейнаяИЭкстраполяция()
    {
        Assert.Equal(50, OvMath.Interp(new[] { 0.0, 10 }, new[] { 0.0, 100 }, 5), 6);
        Assert.Equal(0, OvMath.Interp(new[] { 0.0, 10 }, new[] { 0.0, 100 }, -5), 6);
        Assert.Equal(100, OvMath.Interp(new[] { 0.0, 10 }, new[] { 0.0, 100 }, 15), 6);
    }

    [Fact]
    public void XRound_КакВExcel()
    {
        // Половина от нуля: 0,5 → 1; −1,5 → −2
        Assert.Equal(1.0, OvMath.XRound(0.5, 0), 9);
        Assert.Equal(1.0, OvMath.XRound(0.5 + 1e-12, 0), 9);
        Assert.Equal(1.0, OvMath.XRound(1.4, 0), 9);
        Assert.Equal(-2.0, OvMath.XRound(-1.5, 0), 9);
    }

    [Fact]
    public void Climate_Гсоп()
    {
        Assert.Equal(5014, Climate.Gsop(20, -3, 218), 6);
    }

    [Fact]
    public void Climate_ТаблицаЗагружена_МоскваНайдена()
    {
        var msk = Climate.Find("Москва");
        Assert.NotNull(msk);
        Assert.True(msk.TOut < -20);
        Assert.True(msk.ZHeat > 200);
    }

    [Fact]
    public void Climate_Warm_Москва()
    {
        var w = Climate.Warm("Москва");
        Assert.NotNull(w);
        Assert.True(w.TA > 15);
        Assert.True(w.IA > 30);
    }

    [Fact]
    public void Climate_RReq_СтенаЖилаяГсоп5000()
    {
        // Интерполяция между ГСОП 4000 (2,8) и 6000 (3,5) → 3,15
        Assert.Equal(3.15, Climate.RReq(Climate.BuildingGroup.Res, Climate.EnclosureKind.Wall, 5000), 6);
    }

    [Fact]
    public void Climate_RReq_СтенаПоФормуле()
    {
        // a = 0,00035, b = 1,4 → 0,00035·5000 + 1,4 = 3,15
        Assert.Equal(3.15, Climate.RReq(Climate.BuildingGroup.Res, Climate.EnclosureKind.Wall, 5000), 6);
    }

    [Fact]
    public void Psy_ДавлениеНасыщенногоПара_20С()
    {
        var ps = Psychrometrics.Ps(20);
        Assert.True(ps > 2280 && ps < 2400, $"ps = {ps}");
    }

    [Fact]
    public void Psy_ТочкаРосы_20С_60проц()
    {
        Assert.Equal(12, Psychrometrics.Dew(Psychrometrics.D(20, 60)), 0);
    }

    [Fact]
    public void HeatLoss_ОднаСтена_БезДобавок()
    {
        // Q = A/R·Δt·n = 10/3,15·45·1 = 142,857
        var room = new global::NPlugin.Core.Calc.HeatLoss.RoomInput
        {
            TIn = 20,
            Corner = false,
            Enclosures = new List<global::NPlugin.Core.Calc.HeatLoss.Enclosure>
            {
                new global::NPlugin.Core.Calc.HeatLoss.Enclosure
                {
                    Code = "НС1", Kind = "wall", Orient = "Ю", Area = 10, R = 3.15, N = 1
                }
            }
        };
        var r = global::NPlugin.Core.Calc.HeatLoss.Room(room, new global::NPlugin.Core.Calc.HeatLoss.RoomOptions { TOut = -25 });
        Assert.Equal(142.857, r.QEnv, 2);
    }

    [Fact]
    public void HeatLoss_УгловоеПомещение_МетодШаблона()
    {
        // bo (одиночная стена) + bc (угол) суммируются: С → 1 + 0,1 + 0,05; З → 1 + 0,05 + 0,1 → 328,57
        var room = new global::NPlugin.Core.Calc.HeatLoss.RoomInput
        {
            TIn = 20,
            Corner = true,
            Enclosures = new List<global::NPlugin.Core.Calc.HeatLoss.Enclosure>
            {
                new global::NPlugin.Core.Calc.HeatLoss.Enclosure { Code = "НС1", Kind = "wall", Orient = "С", Area = 10, R = 3.15 },
                new global::NPlugin.Core.Calc.HeatLoss.Enclosure { Code = "НС1", Kind = "wall", Orient = "З", Area = 10, R = 3.15 }
            }
        };
        var r = global::NPlugin.Core.Calc.HeatLoss.Room(room, new global::NPlugin.Core.Calc.HeatLoss.RoomOptions { TOut = -25, CornerMethod = "template" });
        Assert.Equal(328.57, r.QEnv, 1);
    }

    [Fact]
    public void HeatLoss_ДобавкаНаДвери_ЗависитОтВысоты()
    {
        Assert.Equal(2.2, global::NPlugin.Core.Calc.HeatLoss.DoorBeta("single", 10), 9);
        Assert.Equal(5.0, global::NPlugin.Core.Calc.HeatLoss.DoorBeta("shop", 10), 9);
        Assert.Equal(0, global::NPlugin.Core.Calc.HeatLoss.DoorBeta("none", 10), 9);
    }

    [Fact]
    public void HeatLoss_ЗоныПола_КвадратныйКонтур()
    {
        // Квадрат 4×4, все стены наружные: при шаге 0,05 все ячейки в зоне I;
        // угловые участки 4·4 м² учитываются дважды (СНиП 2.04.05-91* прил. 9)
        var poly = new List<double[]>
        {
            new[] { 0.0, 0 }, new[] { 4.0, 0 }, new[] { 4.0, 4 }, new[] { 0.0, 4 }
        };
        var ext = new[] { true, true, true, true };
        var (zones, area, corners) = global::NPlugin.Core.Calc.HeatLoss.FloorZones(poly, ext, 0, 0.05);
        Assert.Equal(16, area, 6);
        Assert.Equal(4, corners);
        Assert.Equal(32, zones[0], 0);
        Assert.Equal(0, zones[1], 6);
        Assert.Equal(0, zones[2], 6);
        Assert.Equal(0, zones[3], 6);
    }

    [Fact]
    public void Infiltration_НагревВентиляционногоВоздуха()
    {
        // Q = 0,28·L·ρ·c·Δt; ρ(−45) = 353/228 = 1,5482; Δt = 65 → 0,28·100·1,5482·65 ≈ 2818
        var q = Infiltration.Vent(100, 20, -45);
        Assert.Equal(2818, q, 0);
    }

    [Fact]
    public void AirExchange_КухняИСанузел_ПоСП54()
    {
        var kitchen = AirExchange.Room(new AirExchange.RoomInput { Name = "Кухня", Area = 10, Height = 3 });
        Assert.Equal(60, kitchen.Exh);
        var wc = AirExchange.Room(new AirExchange.RoomInput { Name = "Уборная", Area = 2, Height = 3 });
        Assert.Equal(25, wc.Exh);
        Assert.Equal("СП 54.13330.2022, табл. 7.1", wc.Src);
    }

    [Fact]
    public void AirExchange_Квартира_035ACH()
    {
        // V = 100: 0,35·100 = 35; 3·Аж = 3·10 = 30 → need 35
        var a = AirExchange.Apartment(volume: 100, livingArea: 10, totalArea: 20, people: 2, exhaust: 30);
        Assert.Equal(35, a.Need, 6);
        Assert.False(a.Ok);
    }

    [Fact]
    public void HeatGain_УпрощеннаяМетодика()
    {
        // V = 20·3 = 60; qWin = 60·0,03 = 1,8; qLight = 20·20·0,001 = 0,4; сумма 2,2
        var g = HeatGain.Room(new HeatGain.HeatGainInput { F = 20, H = 3, K1 = 0.03, Light = 20 });
        Assert.Equal(2.2, g.Q, 9);
    }

    [Fact]
    public void Hydraulics_РасходИАльтшуль()
    {
        Assert.Equal(42.99, Hydraulics.Flow(1000, 20), 2);
        var lam = Hydraulics.Lambda(10000, 0.0002, 0.021);
        Assert.True(lam > 0.03 && lam < 0.05, $"λ = {lam}");
        Assert.Equal(64.0 / 1000, Hydraulics.Lambda(1000, 0.0002, 0.021), 9);
    }

    [Fact]
    public void Aero_КруглыйВоздуховод_Скорость()
    {
        // d = 200 мм: F = 0,031416; v = 360/3600/F = 3,183
        var s = Aerodynamics.Segment(new Aerodynamics.SegmentInput { L = 360, Shape = "round", D = 200, Len = 10 });
        Assert.Equal(3.183, s.V, 2);
        Assert.True(s.R > 0);
        Assert.True(s.DP > 0);
    }

    [Fact]
    public void Zeta_Вода_ТройникНаОтветвление()
    {
        Assert.Equal(1.5, Zeta.Water("tee_branch", 15), 9);
        Assert.Equal(0.5, Zeta.Water("elbow90", 32), 9);
    }

    [Fact]
    public void Energy_ТребуемаяKоб()
    {
        // V = 1000 > 960: (0,16 + 10/√1000)/1,26 = 0,378 (ф. 5.6 СП 50)
        var (k, _, _) = EnergyEfficiency.KobReq(1000, 5000);
        Assert.Equal(0.378, k, 3);
    }

    [Fact]
    public void Energy_Понижение_ПоПриказу1550()
    {
        Assert.Equal(0.4, EnergyEfficiency.Reduction("2024-01-01", "new").K, 9);
        Assert.Equal(0.2, EnergyEfficiency.Reduction("2020-01-01", "new").K, 9);
        Assert.Equal(0.5, EnergyEfficiency.Reduction("2029-01-01", "new").K, 9);
    }

    [Fact]
    public void Cooling_ОриентацияПоАзимуту()
    {
        Assert.Equal("С", Cooling.Orient(0));
        Assert.Equal("В", Cooling.Orient(90));
        Assert.Equal("Ю", Cooling.Orient(180));
        Assert.Equal("З", Cooling.Orient(270));
    }

    [Fact]
    public void Cooling_Солнце_УтренниеЧасы()
    {
        // Интервал [10, 11): прямая + рассеянная радиация на южную ориентацию
        var (direct, diffuse) = Cooling.Solar(56, "Ю", 10);
        Assert.True(direct + diffuse > 100, $"прямая = {direct}, рассеянная = {diffuse}");
    }

    [Fact]
    public void Vrf_ПодборВнутреннегоБлока()
    {
        var sel = VrfSystem.SelectIndoor(3000);
        Assert.True(sel.Ok);
        Assert.Equal("FXFQ32B", sel.Model);
        Assert.Equal(1, sel.Units);
    }

    [Fact]
    public void Vrf_ТрубыИРефнет()
    {
        Assert.Equal((12.7, 6.4), VrfSystem.PipeIu(40));
        Assert.Equal((15.9, 9.5), VrfSystem.PipeIu(80));
        Assert.Equal("KHRQ22M29T9", VrfSystem.Refnet(250, true, 8));
        Assert.Equal(1.0, VrfSystem.ParamC(10, 1.0, 8), 9);
    }

    [Fact]
    public void Radiators_СтепеннойЗакон()
    {
        var row = new Radiators.Row { Q70 = 1000, N = 1.3 };
        Assert.Equal(1000, Radiators.Power(row, 70), 6);
        Assert.Equal(645.7, Radiators.Power(row, 50), 0);
        Assert.Equal((80.0 + 60) / 2 - 20, Radiators.DeltaT(80, 60, 20), 9);
    }

    [Fact]
    public void Insulation_ТочкаРосы_ПерепадПоВ4()
    {
        Assert.Equal(12, Insulation.Dew(20, 60), 0);
        // Строка t = 20 °C, φ = 60 % → 8,4 °C (табл. В.4 СП 61)
        var dt = Insulation.DtCond(20, 60);
        Assert.Equal(8.4, dt, 6);
    }

    [Fact]
    public void Smoke_ТеплоемкостьГаза_КомнатнаяТемпература()
    {
        var cp = SmokeRemoval.Cp(293);
        Assert.True(cp > 0.95 && cp < 1.1, $"cp = {cp}");
    }

    [Fact]
    public void Smoke_ПожарнаяНагрузка_ПределКонцентрации()
    {
        Assert.Equal(29900, SmokeRemoval.ValveS(20), 9);
        Assert.Equal(29300, SmokeRemoval.ValveS(400), 9);
    }

    [Fact]
    public void Acoustics_LA_НулевойСпектр()
    {
        // LA плоского спектра 0 дБ с коррекцией А: 10·lg Σ10^(A/10) ≈ 7,15
        var la = Acoustics.LA(new double[8]);
        Assert.True(la > 6.5 && la < 8, $"LA = {la}");
    }

    [Fact]
    public void Acoustics_ПодборГлушителя()
    {
        var req = new double[8];
        req[4] = 20;   // 1000 Гц
        var r = Acoustics.Silencer(req, "round", d: 200, l: 800);
        Assert.True(r.Need);
        Assert.NotNull(r.Best);
        Assert.True(r.Best.DL[4] >= 20);
    }

    [Fact]
    public void Spec_МассаТрубы()
    {
        // m = π·(21,3 − 2,8)·2,8·0,00785 = 1,277
        Assert.Equal(1.277, Specification.PipeMass(21.3, 2.8), 3);
    }

    [Fact]
    public void Catalog_НастройкаКлапана()
    {
        // Kv требуемый 0,2: ближайшая допустимая позиция с шагом 0,5 — 3,5
        var s = EquipmentCatalog.ValveSetting("danfoss-ra-n15", 0.2, 100);
        Assert.Equal("3,5", s.Setting);
        Assert.True(s.Dp > 0);
    }

    [Fact]
    public void Catalog_Решетка_ПоРасходу()
    {
        var g = EquipmentCatalog.Grille(300, noise: 25);
        Assert.True(g.Ok);
        Assert.True(g.Dp > 0);
    }

    [Fact]
    public void Sp50Calculator_СквознойРасчет()
    {
        var calc = new Sp50HeatLossCalculator
        {
            TOut = -25,
            TypeParamsByCode =
            {
                ["НС1"] = new Sp50HeatLossCalculator.TypeParams { R = 3.15, Kind = "wall" }
            }
        };
        var input = new HeatLossInput
        {
            Rooms = new List<global::NPlugin.Core.HeatLoss.Domain.RoomExplication>
            {
                new global::NPlugin.Core.HeatLoss.Domain.RoomExplication { SpaceId = "1", Number = "101", Name = "Комната", Temperature = 20 }
            },
            GeometryRows = new List<global::NPlugin.Core.HeatLoss.Domain.ConstructionRow>
            {
                new global::NPlugin.Core.HeatLoss.Domain.ConstructionRow
                {
                    RoomNumber = "101", TypeCode = "НС1", Orientation = global::NPlugin.Core.HeatLoss.Domain.Rumb.S,
                    A = 3, B = 3.333, F = 10, Count = 1, ClassName = "наружная"
                }
            }
        };
        var result = calc.Calculate(input);
        Assert.True(result.HasCalculation);
        Assert.Equal(142.857, result.LossesByRoom["101"], 2);
    }
}
