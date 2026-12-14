using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using NPlugin.Core;
using NPlugin.Infrastructure;

namespace NPlugin.Services.Aerodynamics;

/// <summary>Имена параметров и строковые константы аэродинамического расчёта.</summary>
public static class AeroConst
{
    public const string ParamStart = "Аэродинамика_Начало_Расчёта";
    public const string ParamFinish = "Аэродинамика_Конец_Расчёта";
    public const string ParamExclude = "Аэродинамика_Исключить_Элемент";
    public const string ParamKms = "Аэродинамика_КМС";
    public const string TextStart = "Начало расчёта";
    public const string TextFinish = "Конец расчёта";
    public const string TextExclude = "Элемент исключён";
    public const string Outside = "наружн";
    public const string Inside = "внутр";
    public const string FireProtection = "огнезащита";
    public const string BlowerName = "вент";

    public const string ErrorNoElements = "Система не содержит элементов";
    public const string ErrorNoOutElement = "Не найден элемент с отметкой в параметре \"Аэродинамика_Конец_Расчёта\". Для проверки возпользуйтесь командой \"Проверить параметры запуска\", запустив её на 3D виде системы ";
    public const string ErrorMoreThanOneOutElement = "Несколько элементов имеют отметку в параметре \"Аэродинамика_Конец_Расчёта\", отметьте только один элемент. Для проверки возпользуйтесь командой \"Проверить параметры запуска\", запустив её на 3D виде системы ";
    public const string ErrorNoInElements = "Не найдены элементы с отметкой в параметре \"Аэродинамика_Начало_Расчёта\", отметьте только один или несколько элементов. Для проверки возпользуйтесь командой \"Проверить параметры запуска\", запустив её на 3D виде системы ";
    public const string ErrorRecursionWay = "Ошибка при обходе системы id =";
    public const string ErrorFirstElement = "Ошибка при взятии первого элемента системы id = ";
}

public enum AeroSystemType { Supply, Exhaust, Fire, Recycle, Invalid }
public enum TeeType { Invalid, RoundRound, RectangleRectangle, RectangleRound, RoundRectangle }
public enum TeeCrossPassageType { Passage, Branch, Blend, Bend, Invalid }
public enum TeeCrossFlowType { Injection, Suction, Invalid }
public enum AdapterFlowType { Narrowing = 0, Extension = 1, Invalid = 2, Equal = 3 }
public enum DistributorHoleType { Hole, Ambrellar, Invalid }
public enum DistributorShape { Rectangle, Round, Invalid }
public enum DistributorDirection { Horizontal, Vertical, Invalid }

/// <summary>Базовый элемент расчётного пути.</summary>
public abstract class AeroSection
{
    public const string ExpenseParam = "Расход";
    public const string LengthParam = "Длина";
    public const string WidthParam = "Ширина";
    public const string HeightParam = "Высота";
    public const string DiameterParam = "Диаметр";
    public const string SpeedParam = "Скорость";
    public const string FrictionParam = "Шероховатость";

    public Element Element { get; set; }
    public string Name { get; set; }
    /// <summary>Расход, м³/с.</summary>
    public double Expense { get; set; }
    /// <summary>Длина, м.</summary>
    public double Lenght { get; set; }
    /// <summary>Скорость, м/с.</summary>
    public double Speed { get; set; }
    public double Temperature { get; set; }
    public string HoleType { get; set; }
    public double HoleLenght { get; set; }
    public double HoleWidth { get; set; }
    public double HoleDiameter { get; set; }
    public double HoleArea { get; set; }
    public double HydraulicDiameter { get; set; }
    /// <summary>Шероховатость, мм.</summary>
    public double FrictionFactor { get; set; }
    public double FrictionMeterLoss { get; set; }
    public double DynamicPressure { get; set; }
    public double AirKinVisc { get; set; } = 1.506E-05;
    public double TotalKMS { get; set; }
    public double LossFriction { get; set; }
    public double LossLocal { get; set; }
    public double LossOther { get; set; }
    public double LossTotal { get; set; }
    public string WarningMessage { get; set; } = "";
    public List<AeroSection> Sections { get; set; } = new List<AeroSection>();
    public string SectionIds { get; set; }
    public string AeroSystemName { get; set; }
    public int NumberInAeroSystem { get; set; }
    public string ExcelDetailTableReference { get; set; } = "";

    public abstract double CalculateLoss(double temperature);
    public abstract void GetParameters();

    public void GetSectionIds()
    {
        SectionIds += Element.Id.ToString() + "; ";
        foreach (var section in Sections)
            SectionIds += section.Element.Id.ToString() + "; ";
    }
}

/// <summary>Участок с потерями на трение (воздуховод).</summary>
public abstract class FrictionLoss : AeroSection
{
    public const string NanFrictionLossWarning =
        "\nНе удалось определить потери на трение, заполните расход воздуховода вручную, если это необходимо; ";

    public XYZ MiddlePoint { get; set; }

    protected FrictionLoss(Element element) { Element = element; }

    protected FrictionLoss(Element element, double lenghtFt, double expense)
    {
        Element = element;
        Lenght = lenghtFt * 0.3048;
        Expense = expense;
    }

    public abstract double CalculateFrictionLoss(double temperature);

    public double CalculateLocalLoss(double temperature)
    {
        var density = 353.0 / (273.0 + temperature);
        DynamicPressure = density * Speed * Speed / 2.0;
        LossLocal = TotalKMS * DynamicPressure;
        return LossLocal;
    }
}

/// <summary>Местное сопротивление (фитинг).</summary>
public abstract class LocalLoss : AeroSection
{
    public const string InjectionFlow = "На нагнетании";
    public const string SuctionFlow = "На всасывании";
    public const string PassagePassage = "На проход";
    public const string BranchPassage = "На ответвление";
    public const string BlendPassage = "На смешение";
    public const string BendPassage = "Колено";

    private const string KmsWarning = "\nНе удалось определить КМС элемента id=";
    private const string KmsWarningTail = ", для расчёта введите коэффициент вручную; ";
    public const string ProcessingWarning1 = "Не удалось обработать элемент id=";
    public const string ProcessingWarning2 = ", для расчёта введите КМС вручную";

    public bool BlowerFlag { get; set; }
    public Element Parent { get; set; }
    public double KMS { get; set; }
    public string ShortName { get; set; }
    public string Description { get; set; }

    protected LocalLoss(FamilyInstance instance)
    {
        Element = instance;
        Name = instance?.Symbol?.Name ?? "";
    }

    public abstract double GetLocalLossFactor();

    public override double CalculateLoss(double temperature)
    {
        GetParameters();
        Temperature = temperature;
        return CalculateKmsLoss(Temperature);
    }

    public double CalculateKmsLoss(double temperature)
    {
        KMS = Math.Round(GetLocalLossFactor(), 2);
        if (double.IsNaN(KMS))
        {
            KMS = 0.0;
            WarningMessage += KmsWarning + Ids.GetValue(Element.Id) + KmsWarningTail;
        }
        var param = Element.LookupParameter(AeroConst.ParamKms);
        if (param != null)
            param.Set(Math.Round(KMS, 3));

        var density = 353.0 / (273.0 + temperature);
        DynamicPressure = density * Speed * Speed / 2.0;
        LossLocal = KMS * DynamicPressure;
        return LossLocal;
    }
}

/// <summary>Воздуховод с геометрией сечения.</summary>
public abstract class CustomDuct : FrictionLoss
{
    public ConnectorProfileType Shape { get; set; }
    public Connector ShapeConnector { get; set; }

    protected CustomDuct(Element element) : base(element)
    {
        if (element is MEPCurve mep && mep.ConnectorManager?.Connectors != null && mep.ConnectorManager.Connectors.Size > 0)
        {
            foreach (Connector connector in mep.ConnectorManager.Connectors)
            {
                if (connector.ConnectorType == ConnectorType.End)
                {
                    ShapeConnector = connector;
                    Shape = connector.Shape;
                    return;
                }
            }
        }
        Shape = (ConnectorProfileType)(-1);
    }

    protected CustomDuct(Element element, double lenghtFt, double expense) : base(element, lenghtFt, expense)
    {
        if (element is MEPCurve mep && mep.ConnectorManager?.Connectors != null && mep.ConnectorManager.Connectors.Size > 0)
        {
            foreach (Connector connector in mep.ConnectorManager.Connectors)
            {
                if (connector.ConnectorType == ConnectorType.End)
                {
                    ShapeConnector = connector;
                    Shape = connector.Shape;
                    return;
                }
            }
        }
        Shape = (ConnectorProfileType)(-1);
    }

    public override void GetParameters()
    {
        if (Expense.IsAlmostEqualTo(0.0))
        {
            var p = Element.LookupParameter(ExpenseParam);
            Expense = (p != null ? p.AsDouble() : 0.0) * Math.Pow(0.3048, 3.0);
        }
        if (Lenght.IsAlmostEqualTo(0.0))
        {
            var p = Element.get_Parameter(BuiltInParameter.CURVE_ELEM_LENGTH);
            Lenght = p != null ? p.AsDouble() * 0.3048 : 0.0;
        }
        var speedParam = Element.get_Parameter((BuiltInParameter)(-1114107));
        Speed = speedParam != null ? speedParam.AsDouble() * 0.3048 : 0.0;

        switch ((int)Shape)
        {
            case 1: // прямоугольный
            {
                HoleType = "п";
                double a, b;
                if (Element.LookupParameter(WidthParam) != null && Element.LookupParameter(HeightParam) != null)
                {
                    a = Element.LookupParameter(WidthParam).AsDouble();
                    b = Element.LookupParameter(HeightParam).AsDouble();
                }
                else
                {
                    a = ShapeConnector.Width;
                    b = ShapeConnector.Height;
                }
                HoleLenght = Math.Max(a, b) * 0.3048;
                HoleWidth = Math.Min(a, b) * 0.3048;
                HoleArea = HoleLenght * HoleWidth;
                HydraulicDiameter = 2.0 * HoleLenght * HoleWidth / (HoleLenght + HoleWidth);
                break;
            }
            case 0: // круглый
            {
                HoleType = "к";
                if (Element.LookupParameter(DiameterParam) != null)
                    HoleDiameter = Element.LookupParameter(DiameterParam).AsDouble() * 0.3048;
                else
                    HoleDiameter = 2.0 * ShapeConnector.Radius * 0.3048;
                HoleArea = Math.PI * HoleDiameter * HoleDiameter / 4.0;
                HydraulicDiameter = HoleDiameter;
                break;
            }
        }
    }
}

/// <summary>Жёсткий воздуховод.</summary>
public class DuctLoss : CustomDuct
{
    public DuctLoss(Element element) : base(element)
    {
        if (element is MEPCurve mep && mep.Location is LocationCurve locationCurve)
            MiddlePoint = (locationCurve.Curve.GetEndPoint(0) + locationCurve.Curve.GetEndPoint(1)) / 2.0;
    }

    public DuctLoss(Element element, double lenghtFt, double expense, XYZ middlePoint) : base(element, lenghtFt, expense)
    {
        MiddlePoint = middlePoint;
    }

    public override double CalculateFrictionLoss(double temperature)
    {
        var viscosity = AirKinematicViscosity.GetValue(temperature);
        var reynolds = Speed * HydraulicDiameter / viscosity;
        var beta = reynolds * (FrictionFactor / HydraulicDiameter);
        if (beta <= 10.0)
            FrictionMeterLoss = 55.8446 * Speed * Speed /
                (HydraulicDiameter * Math.Pow(reynolds, 0.25) * (273.0 + temperature));
        else if (beta <= 500.0)
            FrictionMeterLoss = 19.415 * Math.Pow(FrictionFactor / HydraulicDiameter + 68.0 / reynolds, 0.25)
                * Speed * Speed / (HydraulicDiameter * (273.0 + temperature));
        else
            FrictionMeterLoss = 19.415 * Math.Pow(FrictionFactor / HydraulicDiameter, 0.25)
                * Speed * Speed / (HydraulicDiameter * (273.0 + temperature));
        LossFriction = FrictionMeterLoss * Lenght;
        return LossFriction;
    }

    public override double CalculateLoss(double temperature)
    {
        GetParameters();
        Temperature = temperature;
        DynamicPressure = 353.0 / (273.0 + Temperature) * Speed * Speed / 2.0;
        Name = (Element as Duct)?.DuctType?.Name ?? "";
        var roughnessParam = (Element as Duct)?.DuctType?.get_Parameter((BuiltInParameter)(-1140204));
        FrictionFactor = roughnessParam != null
            ? Math.Round(roughnessParam.AsDouble() * 304.8, 2, MidpointRounding.AwayFromZero)
            : 0.0;
        LossFriction = CalculateFrictionLoss(temperature);
        if (!double.IsNaN(LossFriction))
            return LossFriction;
        LossFriction = 0.0;
        WarningMessage += NanFrictionLossWarning;
        return LossFriction;
    }
}

/// <summary>Гибкий воздуховод.</summary>
public class FlexDuctLoss : CustomDuct
{
    public FlexDuctLoss(Element element) : base(element)
    {
        if (Element is MEPCurve mep && mep.Location is LocationCurve locationCurve)
            MiddlePoint = locationCurve.Curve.Evaluate(0.5, true);
    }

    public override double CalculateFrictionLoss(double temperature)
    {
        var density = 353.0 / (273.0 + temperature);
        FrictionMeterLoss = 0.05 * Speed * Speed * density / HydraulicDiameter;
        LossFriction = FrictionMeterLoss * Lenght;
        return LossFriction;
    }

    public override double CalculateLoss(double temperature)
    {
        GetParameters();
        Temperature = temperature;
        DynamicPressure = 353.0 / (273.0 + Temperature) * Speed * Speed / 2.0;
        Name = $"{(Element as FlexDuct)?.FlexDuctType?.Name} (id={Ids.GetValue(Element.Id)})";
        var roughnessParam = (Element as FlexDuct)?.FlexDuctType?.get_Parameter((BuiltInParameter)(-1140204));
        FrictionFactor = roughnessParam != null
            ? Math.Round(roughnessParam.AsDouble() * 304.8, 2, MidpointRounding.AwayFromZero)
            : 0.0;
        LossFriction = CalculateFrictionLoss(temperature);
        if (double.IsNaN(LossFriction))
        {
            LossFriction = 0.0;
            WarningMessage += NanFrictionLossWarning;
        }
        return LossFriction;
    }
}

/// <summary>Формулы местных сопротивлений тройников (по Идельчику).</summary>
public static class TeeCalculation
{
    private static readonly Dictionary<int, double> BlendSuction = new Dictionary<int, double>
    {
        [6] = 0.6, [8] = 0.8, [10] = 1.0, [12] = 1.6, [14] = 1.9, [16] = 2.5
    };

    private static readonly Dictionary<int, double> BlendInjection = new Dictionary<int, double>
    {
        [6] = 1.18, [8] = 1.32, [10] = 1.5, [12] = 1.72, [14] = 1.98, [16] = 2.28
    };

    private static double Interpolate(double x, double x1, double x2, double y1, double y2)
    {
        if (Math.Abs(x2 - x1) < 0.01)
            return (y1 + y2) / 2.0;
        return (y2 - y1) * (x - x1) / (x2 - x1) + y1;
    }

    public static double TeeBlend(TeeCrossFlowType flowType, double trunkSpeed, double branchSpeed)
    {
        var dictionary = flowType == TeeCrossFlowType.Suction ? BlendSuction : BlendInjection;
        var x = trunkSpeed / branchSpeed * 10.0;
        var key = (int)Math.Round(x);
        if (dictionary.TryGetValue(key, out var direct))
            return direct;
        var nearest = dictionary.OrderBy(k => Math.Abs(x - k.Key)).ToList();
        var k1 = nearest[0].Key;
        var k2 = nearest[1].Key;
        return Interpolate(x, k2, k1, dictionary[k2], dictionary[k1]);
    }

    public static double TeeBend(double branchArea, double trunkArea) =>
        0.15 + 0.7 * Math.Pow(branchArea / trunkArea, 2.0);

    public static double TeeRoundRound(TeeCrossFlowType flow, TeeCrossPassageType passage,
        double fPassage, double fBranch, double qBranch)
    {
        switch (flow)
        {
            case TeeCrossFlowType.Suction:
                switch (passage)
                {
                    case TeeCrossPassageType.Passage:
                        return Math.Pow(fPassage / (1.0 - qBranch), 2.0)
                            * (1.0 - fPassage + 0.5 * qBranch + 0.05)
                            * (1.7 + (0.5 / fBranch - 1.0) * qBranch - Math.Log((fPassage + fBranch) * qBranch));
                    case TeeCrossPassageType.Branch:
                        return Math.Pow(fBranch / qBranch, 2.0)
                            * (0.2 * qBranch + 3.5 * (fPassage / fBranch) * Math.Pow(1.0 / (fPassage + fBranch), 2.0)
                                * Math.Pow(qBranch, 2.0) - 0.5 * Math.Pow(fPassage / fBranch, 0.0));
                }
                break;
            case TeeCrossFlowType.Injection:
                switch (passage)
                {
                    case TeeCrossPassageType.Passage:
                        return 0.9 * Math.Pow(fPassage, 2.0) - 0.25 + 0.19 * (1.0 - qBranch) / fPassage
                            + (0.6 - 1.7 * fPassage) * fPassage / (1.0 - qBranch)
                            + 0.45 * Math.Pow(fPassage / (1.0 - qBranch), 2.0);
                    case TeeCrossPassageType.Branch:
                        return Math.Pow(fPassage / qBranch, 2.0) - 1.25 * (fBranch / qBranch) + 1.03
                            - 0.083 * (qBranch / fBranch);
                }
                break;
        }
        return 0.0;
    }

    public static double TeeRectangleRectangle(TeeCrossFlowType flow, TeeCrossPassageType passage,
        double fPassage, double fBranch, double qBranch)
    {
        switch (flow)
        {
            case TeeCrossFlowType.Suction:
                switch (passage)
                {
                    case TeeCrossPassageType.Passage:
                        var logP = Math.Log((fPassage - fBranch) * qBranch);
                        return Math.Pow(fPassage / (1.0 - qBranch), 2.0)
                            * (1.0 - fPassage + 0.5 * qBranch + 0.05)
                            * (1.5 + (0.5 / fBranch - 1.0) * qBranch - logP);
                    case TeeCrossPassageType.Branch:
                        var exponent = 0.3 / qBranch * Math.Log(fBranch / fPassage) - 2.0;
                        return Math.Pow(fBranch / qBranch, 2.0)
                            * (4.1 * Math.Pow(fPassage / fBranch, 1.25) * Math.Pow(qBranch, 1.5)
                                * Math.Pow(fPassage + fBranch, exponent) - 0.5 * fPassage / fBranch);
                }
                break;
            case TeeCrossFlowType.Injection:
                switch (passage)
                {
                    case TeeCrossPassageType.Passage:
                        return 0.45 * Math.Pow(fPassage / (1.0 - qBranch), 2.0)
                            + (0.6 - 1.7 * fPassage) * fPassage / (1.0 - qBranch)
                            - (0.25 - 0.9 * Math.Pow(fPassage, 2.0))
                            + 0.19 * (1.0 - qBranch) / fPassage;
                    case TeeCrossPassageType.Branch:
                        return 0.74 - 0.033 * (qBranch / fBranch) - 1.24 * (fBranch / qBranch)
                            + Math.Pow(fBranch / qBranch, 2.0);
                }
                break;
        }
        return 0.0;
    }

    public static double TeeRectangleRound(TeeCrossFlowType flow, TeeCrossPassageType passage,
        double passageSpeed, double fPassage, double fBranch, double qPassage, double qBranch)
    {
        switch (flow)
        {
            case TeeCrossFlowType.Suction:
                switch (passage)
                {
                    case TeeCrossPassageType.Passage:
                        return (1.0 - Math.Pow(fPassage, 2.0) + 0.5 * qBranch + 0.05)
                            * (1.5 + (0.5 / qPassage - 1.0) * qPassage - Math.Log((fPassage + fBranch) * qPassage))
                            * Math.Pow(fPassage / (1.0 - qPassage), 2.0);
                    case TeeCrossPassageType.Branch:
                        var n = qBranch / fBranch;
                        return (2.9 * n - 2.1 * Math.Pow(n, 2.0) + Math.Pow(n, 3.0) - 1.5) * Math.Pow(1.0 / n, 2.0);
                }
                break;
            case TeeCrossFlowType.Injection:
                switch (passage)
                {
                    case TeeCrossPassageType.Passage:
                        var n2 = qPassage / fPassage;
                        var a = 0.19 + 0.43 * fPassage;
                        var b = (0.665 - 2.685 * fPassage + 3.45 * Math.Pow(fPassage, 2.0)) * n2;
                        var c = (2.66 - 9.76 * fPassage + 8.2 * Math.Pow(fPassage, 2.0)) * Math.Pow(n2, 2.0);
                        var d = 7.63 * fPassage - 5.43 * Math.Pow(fPassage, 2.0) - 2.25 * Math.Pow(n2, 3.0);
                        return (a - b + c + d) * Math.Pow(1.0 / passageSpeed, 2.0);
                    case TeeCrossPassageType.Branch:
                        var n3 = qBranch / fBranch;
                        return (1.0 - 0.58 * n3 + 0.54 * Math.Pow(n3, 2.0) + 0.025 * Math.Pow(n3, 3.0))
                            * Math.Pow(1.0 / n3, 2.0);
                }
                break;
        }
        return 0.0;
    }

    public static double TeeRoundRectangle(TeeCrossFlowType flow, TeeCrossPassageType passage,
        double passageSpeed, double fPassage, double fBranch, double qPassage, double qBranch)
    {
        switch (flow)
        {
            case TeeCrossFlowType.Suction:
                switch (passage)
                {
                    case TeeCrossPassageType.Passage:
                        return (1.0 - Math.Log(fPassage) + 0.5 * qBranch + 0.05)
                            * (1.7 + (0.5 / fBranch - 1.0) * qBranch - Math.Log((fPassage + fBranch) * qBranch))
                            * Math.Pow(fPassage / (1.0 - qBranch), 2.0);
                    case TeeCrossPassageType.Branch:
                        var n = qBranch / fBranch;
                        return (2.9 * n - 2.1 * Math.Pow(n, 2.0) + Math.Pow(n, 3.0) - 1.5) * Math.Pow(1.0 / n, 2.0);
                }
                break;
            case TeeCrossFlowType.Injection:
                switch (passage)
                {
                    case TeeCrossPassageType.Passage:
                        var n2 = qPassage / fPassage;
                        return (0.6 + (0.6 - 1.7 * fPassage) * n2
                            - (0.25 - 0.9 * Math.Pow(fPassage, 2.0)) * Math.Pow(n2, 2.0)
                            + 0.19 * Math.Pow(n2, 3.0)) * Math.Pow(1.0 / n2, 2.0);
                    case TeeCrossPassageType.Branch:
                        var n3 = qBranch / fBranch;
                        return (1.0 - 0.42 * n3 + 0.81 * Math.Pow(n3, 2.0) - 0.06 * Math.Pow(n3, 3.0))
                            * Math.Pow(1.0 / n3, 2.0);
                }
                break;
        }
        return 0.0;
    }
}

/// <summary>Математические мелочи для расчёта.</summary>
public static class AeroMath
{
    public static bool IsAlmostEqualTo(this double a, double b) => Math.Abs(a - b) < 1e-9;
    public static double RoundToSignificant(double value, int digits) => value;
}
