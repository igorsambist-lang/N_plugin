using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using NPlugin.Core;
using NPlugin.Infrastructure;

namespace NPlugin.Services.Aerodynamics;

/// <summary>Базовый класс тройников и врезок.</summary>
public abstract class AbstractTee : LocalLoss
{
    public const string Tee = "Тройник";
    public const string Inset = "Врезка";
    public const string Trunk = "Ствол";
    public const string Passage = "Проход";
    public const string Branch = "Ответвление";
    public const string Blend1 = "Ответвление 1";
    public const string Blend2 = "Ответвление 2";
    public const string Bend = "Колено";
    public const string CubeMeterHour = "куб.м/ч";

    public TeeType TeeType { get; set; }
    public TeeCrossPassageType PassageType { get; set; }
    public TeeCrossFlowType FlowType { get; set; }
    public string PassageTypeString { get; set; }
    public string FlowTypeString { get; set; }
    public string TeeParameters { get; set; }
    public double TrunkExpense { get; set; }
    public double TrunkWidth { get; set; }
    public double TrunkHeight { get; set; }
    public double TrunkDiameter { get; set; }
    public double PassageExpense { get; set; }
    public double PassageWidth { get; set; }
    public double PassageHeight { get; set; }
    public double PassageDiameter { get; set; }
    public double BranchExpense { get; set; }
    public double BranchWidth { get; set; }
    public double BranchHeight { get; set; }
    public double BranchDiameter { get; set; }

    public abstract void FindTeeType();

    protected AbstractTee(FamilyInstance instance) : base(instance)
    {
        Element = instance;
        Name = instance?.Symbol?.Name ?? "";
    }

    /// <summary>Скорость по расходу и площади, м/с (расход м³/ч → площадь м²).</summary>
    protected static double SpeedOf(double expensePerHour, double area) =>
        area > 0.0 ? expensePerHour / area / 3600.0 : 0.0;

    /// <summary>Заполнение описания состава тройника.</summary>
    protected void BuildDescription()
    {
        FlowType = BlowerFlag ? TeeCrossFlowType.Injection : TeeCrossFlowType.Suction;
        FlowTypeString = BlowerFlag ? InjectionFlow : SuctionFlow;

        if (PassageType == TeeCrossPassageType.Bend)
            ShortName = Bend;
        else if (PassageType == TeeCrossPassageType.Blend)
            ShortName = Blend1;
        else if (PassageType == TeeCrossPassageType.Passage)
            ShortName = Passage + " " + Tee;
        else if (PassageType == TeeCrossPassageType.Branch)
            ShortName = Branch + " " + Tee;

        PassageTypeString = PassageType == TeeCrossPassageType.Passage ? PassagePassage
            : PassageType == TeeCrossPassageType.Branch ? BranchPassage
            : PassageType == TeeCrossPassageType.Bend ? BendPassage
            : PassageType == TeeCrossPassageType.Blend ? BlendPassage : "";
    }
}

/// <summary>Тройник на воздуховодах (по геометрии соединителей).</summary>
public class TeeFi : AbstractTee
{
    public const string InvalidTee = "Неопознанный тройник (ξ=0)";

    public double TrunkExpenseValue { get; set; }
    public CustomDuct TrunkDuct { get; set; }
    public CustomDuct PassageDuct { get; set; }
    public CustomDuct BranchDuct { get; set; }
    public Connector ChildConnector { get; set; }

    public TeeFi(FamilyInstance instance, Element parent, Connector childConnector) : base(instance)
    {
        Parent = parent;
        ChildConnector = childConnector;
        PassageType = TeeCrossPassageType.Invalid;
        Element = instance;
    }

    public override double CalculateLoss(double temperature)
    {
        try
        {
            GetParameters();
            FindTeeType();
            Temperature = temperature;
            return CalculateKmsLoss(temperature);
        }
        catch
        {
            WarningMessage += LocalLoss.ProcessingWarning1 + Ids.GetValue(Element.Id) + LocalLoss.ProcessingWarning2;
            return 0.0;
        }
    }

    public override void GetParameters()
    {
        var connectors = ((FamilyInstance)Element).MEPModel.ConnectorManager.Connectors;
        Connector trunkConn = null, passageConn = null, branchConn = null;
        var selfId = Element.Id;

        foreach (Connector c in connectors)
        {
            if (c.ConnectorType != ConnectorType.End)
                continue;
            foreach (Connector r in c.AllRefs)
            {
                if (r.ConnectorType != ConnectorType.End || r.Owner is DuctInsulation)
                    continue;
                if (r.Owner.Id == selfId)
                    continue;
                if (r.Owner.Id == Parent.Id)
                    trunkConn = r;
                else if (r.Owner.Id == ChildConnector.Owner.Id)
                    passageConn = r;
                else
                    branchConn = r;
            }
        }

        var trunkBasis = trunkConn.CoordinateSystem.BasisZ;
        if (passageConn != null && branchConn != null &&
            passageConn.CoordinateSystem.BasisZ.IsAlmostEqualTo(-branchConn.CoordinateSystem.BasisZ))
        {
            PassageType = TeeCrossPassageType.Invalid;
            TrunkDuct = CreateDuct(trunkConn.Owner);
            PassageDuct = TrunkDuct;
            BranchDuct = TrunkDuct;
        }
        else if (passageConn != null && trunkConn != null &&
                 trunkConn.CoordinateSystem.BasisZ.IsAlmostEqualTo(-passageConn.CoordinateSystem.BasisZ))
        {
            PassageType = TeeCrossPassageType.Passage;
            TrunkDuct = CreateDuct(trunkConn.Owner);
            PassageDuct = CreateDuct(passageConn.Owner);
            BranchDuct = CreateDuct(branchConn?.Owner);
        }
        else
        {
            PassageType = TeeCrossPassageType.Branch;
            TrunkDuct = CreateDuct(trunkConn?.Owner);
            BranchDuct = CreateDuct(passageConn?.Owner);
            PassageDuct = CreateDuct(branchConn?.Owner);
        }

        if (PassageDuct != null && PassageDuct.Expense.IsAlmostEqualTo(0.0))
            PassageType = TeeCrossPassageType.Bend;

        BuildDescription();
    }

    private static CustomDuct CreateDuct(Element element)
    {
        if (element == null)
            return null;
        if (element is Duct)
            return new DuctLoss(element);
        if (element is FlexDuct)
            return new FlexDuctLoss(element);
        if (element is FamilyInstance fi)
        {
            var ducts = new List<Connector>();
            foreach (Connector c in fi.MEPModel.ConnectorManager.Connectors)
            {
                if (c.ConnectorType != ConnectorType.End)
                    continue;
                foreach (Connector r in c.AllRefs)
                {
                    if (r.ConnectorType == ConnectorType.End && !(r.Owner is DuctInsulation) && r.Owner.Id != fi.Id)
                        ducts.Add(r);
                }
            }
            return AeroUtils.GetNearestDuct(element, ducts);
        }
        return null;
    }

    public override void FindTeeType()
    {
        TeeType = TeeType.Invalid;
        var shapes = new[] { TrunkDuct?.Shape, PassageDuct?.Shape, BranchDuct?.Shape };
        if (shapes.All(s => s == ConnectorProfileType.Round))
            TeeType = TeeType.RoundRound;
        else if (shapes.All(s => s == ConnectorProfileType.Rectangular))
            TeeType = TeeType.RectangleRectangle;
        else if (TrunkDuct?.Shape == ConnectorProfileType.Rectangular &&
                 PassageDuct?.Shape == ConnectorProfileType.Rectangular &&
                 BranchDuct?.Shape == ConnectorProfileType.Round)
            TeeType = TeeType.RectangleRound;
        else if (TrunkDuct?.Shape == ConnectorProfileType.Round &&
                 PassageDuct?.Shape == ConnectorProfileType.Round &&
                 BranchDuct?.Shape == ConnectorProfileType.Rectangular)
            TeeType = TeeType.RoundRectangle;
    }

    public override double GetLocalLossFactor()
    {
        var result = 0.0;
        if (PassageType == TeeCrossPassageType.Bend)
        {
            result = TeeCalculation.TeeBend(BranchDuct.HoleArea, TrunkDuct.HoleArea);
            ExcelDetailTableReference = AeroUtils.CreateKmsString(result, ExcelDetailTableReference);
            return result;
        }
        if (PassageType == TeeCrossPassageType.Blend)
        {
            var trunkSpeed = TrunkDuct.Expense / (TrunkDuct.HoleArea * 3600.0);
            var branchSpeed = BranchDuct.Expense / (BranchDuct.HoleArea * 3600.0);
            result = TeeCalculation.TeeBlend(FlowType, trunkSpeed, branchSpeed);
            ExcelDetailTableReference = AeroUtils.CreateKmsString(result, ExcelDetailTableReference);
            return result;
        }

        var fPassage = PassageDuct.HoleArea / TrunkDuct.HoleArea;
        var fBranch = BranchDuct.HoleArea / TrunkDuct.HoleArea;
        var qBranch = TrunkDuct.Expense.IsAlmostEqualTo(0.0) ? 0.0 : BranchDuct.Expense / TrunkDuct.Expense;
        if (fBranch.IsAlmostEqualTo(0.0))
            return result;

        switch (TeeType)
        {
            case TeeType.RoundRound:
                return TeeCalculation.TeeRoundRound(FlowType, PassageType, fPassage, fBranch, qBranch);
            case TeeType.RectangleRectangle:
                return TeeCalculation.TeeRectangleRectangle(FlowType, PassageType, fPassage, fBranch, qBranch);
            case TeeType.RectangleRound:
            {
                var total = TrunkDuct.Expense + BranchDuct.Expense;
                var qPassage = total / TrunkDuct.Expense;
                var passageSpeed = total / (PassageDuct.HoleArea * 3600.0);
                return TeeCalculation.TeeRectangleRound(FlowType, PassageType, passageSpeed, fPassage, fBranch, qPassage, qBranch);
            }
            case TeeType.RoundRectangle:
            {
                var total = TrunkDuct.Expense + BranchDuct.Expense;
                var qPassage = total / TrunkDuct.Expense;
                var passageSpeed = total / (PassageDuct.HoleArea * 3600.0);
                return TeeCalculation.TeeRoundRectangle(FlowType, PassageType, passageSpeed, fPassage, fBranch, qPassage, qBranch);
            }
        }
        return result;
    }
}

/// <summary>Врезка (седелка) — КМС по геометрии.</summary>
public class InsetFi : AbstractTee
{
    public Element DuctElement { get; set; }
    public double TrunkArea { get; set; }
    public double PassageArea { get; set; }
    public double BranchArea { get; set; }

    public InsetFi(FamilyInstance instance, Element parent) : base(instance)
    {
        Parent = parent;
        Element = instance;
    }

    public override double CalculateLoss(double temperature)
    {
        try
        {
            GetParameters();
            FindTeeType();
            Temperature = temperature;
            return CalculateKmsLoss(temperature);
        }
        catch
        {
            WarningMessage += LocalLoss.ProcessingWarning1 + Ids.GetValue(Element.Id) + LocalLoss.ProcessingWarning2;
            return 0.0;
        }
    }

    public override void GetParameters()
    {
        var instance = (FamilyInstance)Element;
        Connector through = null, branch = null;
        foreach (Connector c in instance.MEPModel.ConnectorManager.Connectors)
        {
            if (through == null)
                through = c;
            else if (branch == null)
                branch = c;
        }
        if (through == null || branch == null)
            return;

        TrunkArea = ConnectorArea(through);
        BranchArea = ConnectorArea(branch);
        PassageArea = TrunkArea;

        var throughDir = through.CoordinateSystem.BasisZ;
        var branchDir = branch.CoordinateSystem.BasisZ;
        if (throughDir.IsAlmostEqualTo(-branchDir))
            PassageType = TeeCrossPassageType.Invalid;
        else
            PassageType = TeeCrossPassageType.Branch;

        // расходы: ствол — родительский воздуховод, ответвление — своё сечение
        var trunkExpenseParam = Parent?.LookupParameter(AeroSection.ExpenseParam);
        TrunkExpense = trunkExpenseParam != null ? trunkExpenseParam.AsDouble() * Math.Pow(0.3048, 3.0) * 3600.0 : 0.0;
        var branchExpenseParam = Element.LookupParameter(AeroSection.ExpenseParam);
        BranchExpense = branchExpenseParam != null ? branchExpenseParam.AsDouble() * Math.Pow(0.3048, 3.0) * 3600.0 : 0.0;
        PassageExpense = TrunkExpense - BranchExpense;

        if (PassageExpense.IsAlmostEqualTo(0.0))
            PassageType = TeeCrossPassageType.Bend;

        BuildDescription();
    }

    private static double ConnectorArea(Connector c) =>
        c.Shape == ConnectorProfileType.Round
            ? Math.PI * c.Radius * c.Radius * 0.3048 * 0.3048
            : c.Width * c.Height * 0.3048 * 0.3048;

    public override void FindTeeType()
    {
        var instance = (FamilyInstance)Element;
        var shapes = instance.MEPModel.ConnectorManager.Connectors
            .Cast<Connector>().Select(c => c.Shape).ToList();
        if (shapes.Count >= 2 && shapes[0] == ConnectorProfileType.Round && shapes[1] == ConnectorProfileType.Round)
            TeeType = TeeType.RoundRound;
        else
            TeeType = TeeType.RectangleRectangle;
    }

    public override double GetLocalLossFactor()
    {
        var result = 0.0;
        if (PassageType == TeeCrossPassageType.Bend)
        {
            result = TeeCalculation.TeeBend(BranchArea, TrunkArea);
            ExcelDetailTableReference = AeroUtils.CreateKmsString(result, ExcelDetailTableReference);
            return result;
        }
        if (PassageType == TeeCrossPassageType.Blend)
        {
            var trunkSpeed = TrunkExpense / TrunkArea;
            var branchSpeed = BranchExpense / BranchArea;
            result = TeeCalculation.TeeBlend(FlowType, trunkSpeed, branchSpeed);
            ExcelDetailTableReference = AeroUtils.CreateKmsString(result, ExcelDetailTableReference);
            return result;
        }

        var fPassage = PassageArea / TrunkArea;
        var fBranch = BranchArea / TrunkArea;
        var qBranch = TrunkExpense.IsAlmostEqualTo(0.0) ? 0.0 : BranchExpense / TrunkExpense;
        if (TrunkArea.IsAlmostEqualTo(0.0) || fBranch.IsAlmostEqualTo(0.0))
            return result;

        switch (TeeType)
        {
            case TeeType.RoundRound:
                return TeeCalculation.TeeRoundRound(FlowType, PassageType, fPassage, fBranch, qBranch);
            case TeeType.RectangleRectangle:
                return TeeCalculation.TeeRectangleRectangle(FlowType, PassageType, fPassage, fBranch, qBranch);
        }
        return result;
    }
}

/// <summary>Крестовина = два виртуальных тройника.</summary>
public class CrossFi : LocalLoss
{
    public AbstractTee Tee1 { get; set; }
    public AbstractTee Tee2 { get; set; }

    public CrossFi(FamilyInstance instance, Element parent, Connector childConnector) : base(instance)
    {
        Tee1 = new FantomTee(instance, parent, childConnector, FantomTeePart.First);
        Tee2 = new FantomTee(instance, parent, childConnector, FantomTeePart.Second);
    }

    public override double CalculateLoss(double temperature)
    {
        try
        {
            GetParameters();
            Temperature = temperature;
            return CalculateKmsLoss(temperature);
        }
        catch
        {
            WarningMessage += LocalLoss.ProcessingWarning1 + Ids.GetValue(Element.Id) + LocalLoss.ProcessingWarning2;
            return 0.0;
        }
    }

    public override void GetParameters() { }

    public override double GetLocalLossFactor()
    {
        Tee1.KMS = Tee1.GetLocalLossFactor();
        Tee2.KMS = Tee2.GetLocalLossFactor();
        WarningMessage += Tee1.WarningMessage;
        WarningMessage += Tee2.WarningMessage;
        return Tee1.KMS + Tee2.KMS;
    }
}

public enum FantomTeePart { First, Second }

/// <summary>Виртуальный тройник крестовины (одна пара противоположных портов).</summary>
public class FantomTee : AbstractTee
{
    public CustomDuct TrunkDuct { get; set; }
    public CustomDuct PassageDuct { get; set; }
    public CustomDuct BranchDuct { get; set; }
    private readonly FantomTeePart _part;

    public FantomTee(FamilyInstance instance, Element parent, Connector childConnector, FantomTeePart part) : base(instance)
    {
        Parent = parent;
        _part = part;
        ChildConnector = childConnector;
    }

    public Connector ChildConnector { get; set; }

    public override double CalculateLoss(double temperature)
    {
        GetParameters();
        FindTeeType();
        Temperature = temperature;
        return 0.0;
    }

    public override void GetParameters()
    {
        var connectors = new List<Connector>();
        foreach (Connector c in ((FamilyInstance)Element).MEPModel.ConnectorManager.Connectors)
        {
            if (c.ConnectorType == ConnectorType.End)
                connectors.Add(c);
        }
        if (connectors.Count < 3)
            return;

        var childOwner = ChildConnector?.Owner;
        // ствол — порт, противоположный дочернему направлению
        Connector trunkConn = null;
        foreach (var c in connectors)
        {
            if (childOwner != null && c.Owner.Id == childOwner.Id)
                continue;
            if (trunkConn == null)
            {
                trunkConn = c;
                continue;
            }
            if (c.CoordinateSystem.BasisZ.IsAlmostEqualTo(-(ChildConnector?.CoordinateSystem.BasisZ ?? XYZ.BasisZ)) == false &&
                trunkConn.CoordinateSystem.BasisZ.IsAlmostEqualTo(-(ChildConnector?.CoordinateSystem.BasisZ ?? XYZ.BasisZ)))
            {
                // выбираем пару: для First — первые два найденных, для Second — оставшиеся
            }
        }

        // Разбиваем порты на две пары противоположных
        var remaining = connectors.Where(c => childOwner == null || c.Owner.Id != childOwner.Id).ToList();
        if (remaining.Count < 2)
            return;

        var pair = new List<(Connector A, Connector B)>();
        var used = new HashSet<int>();
        for (var i = 0; i < remaining.Count; i++)
        {
            if (used.Contains(i))
                continue;
            for (var j = i + 1; j < remaining.Count; j++)
            {
                if (used.Contains(j))
                    continue;
                if (remaining[i].CoordinateSystem.BasisZ.IsAlmostEqualTo(-remaining[j].CoordinateSystem.BasisZ))
                {
                    pair.Add((remaining[i], remaining[j]));
                    used.Add(i);
                    used.Add(j);
                    break;
                }
            }
        }
        if (pair.Count < (_part == FantomTeePart.First ? 1 : 2))
            return;

        var selected = _part == FantomTeePart.First ? pair[0] : pair[Math.Min(1, pair.Count - 1)];
        TrunkDuct = CreateDuctOf(selected.A.Owner);
        PassageDuct = CreateDuctOf(selected.B.Owner);
        BranchDuct = _part == FantomTeePart.First ? CreateDuctOf(ChildConnector?.Owner) : CreateDuctOf(ChildConnector?.Owner);

        if (PassageDuct == null || PassageDuct.Expense.IsAlmostEqualTo(0.0))
            PassageType = TeeCrossPassageType.Bend;
        else
            PassageType = TeeCrossPassageType.Passage;

        BuildDescription();
    }

    private static CustomDuct CreateDuctOf(Element element)
    {
        if (element is Duct)
            return new DuctLoss(element);
        if (element is FlexDuct)
            return new FlexDuctLoss(element);
        return null;
    }

    public override void FindTeeType()
    {
        var shapes = new[] { TrunkDuct?.Shape, PassageDuct?.Shape, BranchDuct?.Shape };
        if (shapes.All(s => s == ConnectorProfileType.Round))
            TeeType = TeeType.RoundRound;
        else if (shapes.All(s => s == ConnectorProfileType.Rectangular))
            TeeType = TeeType.RectangleRectangle;
        else
            TeeType = TrunkDuct?.Shape == ConnectorProfileType.Rectangular ? TeeType.RectangleRound : TeeType.RoundRectangle;
    }

    public override double GetLocalLossFactor()
    {
        if (PassageType == TeeCrossPassageType.Bend)
            return TeeCalculation.TeeBend(BranchDuct.HoleArea, TrunkDuct.HoleArea);
        var fPassage = PassageDuct.HoleArea / TrunkDuct.HoleArea;
        var fBranch = BranchDuct.HoleArea / TrunkDuct.HoleArea;
        var qBranch = TrunkDuct.Expense.IsAlmostEqualTo(0.0) ? 0.0 : BranchDuct.Expense / TrunkDuct.Expense;
        if (TrunkDuct.HoleArea.IsAlmostEqualTo(0.0))
            return 0.0;
        switch (TeeType)
        {
            case TeeType.RoundRound:
                return TeeCalculation.TeeRoundRound(FlowType, PassageType, fPassage, fBranch, qBranch);
            case TeeType.RectangleRectangle:
                return TeeCalculation.TeeRectangleRectangle(FlowType, PassageType, fPassage, fBranch, qBranch);
            default:
                return TeeCalculation.TeeRoundRound(FlowType, PassageType, fPassage, fBranch, qBranch);
        }
    }
}

/// <summary>Переход (адаптер).</summary>
public abstract class Adapter : LocalLoss
{
    public AdapterFlowType FlowType { get; set; }
    protected double Fn; // отношение площадей F/Fn

    protected Adapter(FamilyInstance instance, Connector connector) : base(instance)
    {
        Parent = connector?.Owner;
    }

    protected static (Connector In, Connector Out) FindInOut(FamilyInstance instance)
    {
        Connector first = null, second = null;
        foreach (Connector c in instance.MEPModel.ConnectorManager.Connectors)
        {
            if (c.ConnectorType != ConnectorType.End)
                continue;
            // направление потока по заявленному направлению соединителя
            if (c.AssignedFlowDirection == FlowDirectionType.In)
                first = c;
            else if (c.AssignedFlowDirection == FlowDirectionType.Out)
                second = c;
        }
        if (first == null || second == null)
        {
            var all = instance.MEPModel.ConnectorManager.Connectors.Cast<Connector>()
                .Where(c => c.ConnectorType == ConnectorType.End).ToList();
            if (all.Count >= 2)
            {
                first = all[0];
                second = all[1];
            }
        }
        return (first, second);
    }

    public static double AreaOf(Connector c) =>
        c.Shape == ConnectorProfileType.Round
            ? Math.PI * c.Radius * c.Radius
            : c.Width * c.Height;

    protected void DetermineFlowType(Connector small, Connector large)
    {
        FlowType = AdapterFlowType.Equal;
        if (small == null || large == null)
            return;
        var flow = FindInOut((FamilyInstance)Element);
        var inArea = flow.In != null ? AreaOf(flow.In) : 0.0;
        var outArea = flow.Out != null ? AreaOf(flow.Out) : 0.0;
        if (inArea.IsAlmostEqualTo(outArea))
            FlowType = AdapterFlowType.Equal;
        else if (inArea < outArea)
            FlowType = AdapterFlowType.Extension;
        else
            FlowType = AdapterFlowType.Narrowing;
        Fn = Math.Min(inArea, outArea) / Math.Max(inArea, outArea);
        if (Fn.IsAlmostEqualTo(0.0))
            Fn = 1.0;
    }

    protected static double AdapterFactor(AdapterFlowType type, bool roundOutlet, double fn) => type switch
    {
        AdapterFlowType.Narrowing => -0.35 * fn * fn + 0.6 * fn + 0.19 / fn,
        AdapterFlowType.Extension => roundOutlet
            ? 1.7 * (1.05 - fn) * fn * fn
            : 1.5 * (1.05 - fn) * fn * fn,
        _ => 0.0,
    };
}

public class RoundAdapter : Adapter
{
    public double DuctDiameterMax { get; set; }
    public double DuctDiameterMin { get; set; }

    public RoundAdapter(FamilyInstance instance, Connector connector) : base(instance, connector)
    {
        Description = "Круглый";
    }

    public override double CalculateLoss(double temperature)
    {
        try
        {
            GetParameters();
            Temperature = temperature;
            return CalculateKmsLoss(temperature);
        }
        catch
        {
            WarningMessage += LocalLoss.ProcessingWarning1 + Ids.GetValue(Element.Id) + LocalLoss.ProcessingWarning2;
            return 0.0;
        }
    }

    public override void GetParameters()
    {
        var flow = FindInOut((FamilyInstance)Element);
        Connector small = null, large = null;
        foreach (Connector c in ((FamilyInstance)Element).MEPModel.ConnectorManager.Connectors)
        {
            if (c.ConnectorType != ConnectorType.End)
                continue;
            if (c.AssignedFlowDirection == FlowDirectionType.In)
                small = c;
            else if (c.AssignedFlowDirection == FlowDirectionType.Out)
                large = c;
        }
        if (small == null || large == null)
        {
            small = flow.In;
            large = flow.Out;
        }
        DuctDiameterMin = small != null ? small.Radius * 2 * 304.8 : 0.0;
        DuctDiameterMax = large != null ? large.Radius * 2 * 304.8 : 0.0;
        DetermineFlowType(small, large);
    }

    public override double GetLocalLossFactor()
    {
        var result = AdapterFactor(FlowType, true, Fn);
        ExcelDetailTableReference = AeroUtils.CreateKmsString(result, ExcelDetailTableReference);
        return result;
    }
}

public class RectangleAdapter : Adapter
{
    public double DuctWidthMax { get; set; }
    public double DuctWidthMin { get; set; }
    public double DuctHeightMax { get; set; }
    public double DuctHeightMin { get; set; }

    public RectangleAdapter(FamilyInstance instance, Connector connector) : base(instance, connector)
    {
        Description = "Прямоугольный";
    }

    public override double CalculateLoss(double temperature)
    {
        try
        {
            GetParameters();
            Temperature = temperature;
            return CalculateKmsLoss(temperature);
        }
        catch
        {
            WarningMessage += LocalLoss.ProcessingWarning1 + Ids.GetValue(Element.Id) + LocalLoss.ProcessingWarning2;
            return 0.0;
        }
    }

    public override void GetParameters()
    {
        var p1 = Element.LookupParameter("Ширина воздуховода 1");
        var p2 = Element.LookupParameter("Ширина воздуховода 2");
        if (p1 != null && p2 != null)
        {
            DuctWidthMin = Math.Min(p1.AsDouble(), p2.AsDouble()) * 304.8;
            DuctWidthMax = Math.Max(p1.AsDouble(), p2.AsDouble()) * 304.8;
        }
        var h1 = Element.LookupParameter("Высота воздуховода 1");
        var h2 = Element.LookupParameter("Высота воздуховода 2");
        if (h1 != null && h2 != null)
        {
            DuctHeightMin = Math.Min(h1.AsDouble(), h2.AsDouble()) * 304.8;
            DuctHeightMax = Math.Max(h1.AsDouble(), h2.AsDouble()) * 304.8;
        }
        var flow = FindInOut((FamilyInstance)Element);
        DetermineFlowType(flow.In, flow.Out);
    }

    public override double GetLocalLossFactor()
    {
        var result = AdapterFactor(FlowType, false, Fn);
        ExcelDetailTableReference = AeroUtils.CreateKmsString(result, ExcelDetailTableReference);
        return result;
    }
}

public class RectangleRoundAdapter : Adapter
{
    public double DuctWidth { get; set; }
    public double DuctHeight { get; set; }
    public double DuctDiameter { get; set; }

    public RectangleRoundAdapter(FamilyInstance instance, Connector connector) : base(instance, connector)
    {
        Description = "Переменного сечения";
    }

    public override double CalculateLoss(double temperature)
    {
        try
        {
            GetParameters();
            Temperature = temperature;
            return CalculateKmsLoss(temperature);
        }
        catch
        {
            WarningMessage += LocalLoss.ProcessingWarning1 + Ids.GetValue(Element.Id) + LocalLoss.ProcessingWarning2;
            return 0.0;
        }
    }

    public override void GetParameters()
    {
        var w = Element.LookupParameter("Ширина воздуховода");
        var h = Element.LookupParameter("Высота воздуховода");
        var d = Element.LookupParameter("Диаметр воздуховода");
        if (w != null)
            DuctWidth = w.AsDouble() * 304.8;
        if (h != null)
            DuctHeight = h.AsDouble() * 304.8;
        if (d != null)
            DuctDiameter = d.AsDouble() * 304.8;
        var flow = FindInOut((FamilyInstance)Element);
        DetermineFlowType(flow.In, flow.Out);
    }

    public override double GetLocalLossFactor()
    {
        var result = AdapterFactor(FlowType, true, Fn);
        ExcelDetailTableReference = AeroUtils.CreateKmsString(result, ExcelDetailTableReference);
        return result;
    }
}

/// <summary>Колено (ξ=1,1).</summary>
public class Bend : LocalLoss
{
    public Bend(FamilyInstance instance) : base(instance) { }

    public override double CalculateLoss(double temperature)
    {
        try
        {
            GetParameters();
            Temperature = temperature;
            return CalculateKmsLoss(temperature);
        }
        catch
        {
            WarningMessage += LocalLoss.ProcessingWarning1 + Ids.GetValue(Element.Id) + LocalLoss.ProcessingWarning2;
            return 0.0;
        }
    }

    public override void GetParameters() { }

    public override double GetLocalLossFactor()
    {
        ExcelDetailTableReference = "+'Таблица КМС'!C10";
        return 1.1;
    }
}

/// <summary>Круглая врезка-отвод (ξ по углу).</summary>
public class RoundTap : LocalLoss
{
    public double Angle { get; set; }

    public RoundTap(FamilyInstance instance) : base(instance) { }

    public override double CalculateLoss(double temperature)
    {
        try
        {
            GetParameters();
            Temperature = temperature;
            return CalculateKmsLoss(temperature);
        }
        catch
        {
            WarningMessage += LocalLoss.ProcessingWarning1 + Ids.GetValue(Element.Id) + LocalLoss.ProcessingWarning2;
            return 0.0;
        }
    }

    public override void GetParameters() { }

    public override double GetLocalLossFactor()
    {
        var connectors = ((FamilyInstance)Element).MEPModel.ConnectorManager.Connectors
            .Cast<Connector>().Take(2).ToList();
        if (connectors.Count < 2)
            return 0.0;
        var d1 = connectors[0].CoordinateSystem.BasisZ;
        var d2 = connectors[1].CoordinateSystem.BasisZ;
        var cross = d1.CrossProduct(d2);
        Angle = d1.AngleTo(d2) * (180.0 / Math.PI);
        if (Angle.IsAlmostEqualTo(90.0))
            return 0.35;
        if (Angle <= 45.0)
            return 0.23;
        if (Angle > 45.0 && Angle < 90.0)
            return 0.23 + (0.35 - 0.23) * (Angle - 45.0) / 45.0;
        return 0.0;
    }
}

/// <summary>Прямоугольная врезка-отвод.</summary>
public class RectangleTap : LocalLoss
{
    public double Angle { get; set; }
    public double Radius { get; set; }
    public double DuctWidth { get; set; }
    public double DuctHeight { get; set; }

    public RectangleTap(FamilyInstance instance) : base(instance) { }

    public override double CalculateLoss(double temperature)
    {
        try
        {
            GetParameters();
            Temperature = temperature;
            return CalculateKmsLoss(temperature);
        }
        catch
        {
            WarningMessage += LocalLoss.ProcessingWarning1 + Ids.GetValue(Element.Id) + LocalLoss.ProcessingWarning2;
            return 0.0;
        }
    }

    public override void GetParameters() { }

    public override double GetLocalLossFactor()
    {
        var connectors = ((FamilyInstance)Element).MEPModel.ConnectorManager.Connectors
            .Cast<Connector>().Take(2).ToList();
        if (connectors.Count < 2)
            return 0.0;
        var c0 = connectors[0];
        DuctHeight = Math.Round(c0.Height * 304.8);
        DuctWidth = Math.Round(c0.Width * 304.8);
        var d1 = c0.CoordinateSystem.BasisZ;
        var d2 = connectors[1].CoordinateSystem.BasisZ;
        var angleRad = d1.AngleTo(d2);
        Angle = angleRad * (180.0 / Math.PI);
        var centerRadiusParam = Element.LookupParameter("Центр и радиус");
        if (centerRadiusParam != null)
            Radius = centerRadiusParam.AsDouble() * 304.8;
        else
        {
            var chord = c0.Origin.DistanceTo(connectors[1].Origin);
            Radius = Math.Round(chord / 2.0 / Math.Sin(angleRad / 2.0) * 304.8);
        }
        if (Radius.IsAlmostEqualTo(0.0))
            return 0.35;
        var a = 1.07 * Math.Log(2.0 / (2.0 * Radius / DuctWidth + 1.0)) - 1.0;
        return 0.25 * Math.Pow(DuctWidth / DuctHeight, 0.25) * a * a;
    }
}

/// <summary>Круглый клапан (ξ по таблице диаметров).</summary>
public class RoundValve : LocalLoss
{
    public int ValveDiameter { get; set; }

    public RoundValve(FamilyInstance instance) : base(instance) { }

    public override double CalculateLoss(double temperature)
    {
        try
        {
            GetParameters();
            Temperature = temperature;
            return CalculateKmsLoss(temperature);
        }
        catch
        {
            WarningMessage += LocalLoss.ProcessingWarning1 + Ids.GetValue(Element.Id) + LocalLoss.ProcessingWarning2;
            return 0.0;
        }
    }

    public override void GetParameters()
    {
        var p = Element.LookupParameter(AeroSection.DiameterParam);
        if (p != null)
        {
            ValveDiameter = (int)Math.Round(p.AsDouble() * 304.8);
            return;
        }
        foreach (Connector c in ((FamilyInstance)Element).MEPModel.ConnectorManager.Connectors)
        {
            if (c.ConnectorType == ConnectorType.End && c.Shape == ConnectorProfileType.Round)
                ValveDiameter = (int)Math.Round(c.Radius * 2 * 304.8);
        }
    }

    public override double GetLocalLossFactor()
    {
        var manual = Element.LookupParameter(AeroConst.ParamKms);
        if (manual != null && manual.AsDouble() > 0.0)
            return manual.AsDouble();
        return RoundValveLoss.GetValue(ValveDiameter);
    }
}

/// <summary>Прямоугольный клапан (ξ по таблице ширина×высота).</summary>
public class RectangleValve : LocalLoss
{
    public int ValveWidth { get; set; }
    public int ValveHeight { get; set; }

    public RectangleValve(FamilyInstance instance) : base(instance) { }

    public override double CalculateLoss(double temperature)
    {
        try
        {
            GetParameters();
            Temperature = temperature;
            return CalculateKmsLoss(temperature);
        }
        catch
        {
            WarningMessage += LocalLoss.ProcessingWarning1 + Ids.GetValue(Element.Id) + LocalLoss.ProcessingWarning2;
            return 0.0;
        }
    }

    public override void GetParameters()
    {
        var w = Element.LookupParameter("ADSK_Размер_Ширина");
        var h = Element.LookupParameter("ADSK_Размер_Высота");
        if (w != null && h != null && w.HasValue && h.HasValue)
        {
            ValveWidth = (int)Math.Round(w.AsDouble() * 304.8);
            ValveHeight = (int)Math.Round(h.AsDouble() * 304.8);
            return;
        }
        foreach (Connector c in ((FamilyInstance)Element).MEPModel.ConnectorManager.Connectors)
        {
            if (c.Shape == ConnectorProfileType.Rectangular)
            {
                ValveHeight = (int)Math.Round(c.Height * 304.8);
                ValveWidth = (int)Math.Round(c.Width * 304.8);
            }
        }
    }

    public override double GetLocalLossFactor()
    {
        var manual = Element.LookupParameter(AeroConst.ParamKms);
        if (manual != null && manual.AsDouble() > 0.0)
            return manual.AsDouble();
        return RectangleValveLoss.GetValue(ValveWidth, ValveHeight);
    }
}

/// <summary>Распределитель воздуха (табличные ξ).</summary>
public class Distributor : LocalLoss
{
    private static readonly Dictionary<Tuple<DistributorShape, DistributorHoleType, DistributorDirection>, double> Table =
        new Dictionary<Tuple<DistributorShape, DistributorHoleType, DistributorDirection>, double>
        {
            [Tuple.Create(DistributorShape.Rectangle, DistributorHoleType.Hole, DistributorDirection.Horizontal)] = 2.3,
            [Tuple.Create(DistributorShape.Rectangle, DistributorHoleType.Hole, DistributorDirection.Vertical)] = 2.7,
            [Tuple.Create(DistributorShape.Rectangle, DistributorHoleType.Ambrellar, DistributorDirection.Horizontal)] = 1.1,
            [Tuple.Create(DistributorShape.Rectangle, DistributorHoleType.Ambrellar, DistributorDirection.Vertical)] = 1.1,
            [Tuple.Create(DistributorShape.Round, DistributorHoleType.Hole, DistributorDirection.Horizontal)] = 2.3,
            [Tuple.Create(DistributorShape.Round, DistributorHoleType.Hole, DistributorDirection.Vertical)] = 2.7,
            [Tuple.Create(DistributorShape.Round, DistributorHoleType.Ambrellar, DistributorDirection.Horizontal)] = 1.1,
            [Tuple.Create(DistributorShape.Round, DistributorHoleType.Ambrellar, DistributorDirection.Vertical)] = 1.1,
        };

    public DistributorShape Shape { get; set; }
    public DistributorHoleType HoleType { get; set; }
    public DistributorDirection Direction { get; set; }

    public Distributor(FamilyInstance instance) : base(instance) { }

    public override double CalculateLoss(double temperature)
    {
        try
        {
            GetParameters();
            Temperature = temperature;
            return CalculateKmsLoss(temperature);
        }
        catch
        {
            WarningMessage += LocalLoss.ProcessingWarning1 + Ids.GetValue(Element.Id) + LocalLoss.ProcessingWarning2;
            return 0.0;
        }
    }

    public override void GetParameters()
    {
        var shapeParam = Element.LookupParameter("Форма");
        if (shapeParam != null)
        {
            var v = shapeParam.AsValueString()?.ToLowerInvariant();
            Shape = v != null && v.Contains("круг") ? DistributorShape.Round : DistributorShape.Rectangle;
        }
        var typeParam = Element.LookupParameter("Тип");
        if (typeParam != null)
        {
            var v = typeParam.AsValueString()?.ToLowerInvariant();
            HoleType = v != null && (v.Contains("зонт") || v.Contains("амбрелл")) ? DistributorHoleType.Ambrellar : DistributorHoleType.Hole;
        }
        var dirParam = Element.LookupParameter("Направление");
        if (dirParam != null)
        {
            var v = dirParam.AsValueString()?.ToLowerInvariant();
            Direction = v != null && v.Contains("верт") ? DistributorDirection.Vertical : DistributorDirection.Horizontal;
        }
    }

    public override double GetLocalLossFactor()
    {
        var num = 0.0;
        var manual = Element.LookupParameter(AeroConst.ParamKms);
        if (manual != null)
        {
            try { num = manual.AsDouble(); }
            catch { num = 0.0; }
        }
        var key = Tuple.Create(Shape, HoleType, Direction);
        if (Table.TryGetValue(key, out var value))
        {
            if (num <= 0.0)
                num = value;
            ExcelDetailTableReference = "+'Таблица КМС'!" + (HoleType == DistributorHoleType.Ambrellar ? "D2" : "C2");
        }
        return num;
    }
}

/// <summary>Заглушка.</summary>
public class CapFi : LocalLoss
{
    public CapFi(Element element) : base((FamilyInstance)element)
    {
        Element = element;
        Name = (element as FamilyInstance)?.Symbol?.Name ?? "";
        WarningMessage += "\nЗаглушка; ";
    }

    public override double CalculateLoss(double temperature) => 0.0;
    public override void GetParameters() { }
    public override double GetLocalLossFactor() => 0.0;
}

/// <summary>Вентилятор (проходной узел без потерь).</summary>
public class BlowerFi : LocalLoss
{
    public BlowerFi(Element element) : base(element as FamilyInstance)
    {
        Element = element;
        Name = (element as FamilyInstance)?.Symbol?.Name ?? "";
        WarningMessage += "\nВентилятор; ";
    }

    public override double CalculateLoss(double temperature) => 0.0;
    public override void GetParameters() { }
    public override double GetLocalLossFactor() => 0.0;
}

/// <summary>Пустой узел (начало расчёта).</summary>
public class EmptySection : AeroSection
{
    public EmptySection(Element element) { Element = element; }

    public override double CalculateLoss(double temperature) => 0.0;
    public override void GetParameters() { }
}

/// <summary>Ошибочный узел.</summary>
public class ErrorSection : AeroSection
{
    public ErrorSection(Element element) { Element = element; }

    public override double CalculateLoss(double temperature) => 0.0;
    public override void GetParameters() { }
}
