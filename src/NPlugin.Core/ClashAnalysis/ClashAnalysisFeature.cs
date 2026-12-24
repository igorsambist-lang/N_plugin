using System;

namespace NPlugin.Core.ClashAnalysis;

public static class ClashAnalysisFeature
{
    public static bool IsEnabled
    {
        get
        {
            var value = Environment.GetEnvironmentVariable("NPLUGIN_CLASH_ANALYSIS");
            return !string.Equals(value, "0", StringComparison.OrdinalIgnoreCase) &&
                   !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase) &&
                   !string.Equals(value, "off", StringComparison.OrdinalIgnoreCase);
        }
    }
}
