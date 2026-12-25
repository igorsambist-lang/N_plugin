using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.HeatLoss.Calc;
using NPlugin.Core.HeatLoss.Domain;
using Xunit;

namespace NPlugin.Core.Tests.HeatLoss;

public class HeatingDesignCalculatorTests
{
    [Fact]
    public void ВерсионированныйВход_RИзПодтверждённогоНабора_200Вт()
    {
        var input = CreateInput();

        var result = new HeatingDesignCalculator().Calculate(input);

        Assert.True(result.IsVerified);
        Assert.Equal(200.0, result.TransmissionByZoneW["space-a"], 6);
        Assert.Equal(HeatingDesignInput.CurrentContractVersion, result.InputContractVersion);
        Assert.StartsWith("sha256:", result.InputRevision);
        Assert.Null(input.Boundaries.Single().ResistanceM2KW);
    }

    [Fact]
    public void УстаревшийНормативныйПрофиль_НеНазначаетсяТекущимМолча()
    {
        var input = CreateInput();
        input.NormativeProfile = "SP60.13330.2012+SP50.13330.2012";

        var result = new HeatingDesignCalculator().Calculate(input);

        Assert.False(result.IsVerified);
        Assert.Contains(result.Errors, error => error.StartsWith("UnsupportedNormativeProfile|"));
        Assert.Empty(result.TransmissionByZoneW);
    }

    [Theory]
    [InlineData(false, "project", "r1")]
    [InlineData(true, "", "r1")]
    [InlineData(true, "project", "")]
    public void НеподтверждённыеСвойстваИлиИсточник_БлокируютРасчёт(
        bool confirmed, string source, string revision)
    {
        var input = CreateInput();
        input.Properties.Single().IsConfirmed = confirmed;
        input.Properties.Single().Source = source;
        input.Properties.Single().Revision = revision;

        var result = new HeatingDesignCalculator().Calculate(input);

        Assert.False(result.IsVerified);
        Assert.Contains(result.Errors, error => error.StartsWith("UnconfirmedThermalProperty|space-a|wall|"));
    }

    [Fact]
    public void ЭлементныйМетод_РучноеПодтверждение_240Вт()
    {
        var input = CreateInput();
        input.Properties.Clear();
        var boundary = input.Boundaries.Single();
        boundary.ThermalPropertySetId = null;
        boundary.ResistanceM2KW = 2;
        boundary.IsManuallyConfirmed = true;
        boundary.ConfirmationReason = "Теплотехнический расчёт П-123, лист 4";
        boundary.CalculationMethod = ThermalCalculationMethod.Elemental;
        boundary.LinearPsiWPerMK = 0.1;
        boundary.LinearLengthM = 10;

        var result = new HeatingDesignCalculator().Calculate(input);

        Assert.True(result.IsVerified);
        Assert.Equal(240.0, result.TransmissionByZoneW["space-a"], 6);
    }

    [Fact]
    public void ПриведённоеRИPsi_ВерсионированныйВходБлокируетДвойнойУчёт()
    {
        var input = CreateInput();
        input.Boundaries.Single().LinearPsiWPerMK = 0.1;
        input.Boundaries.Single().LinearLengthM = 10;

        var result = new HeatingDesignCalculator().Calculate(input);

        Assert.False(result.IsVerified);
        Assert.Contains(result.Errors, error => error.StartsWith("DuplicateThermalInclusion|space-a|wall|"));
    }

    [Fact]
    public void ThermalPropertySet_НеПодменяетЭлементныйМетод()
    {
        var input = CreateInput();
        input.Boundaries.Single().CalculationMethod = ThermalCalculationMethod.Elemental;

        var result = new HeatingDesignCalculator().Calculate(input);

        Assert.False(result.IsVerified);
        Assert.Contains(result.Errors, error => error.StartsWith("InvalidThermalPropertyMethod|space-a|wall|"));
    }

    [Fact]
    public void КонфликтRГраницыИНабора_БлокируетНеоднозначныйИсточник()
    {
        var input = CreateInput();
        input.Boundaries.Single().ResistanceM2KW = 4;

        var result = new HeatingDesignCalculator().Calculate(input);

        Assert.False(result.IsVerified);
        Assert.Contains(result.Errors, error => error.StartsWith("ConflictingThermalProperty|space-a|wall|"));
    }

    [Fact]
    public void ИзменениеRКлиматаИТемпературыСоседа_МеняетРевизиюИНагрузку()
    {
        var calculator = new HeatingDesignCalculator();
        var input = CreateInput();
        var first = calculator.Calculate(input);

        input.Properties.Single().ResistanceM2KW = 4;
        var changedR = calculator.Calculate(input);
        input.OutdoorTemperatureC = -30;
        var changedClimate = calculator.Calculate(input);

        Assert.Equal(200.0, first.TransmissionByZoneW["space-a"], 6);
        Assert.Equal(100.0, changedR.TransmissionByZoneW["space-a"], 6);
        Assert.Equal(125.0, changedClimate.TransmissionByZoneW["space-a"], 6);
        Assert.NotEqual(first.InputRevision, changedR.InputRevision);
        Assert.NotEqual(changedR.InputRevision, changedClimate.InputRevision);
        Assert.Equal(200.0, first.TransmissionByZoneW["space-a"], 6);

        var adjacent = CreateInput();
        adjacent.Zones.Add(Zone("space-b", 15));
        adjacent.Boundaries.Single().Environment = BoundaryEnvironment.AdjacentZone;
        adjacent.Boundaries.Single().AdjacentZoneId = "space-b";
        adjacent.Boundaries.Single().AdjacentTemperatureC = 15;
        adjacent.Boundaries.Add(new ThermalBoundary
        {
            BoundaryId = "common-b",
            ZoneId = "space-b",
            AdjacentZoneId = "space-a",
            AdjacentTemperatureC = 20,
            Environment = BoundaryEnvironment.AdjacentZone,
            AreaM2 = 10,
            ThermalPropertySetId = "wall-properties",
        });
        var before = calculator.Calculate(adjacent);
        adjacent.Zones.Single(zone => zone.ZoneId == "space-b").TemperatureC = 10;
        var after = calculator.Calculate(adjacent);

        Assert.Equal(25.0, before.TransmissionByZoneW["space-a"], 6);
        Assert.Equal(-25.0, before.TransmissionByZoneW["space-b"], 6);
        Assert.Equal(50.0, after.TransmissionByZoneW["space-a"], 6);
        Assert.Equal(-50.0, after.TransmissionByZoneW["space-b"], 6);
        Assert.Equal(0.0, before.TransmissionByZoneW.Values.Sum(), 6);
        Assert.Equal(0.0, after.TransmissionByZoneW.Values.Sum(), 6);
        Assert.NotEqual(before.InputRevision, after.InputRevision);
    }

    [Fact]
    public void ПовторТогоЖеВхода_ИдентичнаяРевизияИРезультат()
    {
        var calculator = new HeatingDesignCalculator();
        var input = CreateInput();

        var first = calculator.Calculate(input);
        var second = calculator.Calculate(input);

        Assert.Equal(first.InputRevision, second.InputRevision);
        Assert.Equal(first.TransmissionByZoneW, second.TransmissionByZoneW);
        Assert.True(second.IsVerified);
    }

    [Fact]
    public void НекорректныйВход_ОшибкаСодержитZoneIdИBoundaryId()
    {
        var input = CreateInput();
        input.Boundaries.Add(new ThermalBoundary
        {
            BoundaryId = "wall",
            ZoneId = "space-a",
            Environment = BoundaryEnvironment.OutdoorAir,
            AreaM2 = 10,
            ThermalPropertySetId = "wall-properties",
        });

        var result = new HeatingDesignCalculator().Calculate(input);

        Assert.False(result.IsVerified);
        Assert.Contains(result.Errors, error => error.StartsWith("DuplicateBoundaryId|space-a|wall|"));
    }

    [Fact]
    public void ПустойСписокЗон_НеПодтверждаетПустойРасчёт()
    {
        var input = CreateInput();
        input.Zones.Clear();
        input.Boundaries.Clear();

        var result = new HeatingDesignCalculator().Calculate(input);

        Assert.False(result.IsVerified);
        Assert.Contains(result.Errors, error => error.StartsWith("MissingCalculationZones|"));
    }

    [Fact]
    public void ГотоваяЗонаБезГраниц_НеПодтверждаетЛожныйНоль()
    {
        var input = CreateInput();
        input.Boundaries.Clear();

        var result = new HeatingDesignCalculator().Calculate(input);

        Assert.False(result.IsVerified);
        Assert.Contains(result.Errors, error => error.StartsWith("MissingZoneBoundaries|space-a||"));
        Assert.Empty(result.TransmissionByZoneW);
    }

    private static HeatingDesignInput CreateInput()
    {
        return new HeatingDesignInput
        {
            NormativeProfile = HeatingDesignCalculator.CurrentNormativeProfile,
            ClimateSource = "СП 131.13330.2025, проектный пункт",
            ClimateRevision = "climate-2026-01",
            OutdoorTemperatureC = -20,
            Zones = new List<ThermalZone> { Zone("space-a", 20) },
            Boundaries = new List<ThermalBoundary>
            {
                new ThermalBoundary
                {
                    BoundaryId = "wall",
                    ZoneId = "space-a",
                    Environment = BoundaryEnvironment.OutdoorAir,
                    AreaM2 = 10,
                    ThermalPropertySetId = "wall-properties",
                },
            },
            Properties = new List<ThermalPropertySet>
            {
                new ThermalPropertySet
                {
                    PropertySetId = "wall-properties",
                    ConstructionTypeKey = "wall-200",
                    ResistanceM2KW = 2,
                    Source = "Теплотехнический расчёт П-123",
                    Revision = "thermal-r1",
                    IsConfirmed = true,
                },
            },
        };
    }

    private static ThermalZone Zone(string id, double temperature)
    {
        return new ThermalZone
        {
            ZoneId = id,
            SourceUniqueId = id,
            Number = "101",
            TemperatureC = temperature,
            Status = ThermalZoneStatus.Ready,
        };
    }
}
