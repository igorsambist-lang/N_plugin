using System;
using NPlugin.Core.Geometry;
using Xunit;

namespace NPlugin.Core.Tests;

public class BypassPlannerTests
{
    private const double Radius = 50.0;
    private const double Clearance = 100.0;

    private static readonly BypassBox Wall = new BypassBox
    {
        Min = new Point3(-500, -1000, -1500),
        Max = new Point3(500, 1000, 0),
    };

    [Theory]
    [InlineData(30.0)]
    [InlineData(45.0)]
    [InlineData(90.0)]
    public void TryPlan_Вверх_ВыдерживаетЗаданныйЗазор100мм(double angle)
    {
        AssertBypassMeetsClearance(new Point3(0, 0, 1), angle);
    }

    [Theory]
    [InlineData(45.0)]
    [InlineData(90.0)]
    public void TryPlan_Вниз_ВыдерживаетЗаданныйЗазор100мм(double angle)
    {
        AssertBypassMeetsClearance(new Point3(0, 0, -1), angle);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TryPlan_ВлевоИВправо_ВыдерживаетЗаданныйЗазор100мм(bool right)
    {
        var dir = new Point3(1, 0, 0);
        var side = BypassPlanner.GetSideDirection(dir, right);
        var ok = BypassPlanner.TryPlan(new Point3(-3000, 0, -300), new Point3(3000, 0, -300),
            Radius, Clearance, new[] { Wall }, side, 45.0, out var plan, out var error);

        Assert.True(ok, error);
        AssertMinClearance(plan, Wall);
    }

    [Fact]
    public void TryPlan_ВертикальнаяТруба_ОпределяетБоковоеНаправлениеИДержитЗазор()
    {
        var slab = new BypassBox { Min = new Point3(-1000, -1000, -100), Max = new Point3(1000, 1000, 100) };
        var start = new Point3(0, 0, -2000);
        var end = new Point3(0, 0, 2000);
        var dir = (end - start).Normalized();

        var side = BypassPlanner.GetSideDirection(dir, right: false);
        Assert.True(side.Length() > 0.9);

        var ok = BypassPlanner.TryPlan(start, end, Radius, Clearance, new[] { slab }, side, 45.0, out var plan, out var error);
        Assert.True(ok, error);
        AssertMinClearance(plan, slab);
    }

    [Fact]
    public void TryPlan_БезПересеченияИПриКороткойТрубе_ВозвращаетОшибкуБезПлана()
    {
        var side = new Point3(0, 0, 1);
        Assert.False(BypassPlanner.TryPlan(new Point3(-3000, 0, 500), new Point3(3000, 0, 500),
            Radius, Clearance, new[] { Wall }, side, 45.0, out var noHit, out var noHitError));
        Assert.Null(noHit);
        Assert.Equal("no-intersection", noHitError);

        Assert.False(BypassPlanner.TryPlan(new Point3(-700, 0, -300), new Point3(700, 0, -300),
            Radius, Clearance, new[] { Wall }, side, 45.0, out var shortPlan, out var shortError));
        Assert.Null(shortPlan);
        Assert.Equal("insufficient-length", shortError);
    }

    private static void AssertBypassMeetsClearance(Point3 side, double angle)
    {
        var ok = BypassPlanner.TryPlan(new Point3(-3000, 0, -300), new Point3(3000, 0, -300),
            Radius, Clearance, new[] { Wall }, side, angle, out var plan, out var error);
        Assert.True(ok, error);
        AssertMinClearance(plan, Wall);
    }

    private static void AssertMinClearance(BypassPlan plan, BypassBox box)
    {
        Assert.Equal(6, plan.Points.Length);
        var min = double.MaxValue;
        for (var i = 0; i < plan.Points.Length - 1; i++)
        {
            var a = plan.Points[i];
            var b = plan.Points[i + 1];
            for (var s = 0; s <= 2000; s++)
            {
                var t = s / 2000.0;
                var p = a + (b - a) * t;
                min = Math.Min(min, BypassPlanner.DistanceToBox(p, box) - Radius);
            }
        }

        Assert.True(min >= Clearance - 1e-6, $"Expected clearance >= {Clearance} mm, got {min:F3} mm");
    }
}
