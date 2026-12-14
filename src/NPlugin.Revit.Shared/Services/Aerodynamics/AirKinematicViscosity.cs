using System;
using System.Collections.Generic;

namespace NPlugin.Services.Aerodynamics;

public static class AirKinematicViscosity
{
	private static readonly Dictionary<double, double> A1BA37AC = new Dictionary<double, double>
	{
		[-50.0] = 9.23E-06,
		[-40.0] = 1.004E-05,
		[-30.0] = 1.008E-05,
		[-20.0] = 1.279E-05,
		[-10.0] = 1.243E-05,
		[0.0] = 1.328E-05,
		[10.0] = 1.416E-05,
		[20.0] = 1.506E-05,
		[30.0] = 1.6E-05,
		[40.0] = 1.696E-05,
		[50.0] = 1.795E-05,
		[60.0] = 1.897E-05,
		[70.0] = 2.002E-05,
		[80.0] = 2.109E-05,
		[90.0] = 2.21E-05,
		[100.0] = 2.313E-05,
		[110.0] = 2.429E-05,
		[120.0] = 2.545E-05,
		[130.0] = 2.6625E-05,
		[140.0] = 2.78E-05,
		[150.0] = 2.8945E-05,
		[160.0] = 3.009E-05,
		[170.0] = 3.129E-05,
		[180.0] = 3.249E-05,
		[190.0] = 3.367E-05,
		[200.0] = 3.485E-05,
		[210.0] = 3.6002E-05,
		[220.0] = 3.7154E-05,
		[230.0] = 3.8306E-05,
		[240.0] = 3.9458E-05,
		[250.0] = 4.061E-05,
		[260.0] = 4.2154E-05,
		[270.0] = 4.3698E-05,
		[280.0] = 4.5242E-05,
		[290.0] = 4.6786E-05,
		[300.0] = 4.833E-05,
		[310.0] = 4.9756E-05,
		[320.0] = 5.1182E-05,
		[330.0] = 5.2608E-05,
		[340.0] = 5.4034E-05,
		[350.0] = 5.546E-05,
		[360.0] = 5.6986E-05,
		[370.0] = 5.8512E-05,
		[380.0] = 6.0038E-05,
		[390.0] = 6.1564E-05,
		[400.0] = 6.309E-05
	};

	public static double GetValue(double _27106D3F)
	{
		double num = 999999.0;
		double num2 = 999999.0;
		double num3 = 0.0;
		double num4 = 0.0;
		int num5 = (int)_27106D3F;
		double value = 0.0;
		if (A1BA37AC.TryGetValue(num5, out value))
		{
			return value;
		}
		foreach (KeyValuePair<double, double> item in A1BA37AC)
		{
			double key = item.Key;
			double num6 = Math.Abs((double)num5 - key);
			if (num6 < num)
			{
				num = num6;
				num3 = key;
			}
			else if (num6 < num2)
			{
				num2 = num6;
				num4 = key;
			}
		}
		return _5B9F2098(_27106D3F, num4, num3, A1BA37AC[num4], A1BA37AC[num3]);
	}

	private static double _5B9F2098(double _232B7DA7, double _259390AC, double C9B4EA3E, double EF817A91, double E58A90A7)
	{
		if (Math.Abs(C9B4EA3E - _259390AC) < 0.01)
		{
			return (EF817A91 + E58A90A7) / 2.0;
		}
		return (E58A90A7 - EF817A91) * (_232B7DA7 - _259390AC) / (C9B4EA3E - _259390AC) + EF817A91;
	}
}
