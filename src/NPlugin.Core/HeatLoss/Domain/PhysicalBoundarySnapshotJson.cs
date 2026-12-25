using System.Collections.Generic;
using System.Text.Json;

namespace NPlugin.Core.HeatLoss.Domain;

public static class PhysicalBoundarySnapshotJson
{
    public static string Serialize(IEnumerable<PhysicalBoundarySnapshot> boundaries)
    {
        return JsonSerializer.Serialize(boundaries, new JsonSerializerOptions { WriteIndented = true });
    }
}
