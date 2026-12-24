using System;

namespace NPlugin.Core.ClashAnalysis;

public static class AerodynamicSectionMetrics
{
    public static double? AreaSquareMeters(AnalysisGeometryElement target)
    {
        if (string.Equals(target.ProfileShape, "Round", StringComparison.OrdinalIgnoreCase) && target.NominalDiameterMillimeters.HasValue)
        {
            var diameterMeters = target.NominalDiameterMillimeters.Value / 1000.0;
            return diameterMeters > 0 ? Math.PI * diameterMeters * diameterMeters / 4.0 : (double?)null;
        }
        if (string.Equals(target.ProfileShape, "Rectangular", StringComparison.OrdinalIgnoreCase) &&
            target.WidthMillimeters.HasValue && target.HeightMillimeters.HasValue)
        {
            var area = target.WidthMillimeters.Value * target.HeightMillimeters.Value / 1000000.0;
            return area > 0 ? area : (double?)null;
        }
        return null;
    }

    public static double? HydraulicDiameterMeters(AnalysisGeometryElement target)
    {
        if (string.Equals(target.ProfileShape, "Round", StringComparison.OrdinalIgnoreCase) && target.NominalDiameterMillimeters.HasValue)
        {
            var diameterMeters = target.NominalDiameterMillimeters.Value / 1000.0;
            return diameterMeters > 0 ? diameterMeters : (double?)null;
        }
        if (string.Equals(target.ProfileShape, "Rectangular", StringComparison.OrdinalIgnoreCase) &&
            target.WidthMillimeters.HasValue && target.HeightMillimeters.HasValue)
        {
            var width = target.WidthMillimeters.Value / 1000.0;
            var height = target.HeightMillimeters.Value / 1000.0;
            return width > 0 && height > 0 ? 2.0 * width * height / (width + height) : (double?)null;
        }
        return null;
    }
}
