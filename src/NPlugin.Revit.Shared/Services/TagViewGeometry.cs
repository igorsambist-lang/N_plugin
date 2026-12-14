using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Services;

/// <summary>Прямоугольный контур в UV-координатах плоскости вида.</summary>
public class OutlineUV
{
    public UV Min { get; }
    public UV Max { get; }

    public OutlineUV(UV min, UV max)
    {
        Min = min;
        Max = max;
    }

    public bool Intersects(OutlineUV other)
    {
        if (other.Min.U > Max.U || other.Max.U < Min.U)
            return false;
        return !(other.Min.V > Max.V) && !(other.Max.V < Min.V);
    }
}

/// <summary>Геометрические построения в плоскости вида для маркировки.</summary>
public static class TagViewGeometry
{
    /// <summary>Плоскость вида: начало в нуле, нормаль перпендикулярна направлению взгляда.</summary>
    public static Plane GetViewPlane(this View3D view)
    {
        if (view.IsPerspective)
            throw new ArgumentException(Loc.Get("Navis_ViewNotPerspective"));
        return Plane.CreateByOriginAndBasis(
            XYZ.Zero,
            view.RightDirection.Normalize(),
            view.UpDirection.Normalize());
    }

    /// <summary>Плоскость разметки для любого поддерживаемого вида (3D или план).</summary>
    public static Plane GetAnnotationPlane(this View view)
    {
        if (view is View3D view3d)
            return view3d.GetViewPlane();
        return Plane.CreateByOriginAndBasis(
            XYZ.Zero,
            view.RightDirection.Normalize(),
            view.UpDirection.Normalize());
    }

    /// <summary>Проекция точки на плоскость с представлением в UV-координатах.</summary>
    public static UV ProjectToPlane(this XYZ point, Plane plane)
    {
        var distance = plane.Normal.DotProduct(point - plane.Origin);
        var projected = point - plane.Normal * distance;
        var d = projected - plane.Origin;
        return new UV(d.DotProduct(plane.XVec), d.DotProduct(plane.YVec));
    }

    /// <summary>Точка плоскости по UV-координатам.</summary>
    public static XYZ ToXYZ(this UV uv, Plane plane) =>
        plane.Origin + plane.XVec * uv.U + plane.YVec * uv.V;

    /// <summary>Тело выдавливания контура через всю модель вдоль нормали плоскости.</summary>
    public static Solid ToExtrusionSolid(this OutlineUV outline, Plane plane)
    {
        var normal = plane.Normal;
        var corners = new[]
        {
            new UV(outline.Min.U, outline.Min.V),
            new UV(outline.Min.U, outline.Max.V),
            new UV(outline.Max.U, outline.Max.V),
            new UV(outline.Max.U, outline.Min.V),
        };
        var points = corners.Select(c => c.ToXYZ(plane) - normal * 10000.0).ToArray();

        var loop = new CurveLoop();
        for (var i = 0; i < 4; i++)
            loop.Append(Line.CreateBound(points[i], points[(i + 1) % 4]));

        return GeometryCreationUtilities.CreateExtrusionGeometry(
            new List<CurveLoop> { loop }, normal, 20000.0);
    }

    /// <summary>Перевод миллиметров в футы.</summary>
    public static double MillimetersToFeet(this double millimeters) => millimeters / 304.8;

    /// <summary>Перевод футов в миллиметры.</summary>
    public static double FeetToMillimeters(this double feet) => feet * 304.8;
}
