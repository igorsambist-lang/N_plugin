using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.HeatLoss.Calc;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Rules;
using Xunit;

namespace NPlugin.Core.Tests.HeatLoss;

public class GroundGeometryAutomationTests
{
    [Fact]
    public void JoinedSlabs_ReturnActualExteriorWithoutInternalEdge()
    {
        var outline = GroundFloorOutline.Create(new[] { Rect(0,0,4,4), Rect(4,0,8,2) });
        Assert.NotNull(outline);
        Assert.Equal(24, PlanarPolygonGeometry.Area(outline), 7);
        Assert.False(PlanarPolygonGeometry.Contains(outline, new PlanarPoint(6,3)));
        Assert.Null(GroundFloorOutline.Create(new[] { Rect(0,0,4,4), Rect(5,0,8,2) }));
    }

    [Fact]
    public void GroundPlane_VerticalWallDividesByTwoMetreZones()
    {
        var face = Rect(0,0,3,8);
        var areas = Enumerable.Range(1,4).Select(zone=>GroundPlaneGeometry.Band(face, -7, 0, 1, 0, zone).Sum(PlanarPolygonGeometry.Area)).ToArray();
        Assert.Equal(new[] { 6d, 6d, 6d, 3d }, areas);
        Assert.Equal(3, PlanarPolygonSetGeometry.Difference(face, GroundPlaneGeometry.Below(face,-7,0,1,0)).Sum(PlanarPolygonGeometry.Area), 8);
    }

    [Fact]
    public void GroundDraft_PopulatesActualZonesButRequiresConfirmation()
    {
        var face = new PhysicalBoundarySnapshot { PhysicalBoundaryId="b", ZoneAId="s", Environment=BoundaryEnvironment.Ground,
            FaceKind=BoundaryFaceKind.Bottom, GrossAreaM2=16, OpaqueNetAreaM2=16,
            GroundGeometry = new GroundGeometryDraft { Source="Плита", FloorFootprint=Rect(0,0,4,4), SlabOutline=Rect(0,0,4,4), BuriedDepthM=0 } };
        var snapshot = new AnalysisSnapshot { PhysicalBoundaries=new List<PhysicalBoundarySnapshot>{face} };
        var transmission = new HeatingDesignInput { GeometryRevision="test", OutdoorTemperatureC=-20,
            Zones=new List<ThermalZone>{new ThermalZone{ZoneId="s",TemperatureC=20}},
            Boundaries=new List<ThermalBoundary>{new ThermalBoundary{BoundaryId="b|side:s|opaque", ZoneId="s", Environment=BoundaryEnvironment.Ground, AreaM2=16}} };
        var draft = Assert.Single(GroundAutomaticInputFactory.Create(snapshot,transmission));
        Assert.Equal(16,draft.Zones.Sum(zone=>zone.AreaM2),6);
        Assert.False(new Sp50GroundCalculator().Calculate(draft).IsVerified);
        Assert.Contains(new Sp50GroundCalculator().Calculate(draft).Problems,p=>p.Code=="UnconfirmedGroundGeometry");
    }



    private static PlanarPolygon Rect(double x0,double y0,double x1,double y1) => new PlanarPolygon { Loops=new List<PlanarLoop> { new PlanarLoop { Points=new List<PlanarPoint>{new PlanarPoint(x0,y0),new PlanarPoint(x1,y0),new PlanarPoint(x1,y1),new PlanarPoint(x0,y1)} } } };
}
