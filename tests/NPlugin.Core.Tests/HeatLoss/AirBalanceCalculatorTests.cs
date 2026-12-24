using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using NPlugin.Core.HeatLoss.Calc;
using NPlugin.Core.HeatLoss.Domain;
using Xunit;

namespace NPlugin.Core.Tests.HeatLoss;

public class AirBalanceCalculatorTests
{
    [Fact]
    public void A01_Вентиляция100М3Ч_1344Вт_ИнфильтрацияОтдельно()
    {
        var result = Calculate(ValidInput());

        Assert.True(result.IsVerified);
        var zone = result.Zones.Single();
        Assert.Equal(1344.0, zone.VentilationW.Value, 6);
        Assert.Equal(1344.0, zone.LocalVentilationW.Value, 6);
        Assert.Null(zone.InfiltrationW);
        Assert.Equal(AirCalculationStatus.NotApplicable, zone.InfiltrationStatus);
        Assert.Equal(1344.0, zone.TotalDesignLoadW.Value, 6);
        Assert.Equal(1344.0, result.Building.VentilationW.Value, 6);
        Assert.Null(result.Building.InfiltrationW);
    }

    [Fact]
    public void A02_ОбщийПритокНеДублируется_НезависимаяИнфильтрацияВидна()
    {
        var input = ValidInput();
        var zone = input.Zones.Single();
        zone.IsInfiltrationApplicable = true;
        zone.InfiltrationNotApplicableReason = null;
        zone.InfiltrationPaths = new List<InfiltrationPathInput>
        {
            SharedPath("shared", "supply-1"),
            ManualInfiltration("independent", 20),
        };

        var result = Calculate(input);

        Assert.True(result.IsVerified);
        var calculated = result.Zones.Single();
        Assert.Equal(1344.0, calculated.VentilationW.Value, 6);
        Assert.Equal(268.8, calculated.InfiltrationW.Value, 6);
        Assert.Equal(1612.8, calculated.LocalHeatingW.Value, 6);
        var shared = calculated.InfiltrationPaths.Single(path => path.PathId == "shared");
        Assert.Equal(AirCalculationStatus.IncludedInVentilation, shared.Status);
        Assert.Null(shared.HeatFlowW);
        Assert.Equal(100.0, shared.VolumeFlowM3PerHour.Value, 6);
        Assert.Equal(268.8, calculated.InfiltrationPaths.Single(path => path.PathId == "independent").HeatFlowW.Value, 6);
    }

    [Fact]
    public void A02_ТолькоОбщийПоток_QinfФизическийНольБезПовторногоНагрева()
    {
        var input = ValidInput();
        var zone = input.Zones.Single();
        zone.IsInfiltrationApplicable = true;
        zone.InfiltrationNotApplicableReason = null;
        zone.InfiltrationPaths.Add(SharedPath("shared", "supply-1"));

        var result = Calculate(input);

        Assert.True(result.IsVerified);
        Assert.Equal(0.0, result.Zones.Single().InfiltrationW.Value, 6);
        Assert.Equal(1344.0, result.Zones.Single().TotalDesignLoadW.Value, 6);
    }

    [Fact]
    public void A03_ПриточнаяУстановкаПолучаетНагрузку_МестноеОтоплениеНеДублирует()
    {
        var input = ValidInput();
        input.Zones.Single().Flows[0] = Flow("supply-1", AirFlowKind.MechanicalOutdoorSupply, 100,
            AirHeatingMode.SupplySystem, 20, "AHU-1");

        var result = Calculate(input);

        Assert.True(result.IsVerified);
        var zone = result.Zones.Single();
        Assert.Equal(1344.0, zone.VentilationW.Value, 6);
        Assert.Equal(0.0, zone.LocalVentilationW.Value, 6);
        Assert.Equal(1344.0, zone.VentilationSystemW.Value, 6);
        Assert.Equal(0.0, zone.LocalHeatingW.Value, 6);
        Assert.Equal(1344.0, zone.TotalDesignLoadW.Value, 6);
        Assert.Equal(1344.0, result.Systems.Single(system => system.SystemId == "AHU-1").HeatFlowW, 6);
        Assert.Equal(0.0, result.Systems.Single(system => system.SystemId == "SO-1").HeatFlowW, 6);
    }

    [Fact]
    public void A03_ЧастичныйНагревПритока_СистемаИМестныйДогревРазделены()
    {
        var input = ValidInput();
        input.Zones.Single().Flows[0] = Flow("supply-1", AirFlowKind.MechanicalOutdoorSupply, 100,
            AirHeatingMode.SupplySystem, 0, "AHU-1");

        var result = Calculate(input);

        Assert.True(result.IsVerified);
        Assert.Equal(672.0, result.Zones.Single().VentilationSystemW.Value, 6);
        Assert.Equal(672.0, result.Zones.Single().LocalVentilationW.Value, 6);
        Assert.Equal(1344.0, result.Zones.Single().TotalDesignLoadW.Value, 6);
    }

    [Fact]
    public void A04_ОтсутствующийРасходБлокирует_НулевойПодтверждён()
    {
        var missing = ValidInput();
        missing.Zones.Single().Flows[0].VolumeFlowM3PerHour = null;
        var missingResult = Calculate(missing);
        Assert.False(missingResult.IsVerified);
        Assert.Contains(missingResult.Problems, problem => problem.Code == "InvalidAirFlow");
        Assert.Null(missingResult.Zones.Single().TotalDesignLoadW);
        Assert.Null(missingResult.Building.TotalDesignLoadW);

        var zero = ValidInput();
        zero.Zones.Single().Flows[0].VolumeFlowM3PerHour = 0;
        var zeroResult = Calculate(zero);
        Assert.True(zeroResult.IsVerified);
        Assert.Equal(0.0, zeroResult.Zones.Single().VentilationW.Value, 6);
        Assert.Equal(AirCalculationStatus.Zero, zeroResult.Zones.Single().VentilationStatus);
        Assert.Equal(0.0, zeroResult.Zones.Single().TotalDesignLoadW.Value, 6);
    }

    [Fact]
    public void A04_НеприменимостьИПереток_НеПревращаютсяВНеизвестныйНоль()
    {
        var notApplicable = ValidInput();
        var zone = notApplicable.Zones.Single();
        zone.Flows.Clear();
        zone.IsVentilationApplicable = false;
        zone.VentilationNotApplicableReason = "Техническая ниша без вентиляции по заданию.";
        var notApplicableResult = Calculate(notApplicable);
        Assert.True(notApplicableResult.IsVerified);
        Assert.Null(notApplicableResult.Zones.Single().VentilationW);
        Assert.Null(notApplicableResult.Building.VentilationW);
        Assert.Equal(AirCalculationStatus.NotApplicable, notApplicableResult.Zones.Single().VentilationStatus);

        var transfer = ValidInput();
        transfer.Zones.Single().Flows[0] = Flow("transfer", AirFlowKind.TransferAir, 100);
        var transferResult = Calculate(transfer);
        Assert.True(transferResult.IsVerified);
        Assert.Equal(0.0, transferResult.Zones.Single().VentilationW.Value, 6);
        Assert.Null(transferResult.Zones.Single().Flows.Single().VentilationHeatW);
    }

    [Fact]
    public void A04_НеизвестнаяВоздухопроницаемостьБлокирует_ДавлениеИУтечкаТрассируются()
    {
        var invalid = InputWithCalculatedInfiltration();
        invalid.Zones.Single().InfiltrationPaths.Single().AirPermeabilityKgPerM2Hour = null;
        var invalidResult = Calculate(invalid);
        Assert.False(invalidResult.IsVerified);
        Assert.Contains(invalidResult.Problems, problem => problem.Code == "MissingAirPermeability");
        Assert.Null(invalidResult.Zones.Single().TotalDesignLoadW);

        var result = Calculate(InputWithCalculatedInfiltration());
        Assert.True(result.IsVerified);
        var path = result.Zones.Single().InfiltrationPaths.Single();
        Assert.True(path.PressureDifferencePa.HasValue);
        Assert.True(path.MassFlowKgPerHour > 0);
        Assert.True(path.VolumeFlowM3PerHour > 0);
        Assert.True(path.HeatFlowW > 0);
        Assert.Contains("А.5", path.Formula);
    }

    [Fact]
    public void A04_ИнфильтрацияКомпенсацииОграниченаВоздушнымБалансом()
    {
        var input = ValidInput();
        var zone = input.Zones.Single();
        zone.Flows[0].VolumeFlowM3PerHour = 20;
        zone.Flows.Add(Flow("exhaust", AirFlowKind.MechanicalExhaust, 100));
        zone.IsInfiltrationApplicable = true;
        zone.InfiltrationNotApplicableReason = null;
        zone.InfiltrationBalanceMode = InfiltrationBalanceMode.MakeUpAir;
        zone.InfiltrationPaths.Add(ManualInfiltration("make-up", 100));

        var result = Calculate(input);

        Assert.True(result.IsVerified);
        var path = result.Zones.Single().InfiltrationPaths.Single();
        Assert.Equal(80.0, path.VolumeFlowM3PerHour.Value, 6);
        Assert.Equal(1075.2, path.HeatFlowW.Value, 6);
        Assert.Equal(AirCalculationStatus.BalanceLimited, path.Status);
    }

    [Fact]
    public void A05_СменаГородаИРасходаМеняетРевизиюБезПересъёмкиГеометрии()
    {
        var input = ValidInput();
        input.Climate = CatalogClimate("Москва");
        var calculator = new Sp60AirBalanceCalculator();
        var moscow = calculator.Calculate(input);
        Assert.True(moscow.IsVerified);
        var moscowRevision = moscow.InputRevision;
        var moscowHeat = moscow.Zones.Single().VentilationW.Value;

        input.Climate = CatalogClimate("Екатеринбург");
        var yekaterinburg = calculator.Calculate(input);
        Assert.True(yekaterinburg.IsVerified);
        Assert.NotEqual(moscow.Climate.OutdoorTemperatureC, yekaterinburg.Climate.OutdoorTemperatureC);
        Assert.NotEqual(moscowHeat, yekaterinburg.Zones.Single().VentilationW.Value);
        Assert.NotEqual(moscowRevision, yekaterinburg.InputRevision);
        Assert.Equal("geometry-v1", yekaterinburg.GeometryRevision);

        input.Zones.Single().Flows[0].VolumeFlowM3PerHour = 120;
        var changedFlow = calculator.Calculate(input);
        Assert.True(changedFlow.IsVerified);
        Assert.NotEqual(yekaterinburg.InputRevision, changedFlow.InputRevision);
        Assert.Equal("geometry-v1", changedFlow.GeometryRevision);
        Assert.Equal(yekaterinburg.Zones.Single().VentilationW.Value * 1.2,
            changedFlow.Zones.Single().VentilationW.Value, 6);
    }

    [Fact]
    public void A05_ПохожееНачалоНазванияГородаНеПодставляется()
    {
        var input = ValidInput();
        input.Climate = CatalogClimate("Мос");

        var result = Calculate(input);

        Assert.False(result.IsVerified);
        Assert.Contains(result.Problems, problem => problem.Code == "ClimateLocationNotFound");
        Assert.Null(result.Climate);
    }

    [Fact]
    public void РучнойКлиматТребуетИсточникПричинуИПодтверждение()
    {
        var input = ValidInput();
        input.Climate.OverrideSource = null;
        input.Climate.OverrideReason = null;
        input.Climate.IsOverrideConfirmed = false;

        var result = Calculate(input);

        Assert.False(result.IsVerified);
        Assert.Contains(result.Problems, problem => problem.Code == "MissingClimateOverrideSource");
        Assert.Contains(result.Problems, problem => problem.Code == "MissingClimateOverrideReason");
        Assert.Contains(result.Problems, problem => problem.Code == "UnconfirmedClimateOverride");
    }

    [Fact]
    public void ТемпературныйШаблонПроверяетНазначениеИСценарий()
    {
        var input = ValidInput();
        input.Zones.Single().PurposeKey = "office";

        var result = Calculate(input);

        Assert.False(result.IsVerified);
        Assert.Contains(result.Problems, problem => problem.Code == "TemperaturePurposeMismatch");
        Assert.Null(result.Zones.Single().TotalDesignLoadW);
    }

    [Fact]
    public void A06_МатериалыИТеплопоступленияИмеютЯвныеЗнакиИБаланс()
    {
        var input = ValidInput();
        var zone = input.Zones.Single();
        zone.TransmissionW = 500;
        zone.Flows[0].VolumeFlowM3PerHour = 0;
        zone.HeatComponents = new List<ZoneHeatComponentInput>
        {
            Component("materials", HeatComponentKind.Materials, 300),
            Component("gains", HeatComponentKind.RegularGains, 100),
        };

        var result = Calculate(input);

        Assert.True(result.IsVerified);
        var calculated = result.Zones.Single();
        Assert.Equal(300.0, calculated.MaterialsW.Value, 6);
        Assert.Equal(100.0, calculated.RegularGainsW.Value, 6);
        Assert.Equal(700.0, calculated.LocalHeatingW.Value, 6);
        Assert.Equal(700.0, result.Building.TotalDesignLoadW.Value, 6);
    }

    [Fact]
    public void A06_НеприменимыеИНулевыеСоставляющиеРазличаются()
    {
        var input = ValidInput();
        var zone = input.Zones.Single();
        zone.Flows[0].VolumeFlowM3PerHour = 0;
        var absentMaterials = Component("materials-na", HeatComponentKind.Materials, null);
        absentMaterials.IsApplicable = false;
        absentMaterials.NotApplicableReason = "Ввоз материалов отсутствует в задании.";
        zone.HeatComponents = new List<ZoneHeatComponentInput>
        {
            absentMaterials,
            Component("zero-gains", HeatComponentKind.RegularGains, 0),
        };

        var result = Calculate(input);

        Assert.True(result.IsVerified);
        Assert.Null(result.Zones.Single().MaterialsW);
        Assert.Equal(AirCalculationStatus.NotApplicable, result.Zones.Single().MaterialsStatus);
        Assert.Equal(0.0, result.Zones.Single().RegularGainsW.Value, 6);
        Assert.Equal(AirCalculationStatus.Zero, result.Zones.Single().RegularGainsStatus);
        Assert.Null(result.Building.MaterialsW);
        Assert.Equal(0.0, result.Building.RegularGainsW.Value, 6);
    }

    [Fact]
    public void ПовторныйРасчётИдентичен_ВходНеМутируется()
    {
        var input = ValidInput();
        var before = JsonSerializer.Serialize(input);
        var calculator = new Sp60AirBalanceCalculator();

        var first = calculator.Calculate(input);
        var second = calculator.Calculate(input);

        Assert.True(first.IsVerified);
        Assert.Equal(first.InputRevision, second.InputRevision);
        Assert.Equal(first.Zones.Single().TotalDesignLoadW, second.Zones.Single().TotalDesignLoadW);
        Assert.Equal(before, JsonSerializer.Serialize(input));
        Assert.StartsWith("sha256:", first.InputRevision);
    }

    [Fact]
    public void ДубликатFlowIdНеОбъединяетЗоныИБлокируетИтог()
    {
        var input = ValidInput();
        var second = Zone();
        second.ZoneId = "zone-2";
        input.Zones.Add(second);

        var result = Calculate(input);

        Assert.False(result.IsVerified);
        Assert.Contains(result.Problems, problem => problem.Code == "DuplicateAirFlowId" && problem.ZoneId == "zone-2");
        Assert.Null(result.Building.TotalDesignLoadW);
        Assert.Equal(2, result.Zones.Count);
    }

    private static AirBalanceResult Calculate(AirBalanceInput input)
        => new Sp60AirBalanceCalculator().Calculate(input);

    private static AirBalanceInput ValidInput()
    {
        return new AirBalanceInput
        {
            GeometryRevision = "geometry-v1",
            Climate = new ClimateSelection
            {
                LocationId = "site-test",
                City = "Расчётная площадка",
                Scenario = ClimateScenario.DesignHeating,
                IsConfirmed = true,
                ManualOutdoorTemperatureC = -20,
                ManualWindSpeedMPerSecond = 4,
                OverrideSource = "Проектная климатическая справка Т-01",
                OverrideReason = "Нестандартная площадка тестового проекта.",
                IsOverrideConfirmed = true,
            },
            AirProperties = new AirPropertiesInput
            {
                DensityKgPerM3 = 1.2,
                HeatCapacityKJPerKgK = 1.0,
                Source = "Численный эталон A01",
                Revision = "1",
                IsConfirmed = true,
            },
            TemperatureTemplates = new List<TemperatureTemplateInput>
            {
                new TemperatureTemplateInput
                {
                    TemplateId = "residential-design",
                    PurposeKey = "residential",
                    Scenario = ClimateScenario.DesignHeating,
                    TemperatureC = 20,
                    Source = "ГОСТ 30494-2011; СП 60.13330.2020 п. 5.1",
                    Revision = "project-v1",
                    IsConfirmed = true,
                },
            },
            Zones = new List<AirZoneInput> { Zone() },
        };
    }

    private static AirZoneInput Zone()
    {
        return new AirZoneInput
        {
            ZoneId = "zone-1",
            PurposeKey = "residential",
            Status = AirZoneStatus.Ready,
            TemperatureTemplateId = "residential-design",
            HeatingSystemId = "SO-1",
            TransmissionW = 0,
            IsVentilationApplicable = true,
            IsInfiltrationApplicable = false,
            InfiltrationNotApplicableReason = "Герметичная тестовая зона; самостоятельные утечки исключены проектом.",
            InfiltrationBalanceMode = InfiltrationBalanceMode.Independent,
            Flows = new List<AirFlowInput>
            {
                Flow("supply-1", AirFlowKind.NaturalOutdoorSupply, 100),
            },
        };
    }

    private static AirFlowInput Flow(
        string id,
        AirFlowKind kind,
        double? flow,
        AirHeatingMode heatingMode = AirHeatingMode.Unknown,
        double? supplyTemperature = null,
        string systemId = null)
    {
        return new AirFlowInput
        {
            FlowId = id,
            Kind = kind,
            VolumeFlowM3PerHour = flow,
            HeatingMode = heatingMode,
            SupplyTemperatureC = supplyTemperature,
            SystemId = systemId,
            Source = "Проект ОВ, спецификация воздуха",
            Revision = "OV-v1",
            IsConfirmed = true,
        };
    }

    private static InfiltrationPathInput SharedPath(string id, string flowId)
    {
        return new InfiltrationPathInput
        {
            PathId = id,
            SharedSupplyFlowId = flowId,
            Source = "Связь дублирующей записи с физическим притоком",
            Revision = "OV-v1",
            IsConfirmed = true,
        };
    }

    private static InfiltrationPathInput ManualInfiltration(string id, double flow)
    {
        return new InfiltrationPathInput
        {
            PathId = id,
            ManualVolumeFlowM3PerHour = flow,
            CounterflowHeatFactor = 1,
            Source = "Независимая ручная таблица инфильтрации",
            Revision = "INF-v1",
            IsConfirmed = true,
        };
    }

    private static ZoneHeatComponentInput Component(string id, HeatComponentKind kind, double? heat)
    {
        return new ZoneHeatComponentInput
        {
            ComponentId = id,
            Kind = kind,
            HeatFlowW = heat,
            Source = "Задание на проектирование, тепловой сценарий",
            Revision = "HVAC-v1",
            IsConfirmed = true,
        };
    }

    private static ClimateSelection CatalogClimate(string city)
    {
        return new ClimateSelection
        {
            LocationId = "site-" + city,
            City = city,
            Scenario = ClimateScenario.DesignHeating,
            IsConfirmed = true,
        };
    }

    private static AirBalanceInput InputWithCalculatedInfiltration()
    {
        var input = ValidInput();
        var zone = input.Zones.Single();
        zone.Flows[0].VolumeFlowM3PerHour = 0;
        zone.IsInfiltrationApplicable = true;
        zone.InfiltrationNotApplicableReason = null;
        zone.InfiltrationPaths.Add(new InfiltrationPathInput
        {
            PathId = "window-leakage",
            AreaM2 = 10,
            AirPermeabilityKgPerM2Hour = 5,
            BuildingHeightM = 15,
            OpeningHeightM = 1.5,
            WindwardCoefficient = 0.8,
            LeewardCoefficient = -0.6,
            WindPressureCoefficient = 0.51,
            CounterflowHeatFactor = 0.7,
            Source = "Паспорт окна и расчётная схема фасада",
            Revision = "facade-v1",
            IsConfirmed = true,
        });
        return input;
    }
}
