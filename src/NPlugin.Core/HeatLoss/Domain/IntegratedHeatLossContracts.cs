using System.Collections.Generic;

namespace NPlugin.Core.HeatLoss.Domain;

public sealed class HeatLossIntegratedInput
{
    public HeatingDesignInput Transmission { get; set; }
    public List<GroundConstructionInput> Ground { get; set; } = new List<GroundConstructionInput>();
    public AirBalanceInput Air { get; set; }
    public List<HeatingDesignProblem> AdapterProblems { get; set; } = new List<HeatingDesignProblem>();
}

public sealed class HeatLossIntegratedZoneResult
{
    public string ZoneId { get; set; }
    public string Number { get; set; }
    public HeatingDesignZoneStatus Status { get; set; }
    public double? TransmissionW { get; set; }
    public double? GroundW { get; set; }
    public double? VentilationW { get; set; }
    public double? InfiltrationW { get; set; }
    public double? MaterialsW { get; set; }
    public double? GainsW { get; set; }
    public double? LocalHeatingW { get; set; }
    public double? VentilationSystemW { get; set; }
    public double? TotalDesignLoadW { get; set; }
}

public sealed class HeatLossIntegratedResult
{
    public string InputRevision { get; set; }
    public string GeometryRevision { get; set; }
    public string NormativeProfile { get; set; }
    public bool IsVerified { get; set; }
    public HeatingDesignResult Transmission { get; set; }
    public GroundAssemblyResult Ground { get; set; }
    public AirBalanceResult Air { get; set; }
    public List<HeatLossIntegratedZoneResult> Zones { get; set; } = new List<HeatLossIntegratedZoneResult>();
    public List<HeatingDesignBoundaryResult> Boundaries { get; set; } = new List<HeatingDesignBoundaryResult>();
    public List<HeatingDesignProblem> Problems { get; set; } = new List<HeatingDesignProblem>();
}
