using System;
using System.Collections.Generic;

namespace NPlugin.Core.Documentation;

public enum DimensionRunMode { AddMissing, SkipDimensioned, UpdateOwned, RecreateOwned }
public enum DimensionTargetKind { Pipe, Duct, CableTray, Conduit, Equipment, Terminal, Accessory, Fitting }
public enum DimensionAnchor { Center, NearEdge, FarEdge, PositiveEdge, NegativeEdge }
public enum DimensionSupport { Wall, Column, Grid, Any }
public enum DimensionSourceKind { Architecture, Structure, Host, OtherLink }
public enum WallAnchor { NearFace, FarFace, Center, CoreFace, FinishFace }

public sealed class DimensionCategoryRule
{
    public DimensionTargetKind Category { get; set; }
    public bool Enabled { get; set; } = true;
    public DimensionAnchor Anchor { get; set; }
    public DimensionSupport Support { get; set; } = DimensionSupport.Any;
    public int Directions { get; set; } = 1;
    public double? MinimumDistanceMm { get; set; }
    public double? SearchRadiusMm { get; set; }
    public bool IncludeInsulation { get; set; }
    public bool CombineParallel { get; set; }
    public string DimensionTypeName { get; set; } = string.Empty;
    public int Priority { get; set; }
    public string ElementFilter { get; set; }
    public string ParameterName { get; set; }
    public string ParameterValue { get; set; }
}

public sealed class SmartDimensionSettings
{
    public Guid PresetId { get; set; } = Guid.NewGuid();
    public DimensionRunMode Mode { get; set; }
    public bool KeepCompletedOnCancel { get; set; } = true;
    public bool EnableMinimumDistance { get; set; } = true;
    public double MinimumDistanceMm { get; set; } = 50;
    public double SearchRadiusMm { get; set; } = 5000;
    public double PaperOffsetMm { get; set; } = 5;
    public bool AvoidModelText { get; set; } = true;
    public bool StrictDenseText { get; set; }
    public double AngularToleranceDegrees { get; set; } = 1;
    public double LinearToleranceMm { get; set; } = 1;
    public WallAnchor WallAnchor { get; set; } = WallAnchor.NearFace;
    public bool ColumnCenter { get; set; }
    public bool EquipmentUsePlanDirections { get; set; }
    public bool IncludeGridDimensions { get; set; }
    public bool GridOverallDimension { get; set; } = true;
    public List<DimensionCategoryRule> Categories { get; set; } = new List<DimensionCategoryRule>();

    public bool AcceptDistance(double distanceMm, DimensionCategoryRule rule) =>
        !double.IsNaN(distanceMm) && !double.IsInfinity(distanceMm) && distanceMm > 1e-6 &&
        (!EnableMinimumDistance || distanceMm + 1e-6 >= (rule.MinimumDistanceMm ?? MinimumDistanceMm)) &&
        distanceMm <= (rule.SearchRadiusMm ?? SearchRadiusMm) + 1e-6;

    public void Validate()
    {
        if (Categories == null || !Enum.IsDefined(typeof(DimensionRunMode), Mode) || MinimumDistanceMm < 0 || SearchRadiusMm <= 0 || PaperOffsetMm <= 0 || AngularToleranceDegrees <= 0 || AngularToleranceDegrees >= 90 || LinearToleranceMm < 0 ||
            double.IsNaN(MinimumDistanceMm) || double.IsNaN(SearchRadiusMm) || double.IsNaN(PaperOffsetMm) ||
            double.IsInfinity(MinimumDistanceMm) || double.IsInfinity(SearchRadiusMm) || double.IsInfinity(PaperOffsetMm) || double.IsNaN(AngularToleranceDegrees) || double.IsNaN(LinearToleranceMm) || double.IsInfinity(LinearToleranceMm))
            throw new ArgumentOutOfRangeException(nameof(SmartDimensionSettings));
        foreach (var rule in Categories)
        {
            if (rule.MinimumDistanceMm.HasValue && (rule.MinimumDistanceMm.Value < 0 || double.IsNaN(rule.MinimumDistanceMm.Value) || double.IsInfinity(rule.MinimumDistanceMm.Value)) ||
                rule.SearchRadiusMm.HasValue && (rule.SearchRadiusMm.Value <= 0 || double.IsNaN(rule.SearchRadiusMm.Value) || double.IsInfinity(rule.SearchRadiusMm.Value)) || rule.Directions < 1 || rule.Directions > 2)
                throw new ArgumentOutOfRangeException(nameof(Categories));
        }
    }

    public static SmartDimensionSettings CreateDefault() => new SmartDimensionSettings
    {
        Categories = new List<DimensionCategoryRule>
        {
            new DimensionCategoryRule { Category = DimensionTargetKind.Pipe },
            new DimensionCategoryRule { Category = DimensionTargetKind.Duct },
            new DimensionCategoryRule { Category = DimensionTargetKind.CableTray },
            new DimensionCategoryRule { Category = DimensionTargetKind.Conduit },
            new DimensionCategoryRule { Category = DimensionTargetKind.Equipment, Directions = 2 },
            new DimensionCategoryRule { Category = DimensionTargetKind.Terminal, Directions = 2 },
            new DimensionCategoryRule { Category = DimensionTargetKind.Accessory, Enabled = false, Directions = 2 },
            new DimensionCategoryRule { Category = DimensionTargetKind.Fitting, Enabled = false }
        }
    };
}
