using System;
using System.Collections.Generic;

namespace NPlugin.Services.Aerodynamics;

public class RoundValveLoss
{
	private static readonly Dictionary<int, double> _22B1B895 = new Dictionary<int, double>
	{
		[100] = 1.36,
		[125] = 0.95,
		[140] = 0.87,
		[150] = 0.79,
		[160] = 0.7,
		[180] = 0.62,
		[200] = 0.58,
		[225] = 0.5,
		[250] = 0.37,
		[280] = 0.29,
		[315] = 0.24,
		[355] = 0.19,
		[400] = 0.16,
		[450] = 0.14,
		[500] = 0.12,
		[560] = 0.1,
		[630] = 0.08,
		[710] = 0.06,
		[800] = 0.05,
		[900] = 0.04,
		[1000] = 0.04
	};

	public static double GetValue(int E797AE0E)
	{
		if (_22B1B895.ContainsKey(E797AE0E))
		{
			return _22B1B895[E797AE0E];
		}
		return 0.0;
	}

	public RoundValveLoss()
	{
	}
}
