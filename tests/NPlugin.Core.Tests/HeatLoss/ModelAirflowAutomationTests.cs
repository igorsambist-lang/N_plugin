using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.HeatLoss.Calc;
using NPlugin.Core.HeatLoss.Domain;
using Xunit;

namespace NPlugin.Core.Tests.HeatLoss;

public class ModelAirflowAutomationTests
{
    [Fact]
    public void ActualSupplyAndExhaustAreDrafts_RequiredOutdoorAndReturnAreNotDuplicated()
    {
        var room = new RoomExplication { SpaceId = "s", ModelAirflow = new ModelAirflowSnapshot
        {
            ActualSupplyM3PerHour = 120, SpecifiedSupplyM3PerHour = 150, SpecifiedExhaustM3PerHour = 80,
            ActualReturnM3PerHour = 40, RequiredOutdoorM3PerHour = 50,
        }};
        var flows = HeatLossIntegratedInputFactory.CreateModelAirFlows(room, "Расход", "v1");
        Assert.Equal(2, flows.Count);
        Assert.Equal(120, Assert.Single(flows.Where(f => f.Kind == AirFlowKind.Unknown)).VolumeFlowM3PerHour);
        Assert.Equal(80, Assert.Single(flows.Where(f => f.Kind == AirFlowKind.MechanicalExhaust)).VolumeFlowM3PerHour);
        Assert.All(flows, f => Assert.False(f.IsConfirmed));
    }

    [Fact]
    public void ActualExteriorFillProducesUnconfirmedInfiltrationDraft()
    {
        var air = new AirBalanceInput { GeometryRevision = "v1", Zones = new List<AirZoneInput> { new AirZoneInput { ZoneId = "s", IsInfiltrationApplicable = true } } };
        var snapshot = new AnalysisSnapshot { PhysicalBoundaries = new[] { new PhysicalBoundarySnapshot
        {
            PhysicalBoundaryId = "b", ZoneAId = "s", Environment = BoundaryEnvironment.OutdoorAir,
            GroundElevationM = 2, MaxElevationM = 12,
            FillingAreas = new List<BoundaryFillingArea> { new BoundaryFillingArea { OpeningId = "w", AreaM2 = 4, ElevationM = 5 } },
        }}};
        HeatLossIntegratedInputFactory.AddModelInfiltrationPaths(air, snapshot);
        var draft = Assert.Single(air.Zones[0].InfiltrationPaths);
        Assert.Equal(4, draft.AreaM2);
        Assert.Equal(10, draft.BuildingHeightM);
        Assert.Equal(3, draft.OpeningHeightM);
        Assert.False(draft.IsConfirmed);
        Assert.Null(draft.AirPermeabilityKgPerM2Hour);
    }
}
