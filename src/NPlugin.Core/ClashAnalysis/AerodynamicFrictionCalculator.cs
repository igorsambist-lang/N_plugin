using System;
using System.Collections.Generic;
using System.Linq;

namespace NPlugin.Core.ClashAnalysis;

public sealed class AerodynamicFrictionResult
{
    public string State { get; set; } = "NeedsData";
    public string MissingData { get; set; } = "";
    public double? AddedLengthMeters { get; set; }
    public double? ReynoldsNumber { get; set; }
    public double? FrictionPascalsPerMeter { get; set; }
    public double? AddedFrictionPascals { get; set; }
}

public static class AerodynamicFrictionCalculator
{
    private static readonly KeyValuePair<double, double>[] Viscosity =
    {
        Pair(-50, 9.23E-06), Pair(-40, 1.004E-05), Pair(-30, 1.008E-05), Pair(-20, 1.279E-05), Pair(-10, 1.243E-05),
        Pair(0, 1.328E-05), Pair(10, 1.416E-05), Pair(20, 1.506E-05), Pair(30, 1.6E-05), Pair(40, 1.696E-05),
        Pair(50, 1.795E-05), Pair(60, 1.897E-05), Pair(70, 2.002E-05), Pair(80, 2.109E-05), Pair(90, 2.21E-05),
        Pair(100, 2.313E-05), Pair(110, 2.429E-05), Pair(120, 2.545E-05), Pair(130, 2.6625E-05), Pair(140, 2.78E-05),
        Pair(150, 2.8945E-05), Pair(160, 3.009E-05), Pair(170, 3.129E-05), Pair(180, 3.249E-05), Pair(190, 3.367E-05),
        Pair(200, 3.485E-05), Pair(210, 3.6002E-05), Pair(220, 3.7154E-05), Pair(230, 3.8306E-05), Pair(240, 3.9458E-05),
        Pair(250, 4.061E-05), Pair(260, 4.2154E-05), Pair(270, 4.3698E-05), Pair(280, 4.5242E-05), Pair(290, 4.6786E-05),
        Pair(300, 4.833E-05), Pair(310, 4.9756E-05), Pair(320, 5.1182E-05), Pair(330, 5.2608E-05), Pair(340, 5.4034E-05),
        Pair(350, 5.546E-05), Pair(360, 5.6986E-05), Pair(370, 5.8512E-05), Pair(380, 6.0038E-05), Pair(390, 6.1564E-05),
        Pair(400, 6.309E-05),
    };

    public static AerodynamicFrictionResult Evaluate(AnalysisGeometryElement target, double? addedLengthMillimeters)
    {
        if (target == null) throw new ArgumentNullException(nameof(target));
        var result = new AerodynamicFrictionResult();
        if (!addedLengthMillimeters.HasValue || addedLengthMillimeters.Value < 0)
        {
            result.MissingData = "added length";
            return result;
        }
        result.AddedLengthMeters = addedLengthMillimeters.Value / 1000.0;
        if (addedLengthMillimeters.Value == 0)
        {
            result.State = "Passed";
            result.FrictionPascalsPerMeter = 0;
            result.AddedFrictionPascals = 0;
            return result;
        }
        var missing = new List<string>();
        if (!target.FlowCubicMetersPerSecond.HasValue || target.FlowCubicMetersPerSecond.Value <= 0 || string.IsNullOrWhiteSpace(target.FlowSource)) missing.Add("flow/source");
        if (!target.AirTemperatureCelsius.HasValue || target.AirTemperatureCelsius.Value <= -273.15 || string.IsNullOrWhiteSpace(target.AirTemperatureSource)) missing.Add("temperature/source");
        if (!target.IsFlexibleDuct.HasValue) missing.Add("duct kind");
        if (target.IsFlexibleDuct == false && (!target.RoughnessMillimeters.HasValue || target.RoughnessMillimeters.Value < 0 || string.IsNullOrWhiteSpace(target.RoughnessSource))) missing.Add("roughness/source");
        var area = AerodynamicSectionMetrics.AreaSquareMeters(target);
        var hydraulicDiameter = AerodynamicSectionMetrics.HydraulicDiameterMeters(target);
        if (!area.HasValue || !hydraulicDiameter.HasValue) missing.Add("profile area/hydraulic diameter");
        var viscosity = target.AirTemperatureCelsius.HasValue ? ViscosityAt(target.AirTemperatureCelsius.Value) : (double?)null;
        if (!viscosity.HasValue) missing.Add("temperature viscosity range");
        if (missing.Count > 0)
        {
            result.MissingData = string.Join(", ", missing.Distinct(StringComparer.Ordinal));
            return result;
        }

        var velocity = target.FlowCubicMetersPerSecond.Value / area.Value;
        var density = 353.0 / (273.0 + target.AirTemperatureCelsius.Value);
        var reynolds = velocity * hydraulicDiameter.Value / viscosity.Value;
        double frictionPerMeter;
        if (target.IsFlexibleDuct.Value)
            frictionPerMeter = 0.05 * velocity * velocity * density / hydraulicDiameter.Value;
        else
        {
            var roughnessMeters = target.RoughnessMillimeters.Value / 1000.0;
            var beta = reynolds * (roughnessMeters / hydraulicDiameter.Value);
            if (beta <= 10.0)
                frictionPerMeter = 55.8446 * velocity * velocity /
                    (hydraulicDiameter.Value * Math.Pow(reynolds, 0.25) * (273.0 + target.AirTemperatureCelsius.Value));
            else if (beta <= 500.0)
                frictionPerMeter = 19.415 * Math.Pow(roughnessMeters / hydraulicDiameter.Value + 68.0 / reynolds, 0.25)
                    * velocity * velocity / (hydraulicDiameter.Value * (273.0 + target.AirTemperatureCelsius.Value));
            else
                frictionPerMeter = 19.415 * Math.Pow(roughnessMeters / hydraulicDiameter.Value, 0.25)
                    * velocity * velocity / (hydraulicDiameter.Value * (273.0 + target.AirTemperatureCelsius.Value));
        }
        var added = frictionPerMeter * result.AddedLengthMeters.Value;
        if (reynolds <= 0 || new[] { reynolds, frictionPerMeter, added }.Any(value => double.IsNaN(value) || double.IsInfinity(value)))
        {
            result.MissingData = "non-finite calculation input";
            return result;
        }
        result.State = "Passed";
        result.ReynoldsNumber = reynolds;
        result.FrictionPascalsPerMeter = frictionPerMeter;
        result.AddedFrictionPascals = added;
        return result;
    }

    private static double? ViscosityAt(double temperature)
    {
        if (double.IsNaN(temperature) || double.IsInfinity(temperature) || temperature < Viscosity[0].Key || temperature > Viscosity[Viscosity.Length - 1].Key) return null;
        for (var index = 0; index < Viscosity.Length; index++)
        {
            if (Viscosity[index].Key == temperature) return Viscosity[index].Value;
            if (index + 1 < Viscosity.Length && temperature > Viscosity[index].Key && temperature < Viscosity[index + 1].Key)
            {
                var fraction = (temperature - Viscosity[index].Key) / (Viscosity[index + 1].Key - Viscosity[index].Key);
                return Viscosity[index].Value + fraction * (Viscosity[index + 1].Value - Viscosity[index].Value);
            }
        }
        return null;
    }

    private static KeyValuePair<double, double> Pair(double temperature, double value) => new KeyValuePair<double, double>(temperature, value);
}
