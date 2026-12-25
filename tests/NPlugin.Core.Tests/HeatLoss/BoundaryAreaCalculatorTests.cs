using System;
using System.Collections.Generic;
using System.Linq;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Rules;

namespace NPlugin.Core.Tests.HeatLoss;

public class BoundaryAreaCalculatorTests
{
    [Fact]
    public void PolygonPartition_RecoversUncoveredAreaWithoutOverlap()
    {
        var parent = Rectangle(5, 3);
        var clips = new[] { Polygon(1, 0, 3, 2), Polygon(2, 1, 4, 3) };
        var intersection = PlanarPolygonSetGeometry.Intersection(parent, clips);
        var remainder = PlanarPolygonSetGeometry.Difference(parent, clips);
        Assert.Equal(7, intersection.Sum(PlanarPolygonGeometry.Area), 8);
        Assert.Equal(8, remainder.Sum(PlanarPolygonGeometry.Area), 8);
        Assert.True(BoundaryAreaCalculator.HasDisjointCoverage(parent, intersection.Concat(remainder).ToList()));
    }

    [Fact]
    public void AdjacentContactCoverage_RejectsOverlapAndOutsideFace()
    {
        var face = Rectangle(5, 3);
        Assert.True(BoundaryAreaCalculator.HasDisjointCoverage(face, new[] { Polygon(0, 0, 2, 3), Polygon(2, 0, 5, 3) }));
        Assert.False(BoundaryAreaCalculator.HasDisjointCoverage(face, new[] { Polygon(0, 0, 3, 3), Polygon(2, 0, 5, 3) }));
        Assert.False(BoundaryAreaCalculator.HasDisjointCoverage(face, new[] { Polygon(-1, 0, 2, 3) }));
        Assert.True(BoundaryAreaCalculator.HasDisjointCoverage(face, new[] { Polygon(0, 0, 2, 3) }));
    }

    [Fact]
    public void SingleOpening_GrossEqualsNetPlusOpeningUnion()
    {
        var result = BoundaryAreaCalculator.Calculate(Rectangle(5, 3), new[]
        {
            Opening("window", Rectangle(2, 1), Rectangle(2, 1)),
        });

        Assert.Equal(15, result.GrossAreaM2, 9);
        Assert.Equal(2, result.OpeningUnionAreaM2, 9);
        Assert.Equal(13, result.OpaqueNetAreaM2, 9);
        Assert.Equal(2, result.FillingAreaM2, 9);
        Assert.Equal(0, result.UnfilledOpeningAreaM2, 9);
    }

    [Fact]
    public void OverlappingOpenings_IntersectionIsNotCountedTwice()
    {
        var first = Polygon(0, 0, 2, 1);
        var second = Polygon(1, 0, 3, 1);
        var result = BoundaryAreaCalculator.Calculate(Rectangle(5, 3), new[]
        {
            Opening("first", first, first),
            Opening("second", second, second),
        });

        Assert.Equal(15, result.GrossAreaM2, 9);
        Assert.Equal(3, result.OpeningUnionAreaM2, 9);
        Assert.Equal(12, result.OpaqueNetAreaM2, 9);
        Assert.Equal(3, result.FillingAreaM2, 9);
        Assert.Equal(2, result.Fillings.Single(item => item.OpeningId == "first").AreaM2, 9);
        Assert.Equal(1, result.Fillings.Single(item => item.OpeningId == "second").AreaM2, 9);
    }

    [Fact]
    public void InternalAndExternalCuts_UseTheSameBooleanOperation()
    {
        var external = Polygon(0, 1, 1, 2);
        var internalCut = Polygon(2, 1, 3, 2);
        var result = BoundaryAreaCalculator.Calculate(Rectangle(5, 3), new[]
        {
            Opening("external", external, null),
            Opening("internal", internalCut, null),
        });

        Assert.Equal(2, result.OpeningUnionAreaM2, 9);
        Assert.Equal(13, result.OpaqueNetAreaM2, 9);
        Assert.Equal(2, result.UnfilledOpeningAreaM2, 9);
    }

    [Fact]
    public void CutsAndFillings_AreClippedToPhysicalFace()
    {
        var cut = Polygon(-1, 0, 2, 1);
        var filling = Polygon(-2, 0, 1, 2);
        var result = BoundaryAreaCalculator.Calculate(Rectangle(5, 3), new[]
        {
            Opening("clipped", cut, filling),
        });

        Assert.Equal(2, result.OpeningUnionAreaM2, 9);
        Assert.Equal(1, result.FillingAreaM2, 9);
        Assert.Equal(1, result.UnfilledOpeningAreaM2, 9);
    }

    [Fact]
    public void CutInExistingHole_DoesNotReduceNetAgain()
    {
        var gross = new PlanarPolygon
        {
            Loops =
            {
                new PlanarLoop { Points = Points(0, 0, 10, 0, 10, 10, 0, 10) },
                new PlanarLoop { IsHole = true, Points = Points(4, 4, 4, 6, 6, 6, 6, 4) },
            },
        };
        var result = BoundaryAreaCalculator.Calculate(gross, new[]
        {
            Opening("inside-hole", Polygon(4, 4, 6, 6), null),
        });

        Assert.Equal(96, result.GrossAreaM2, 9);
        Assert.Equal(0, result.OpeningUnionAreaM2, 9);
        Assert.Equal(96, result.OpaqueNetAreaM2, 9);
    }

    [Fact]
    public void CommonArea_RequiresCoverageInEverySet()
    {
        var area = PlanarPolygonSetGeometry.CommonArea(
            new[] { Polygon(0, 0, 4, 4) },
            new List<PlanarPolygon> { Polygon(1, 1, 3, 3), Polygon(3, 1, 5, 3) },
            new[] { Polygon(2, 0, 4, 4) });

        Assert.Equal(4, area, 9);
    }

    [Fact]
    public void DisjointOuterLoops_AreSummedRatherThanTreatedAsHoles()
    {
        var polygon = new PlanarPolygon
        {
            Loops =
            {
                new PlanarLoop { Points = Points(0, 0, 1, 0, 1, 1, 0, 1) },
                new PlanarLoop { Points = Points(2, 0, 3, 0, 3, 1, 2, 1) },
            },
        };

        Assert.Equal(2, PlanarPolygonGeometry.Area(polygon), 9);
    }

    [Fact]
    public void PhysicalId_IsStableForZoneOrderAndSensitiveToLinkInstance()
    {
        var first = PhysicalBoundaryIdentity.CreatePhysicalId("doc", "link-1", "wall", "face-2", "zone-b", "zone-a");
        var second = PhysicalBoundaryIdentity.CreatePhysicalId("doc", "link-1", "wall", "face-2", "zone-a", "zone-b");
        var repeatedLink = PhysicalBoundaryIdentity.CreatePhysicalId("doc", "link-2", "wall", "face-2", "zone-a", "zone-b");

        Assert.Equal(first, second);
        Assert.NotEqual(first, repeatedLink);
    }

    [Fact]
    public void GeometryRevision_ChangesWithOpeningWithoutMutatingOriginalSnapshot()
    {
        var boundary = new PhysicalBoundarySnapshot
        {
            PhysicalBoundaryId = "b1",
            ZoneAId = "z1",
            SourceElementId = "wall",
            GrossAreaM2 = 15,
            OpaqueNetAreaM2 = 13,
            OpeningUnionAreaM2 = 2,
            FillingAreaM2 = 2,
            Openings = { Opening("window", Rectangle(2, 1), Rectangle(2, 1)) },
        };
        var original = PhysicalBoundaryIdentity.CreateGeometryRevision(boundary);
        var changed = PhysicalBoundaryIdentity.CreateGeometryRevision(new PhysicalBoundarySnapshot
        {
            PhysicalBoundaryId = boundary.PhysicalBoundaryId,
            ZoneAId = boundary.ZoneAId,
            SourceElementId = boundary.SourceElementId,
            GrossAreaM2 = 15,
            OpaqueNetAreaM2 = 12,
            OpeningUnionAreaM2 = 3,
            FillingAreaM2 = 3,
            Openings = { Opening("window", Polygon(0, 0, 3, 1), Polygon(0, 0, 3, 1)) },
        });

        Assert.NotEqual(original, changed);
        Assert.Equal(13, boundary.OpaqueNetAreaM2);
        Assert.Equal(2, boundary.OpeningUnionAreaM2);
    }

    private static BoundaryOpeningSnapshot Opening(string id, PlanarPolygon cut, PlanarPolygon filling)
    {
        return new BoundaryOpeningSnapshot { OpeningId = id, SourceElementId = id, Cut = cut, Filling = filling };
    }

    private static PlanarPolygon Rectangle(double width, double height) => Polygon(0, 0, width, height);

    private static PlanarPolygon Polygon(double x0, double y0, double x1, double y1)
    {
        return new PlanarPolygon
        {
            Loops = { new PlanarLoop { Points = Points(x0, y0, x1, y0, x1, y1, x0, y1) } },
        };
    }

    private static List<PlanarPoint> Points(params double[] coordinates)
    {
        var result = new List<PlanarPoint>();
        for (var i = 0; i < coordinates.Length; i += 2)
            result.Add(new PlanarPoint(coordinates[i], coordinates[i + 1]));
        return result;
    }
}
