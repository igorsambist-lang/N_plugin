using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using NPlugin.Core;
using NPlugin.Infrastructure;

namespace NPlugin.Services.Aerodynamics;

/// <summary>
/// Инженерная система для аэродинамического расчёта: разбор графа
/// воздуховодов от элемента «конец расчёта» к элементам «начало расчёта»,
/// построение деревьев расчётных путей.
/// </summary>
public class AeroSystem
{
    private readonly Document _doc;
    private readonly Category _ductFittingCat;
    private readonly Category _ductTerminalCat;
    private readonly Category _mechEquipmentCat;

    private Element _previousElement;
    private Connector _incomingConnector;
    private readonly Dictionary<long, long> _elementBranches = new Dictionary<long, long>();
    private List<AeroSection> _currentPath = new List<AeroSection>();
    private readonly List<long> _visitedKeys = new List<long>();
    private Element _errorElement;

    public bool Error { get; set; }
    public string ErrorText { get; set; }
    public bool IsChecked { get; set; } = true;
    public string Name { get; set; }
    public string Type { get; set; }
    public double Temperature { get; set; } = 20.0;
    /// <summary>Перепад высот системы, м.</summary>
    public double H { get; set; }
    public double LossTotal { get; set; }
    public double LossFire { get; set; }
    public double LossNormTotal { get; set; }
    public MechanicalSystem MechanicalSystem { get; set; }
    public List<List<AeroSection>> CalculationTree { get; set; } = new List<List<AeroSection>>();
    public List<AeroSection> MaxLossPath { get; set; } = new List<AeroSection>();
    public HashSet<long> CalculationElements { get; set; } = new HashSet<long>();
    public List<Element> OutElements { get; set; } = new List<Element>();
    public List<Element> InElements { get; set; } = new List<Element>();
    public List<Element> ExclusionElements { get; set; } = new List<Element>();
    public AeroSystemType SystemType { get; set; }
    public bool StartBlowerFlag { get; private set; }

    public AeroSystem(MechanicalSystem system, double temperature, Document doc)
    {
        _doc = doc;
        _ductFittingCat = doc.Settings.Categories.get_Item(BuiltInCategory.OST_DuctFitting);
        _ductTerminalCat = doc.Settings.Categories.get_Item(BuiltInCategory.OST_DuctTerminal);
        _mechEquipmentCat = doc.Settings.Categories.get_Item(BuiltInCategory.OST_MechanicalEquipment);
        MechanicalSystem = system;
        Temperature = temperature;
        Name = system.Name;
        Type = doc.GetElement(system.GetTypeId())?.Name ?? "";

        if (system.Elements == null || system.Elements.IsEmpty)
        {
            Error = true;
            ErrorText = AeroConst.ErrorNoElements;
            return;
        }

        if (Type.Contains("ADSK_Отработанный воздух")) SystemType = AeroSystemType.Exhaust;
        if (Type.Contains("ADSK_Вытяжка")) SystemType = AeroSystemType.Exhaust;
        if (Type.Contains("ADSK_Дымоудаление")) SystemType = AeroSystemType.Exhaust;
        if (Type.Contains("ADSK_Приток")) SystemType = AeroSystemType.Supply;
        if (Type.Contains("ADSK_Приточный воздух")) SystemType = AeroSystemType.Supply;
        if (Type.Contains("ADSK_Подпор")) SystemType = AeroSystemType.Fire;
        if (Type.Contains("ADSK_Рециркуляция")) SystemType = AeroSystemType.Recycle;

        StartBlowerFlag = SystemType is AeroSystemType.Supply or AeroSystemType.Fire or AeroSystemType.Recycle;

        foreach (Element element in system.Elements)
        {
            var finish = element.LookupParameter(AeroConst.ParamFinish);
            if (finish != null && finish.AsInteger() == 1)
                OutElements.Add(element);
            var start = element.LookupParameter(AeroConst.ParamStart);
            if (start != null && start.AsInteger() == 1)
                InElements.Add(element);
            var exclude = element.LookupParameter(AeroConst.ParamExclude);
            if (exclude != null && exclude.AsInteger() == 1)
                ExclusionElements.Add(element);
        }

        if (OutElements.Count == 0)
        {
            Error = true;
            ErrorText = AeroConst.ErrorNoOutElement + Name;
            return;
        }
        if (OutElements.Count > 1)
        {
            Error = true;
            ErrorText = AeroConst.ErrorMoreThanOneOutElement + Name;
            return;
        }
        if (InElements.Count == 0)
        {
            Error = true;
            ErrorText = AeroConst.ErrorNoInElements + Name;
            return;
        }

        H = ComputeHeightDifference(system);

        try
        {
            BuildTree();
        }
        catch
        {
            Error = true;
            ErrorText = AeroConst.ErrorRecursionWay + Ids.GetValue(_errorElement?.Id ?? ElementId.InvalidElementId);
        }
    }

    private static double ComputeHeightDifference(MechanicalSystem system)
    {
        double minZ = double.MaxValue, maxZ = double.MinValue;
        foreach (Element element in system.Elements)
        {
            if (element is not MEPCurve mep || mep.Location is not LocationCurve locationCurve)
                continue;
            foreach (var point in locationCurve.Curve.Tessellate())
            {
                minZ = Math.Min(minZ, point.Z);
                maxZ = Math.Max(maxZ, point.Z);
            }
        }
        return maxZ > minZ ? (maxZ - minZ) * 0.3048 : 0.0;
    }

    private void BuildTree()
    {
        foreach (var outElement in OutElements)
        {
            var key = Ids.GetValue(outElement.Id) * 1000;
            _visitedKeys.Add(key);
            TakeFirstElement(outElement);
        }

        if (Error) return;
        var reached = new HashSet<ElementId>(CalculationTree.SelectMany(path => path).Where(section => section?.Element != null).Select(section => section.Element.Id));
        var missing = InElements.Where(element => !ExclusionElements.Any(excluded => excluded.Id == element.Id) && !reached.Contains(element.Id)).ToList();
        if (CalculationTree.Count == 0 || missing.Count > 0)
        {
            Error = true;
            ErrorText = "Не найден полный расчётный путь. Недостигнутые элементы: " + string.Join(", ", missing.Select(element => Ids.GetValue(element.Id)));
            return;
        }

        // прикрепление местных потерь к соседним потерям на трение,
        // очистка дерева от узлов без трения
        foreach (var path in CalculationTree)
        {
            for (var j = 0; j < path.Count; j++)
            {
                if (path[j] is not LocalLoss localLoss)
                    continue;
                FrictionLoss before = null, after = null;
                for (var i = j; i >= 0; i--)
                {
                    if (path[i] is FrictionLoss f) { before = f; break; }
                }
                for (var i = j; i < path.Count; i++)
                {
                    if (path[i] is FrictionLoss f) { after = f; break; }
                }
                if (before != null && after != null)
                {
                    var target = before.Speed >= after.Speed ? before : after;
                    if (!target.Sections.Contains(localLoss))
                        target.Sections.Add(localLoss);
                }
                else if (after == null && before != null)
                {
                    if (!before.Sections.Contains(localLoss))
                        before.Sections.Add(localLoss);
                }
                else if (before == null && after != null)
                {
                    if (!after.Sections.Contains(localLoss))
                        after.Sections.Add(localLoss);
                }
            }

            var frictionOnly = path.Where(s => s is FrictionLoss or BlowerFi).ToList();
            var index = CalculationTree.IndexOf(path);
            CalculationTree[index] = frictionOnly;
        }

        foreach (var path in CalculationTree)
            path.Reverse();
    }

    private void TakeFirstElement(Element element)
    {
        AeroSection section = null;
        try
        {
            var nextElements = new List<Element>();
            var connectors = GetConnectors(element);
            foreach (Connector connector in connectors)
            {
                foreach (Connector referenced in connector.AllRefs)
                {
                    var owner = referenced.Owner;
                    if (Ids.GetValue(owner.Id) == Ids.GetValue(MechanicalSystem.Id) && owner is not DuctInsulation &&
                        Ids.GetValue(owner.Id) != Ids.GetValue(element.Id))
                    {
                        var exclude = owner.LookupParameter(AeroConst.ParamExclude);
                        if (exclude != null && exclude.AsInteger() == 1)
                            continue;
                        _previousElement = element;
                        _incomingConnector = referenced;
                        nextElements.Add(owner);
                        break;
                    }
                }
            }
            if (nextElements.Count == 0)
                throw new InvalidOperationException();

            if (element is Duct)
                section = new DuctLoss(element);
            else if (element is FlexDuct)
                section = new FlexDuctLoss(element);
            else if (element is FamilyInstance fi)
            {
                if (fi.IsDistributor())
                    section = new Distributor(fi);
                else if (SameCategory(fi, _mechEquipmentCat))
                    section = fi.IsBlower() ? new BlowerFi(fi) : new EmptySection(fi);
            }

            if (section == null)
                throw new InvalidOperationException();

            _currentPath.Add(section);
            foreach (var next in nextElements)
                WalkElement(next);
        }
        catch
        {
            Error = true;
            ErrorText = AeroConst.ErrorFirstElement + Ids.GetValue(element.Id);
            _errorElement = element;
        }
    }

    private void WalkElement(Element element)
    {
        try
        {
            _errorElement = element;
            var exclude = element.LookupParameter(AeroConst.ParamExclude);
            if (exclude != null && exclude.AsInteger() == 1)
                return;

            var branches = FindBranches(element);
            var sections = element is Duct or FlexDuct
                ? CreateDuctSections(element, branches)
                : CreateFamilyInstanceSections(element, branches);

            var startParam = element.LookupParameter(AeroConst.ParamStart);
            if (startParam != null && startParam.AsInteger() == 1 && branches.Count != 0)
            {
                _currentPath.Add(new EmptySection(element));
                CalculationTree.Add(new List<AeroSection>(_currentPath));
                _currentPath.Clear();
                return;
            }

            if (branches.Count == 0 && sections.First().Value.Count == 1)
            {
                if (startParam != null && startParam.AsInteger() == 1)
                {
                    var terminal = sections.First().Value.First() ?? new EmptySection(element);
                    _currentPath.Add(terminal);
                    CalculationTree.Add(new List<AeroSection>(_currentPath));
                    _currentPath.Clear();
                }
                else
                {
                    _currentPath.Clear();
                }
                return;
            }

            var nextOwners = branches.Values.Select(c => c.Owner).ToList();
            foreach (var key in sections.Keys)
            {
                var targetId = key / 1000;
                var next = nextOwners.FirstOrDefault(e => Ids.GetValue(e.Id) == targetId);
                if (next == null)
                    continue;
                var index = nextOwners.IndexOf(next);
                var branchSections = sections[key];
                _incomingConnector = branches.Values.ElementAt(index);
                _previousElement = element;
                var saved = new List<AeroSection>(_currentPath);
                _currentPath.AddRange(branchSections);
                if (!_visitedKeys.Contains(key))
                {
                    _visitedKeys.Add(key);
                    WalkElement(next);
                }
                _currentPath = new List<AeroSection>(saved);
            }
        }
        catch (Exception ex)
        {
            Error = true;
            ErrorText = (ErrorText ?? string.Empty) + Environment.NewLine + "Элемент " + Ids.GetValue(element.Id) + ": " + ex.Message;
            _errorElement = element;
            Log.Warn(Name + " — " + ErrorText);
        }
    }

    private static ConnectorSet GetConnectors(Element element)
    {
        if (element is MEPCurve mep)
            return mep.ConnectorManager?.Connectors;
        if (element is FamilyInstance fi)
            return fi.MEPModel?.ConnectorManager?.Connectors;
        return null;
    }

    private bool SameCategory(Element element, Category category) =>
        element.Category != null && category != null && Ids.GetValue(element.Category.Id) == Ids.GetValue(category.Id);

    /// <summary>Поиск следующих элементов по соединителям (без огнезащиты и обхода).</summary>
    private Dictionary<Connector, Connector> FindBranches(Element element)
    {
        var result = new Dictionary<Connector, Connector>();
        var connectors = GetConnectors(element);
        var skipElementId = _elementBranches.Count > 0 ? _elementBranches.Keys.First() / 100 : -1;

        foreach (Connector connector in connectors)
        {
            if (connector.ConnectorType != ConnectorType.End ||
                connector.Origin.IsAlmostEqualTo(_incomingConnector?.Origin ?? XYZ.Zero))
                continue;
            foreach (Connector referenced in connector.AllRefs)
            {
                var key = Ids.GetValue(referenced.Owner.Id) * 1000;
                if (referenced.ConnectorType != ConnectorType.End || referenced.Owner is DuctInsulation)
                    continue;
                var ownerName = referenced.Owner.Name ?? "";
                if (ownerName.ToLowerInvariant().Contains(AeroConst.FireProtection))
                    continue;
                if (Ids.GetValue(referenced.Owner.Id) == Ids.GetValue(element.Id) ||
                    Ids.GetValue(referenced.Owner.Id) == Ids.GetValue(_previousElement?.Id ?? ElementId.InvalidElementId))
                    continue;
                if (_visitedKeys.Contains(key))
                    continue;
                if (!result.ContainsKey(connector) &&
                    (_elementBranches.Count == 0 || Ids.GetValue(referenced.Owner.Id) != skipElementId))
                {
                    result.Add(connector, referenced);
                }
            }
        }

        _elementBranches.Clear();
        var counter = 1;
        foreach (var pair in result)
        {
            _elementBranches[Ids.GetValue(pair.Key.Owner.Id) * 100 + counter] = Ids.GetValue(pair.Value.Owner.Id);
            counter++;
        }
        return result;
    }

    /// <summary>Сечения для воздуховода: при нескольких ответвлениях воздуховод
    /// разбивается на участки с расходами суммы отходящих ветвей.</summary>
    private Dictionary<long, List<AeroSection>> CreateDuctSections(Element element, Dictionary<Connector, Connector> branches)
    {
        var result = new Dictionary<long, List<AeroSection>>();

        if (branches.Count == 1)
        {
            AeroSection section = element is Duct ? new DuctLoss(element) : new FlexDuctLoss(element);
            var key = Ids.GetValue(branches.Values.First().Owner.Id) * 1000;
            result.Add(key, new List<AeroSection> { section });
            return result;
        }

        if (branches.Count > 1 && element is Duct duct && element is not FlexDuct)
        {
            var locationCurve = (LocationCurve)duct.Location;
            if (locationCurve.Curve is Line line)
            {
                var p0 = line.GetEndPoint(0);
                var p1 = line.GetEndPoint(1);
                var incoming = _incomingConnector.Origin;
                if (!incoming.IsAlmostEqualTo(p0) && !incoming.IsAlmostEqualTo(p1))
                {
                    var direction = line.Direction;
                    var positive = new Dictionary<Connector, Connector>();
                    var negative = new Dictionary<Connector, Connector>();
                    foreach (var pair in branches)
                    {
                        var delta = direction.X * (pair.Key.Origin.X - incoming.X)
                            + direction.Y * (pair.Key.Origin.Y - incoming.Y)
                            + direction.Z * (pair.Key.Origin.Z - incoming.Z);
                        if (delta.IsAlmostEqualTo(0.0))
                            continue;
                        if (delta > 0.0)
                            positive.Add(pair.Key, pair.Value);
                        else
                            negative.Add(pair.Key, pair.Value);
                    }
                    result = CreateOrderedSegments(duct, incoming, positive, 1);
                    foreach (var pair in CreateOrderedSegments(duct, incoming, negative, 100))
                        result.Add(pair.Key, pair.Value);
                    return result;
                }
            }
        }

        return CreateOrderedSegments(element, _incomingConnector.Origin, branches, 1);
    }

    private Dictionary<long, List<AeroSection>> CreateOrderedSegments(
        Element element, XYZ from, Dictionary<Connector, Connector> branches, int offset)
    {
        var ordered = branches
            .OrderBy(b => b.Key.Origin.DistanceTo(from))
            .ToDictionary(b => b.Key, b => b.Value);
        var result = new Dictionary<long, List<AeroSection>>();
        var ductExpenses = new Dictionary<Connector, CustomDuct>();
        var path = new List<AeroSection>();

        // расход каждого ответвления — расход ближайшего воздуховода за фитингом
        foreach (var pair in ordered)
        {
            var fitting = pair.Value.Owner;
            var fittingConnectors = new List<Connector>();
            if (fitting is FamilyInstance fi)
            {
                foreach (Connector c in fi.MEPModel.ConnectorManager.Connectors)
                {
                    if (c.ConnectorType != ConnectorType.End)
                        continue;
                    foreach (Connector r in c.AllRefs)
                    {
                        if (r.ConnectorType == ConnectorType.End && r.Owner is not DuctInsulation &&
                            Ids.GetValue(r.Owner.Id) != Ids.GetValue(element.Id) &&
                            Ids.GetValue(r.Owner.Id) != Ids.GetValue(fitting.Id))
                            fittingConnectors.Add(r);
                    }
                }
            }
            ductExpenses[pair.Key] = AeroUtils.GetNearestDuct(element, fittingConnectors);
        }

        var last = ordered.Last().Key;
        var cursor = from;
        foreach (var pair in ordered)
        {
            var expense = ductExpenses.Where(d => ordered.ContainsKey(d.Key) && !ReferenceEquals(d.Key, pair.Key) ||
                                                   ordered.Keys.ToList().IndexOf(d.Key) > ordered.Keys.ToList().IndexOf(pair.Key))
                .Sum(d => d.Value?.Expense ?? 0.0);
            var point = (pair.Key.Origin + cursor) / 2.0;
            cursor = pair.Key.Origin;

            var isLast = pair.Key.Id == last.Id;
            var segment = new DuctLoss(element, pair.Key.Origin.DistanceTo(cursor), expense, point);
            path.Add(segment);
            var targetId = Ids.GetValue(pair.Value.Owner.Id);
            if (!isLast)
            {
                var inset = new InsetFi((FamilyInstance)pair.Value.Owner, element);
                path.Add(inset);
                result[targetId * 1000 + offset + 1] = new List<AeroSection>(path);
            }
            else
            {
                result[targetId * 1000 + offset] = new List<AeroSection>(path);
            }
        }
        return result;
    }

    /// <summary>Сечения для семейства по числу ответвлений.</summary>
    private Dictionary<long, List<AeroSection>> CreateFamilyInstanceSections(Element element, Dictionary<Connector, Connector> branches)
    {
        var result = new Dictionary<long, List<AeroSection>>();
        var fi = (FamilyInstance)element;
        AeroSection section = null;

        if (branches.Count == 0)
        {
            if (fi.IsDistributor())
                section = new Distributor(fi);
            else if (fi.IsCap())
                section = new CapFi(fi);
            result.Add(0L, new List<AeroSection> { section });
            return result;
        }

        if (branches.Count == 1)
        {
            if (fi.IsBlower()) section = new BlowerFi(fi);
            else if (fi.IsRectangleTap()) section = new RectangleTap(fi);
            else if (fi.IsRoundTap()) section = new RoundTap(fi);
            else if (fi.IsInset()) section = new InsetFi(fi, _previousElement);
            else if (fi.IsRectangleRoundAdapter()) section = new RectangleRoundAdapter(fi, _incomingConnector);
            else if (fi.IsRectangleAdapter()) section = new RectangleAdapter(fi, _incomingConnector);
            else if (fi.IsRoundAdapter()) section = new RoundAdapter(fi, _incomingConnector);
            else if (fi.IsRectangleValve()) section = new RectangleValve(fi);
            else if (fi.IsRoundValve()) section = new RoundValve(fi);
            else if (SameCategory(fi, _ductFittingCat) || SameCategory(fi, _ductTerminalCat))
                section = new Bend(fi);

            if (section == null) throw new InvalidOperationException("Неподдерживаемый соединительный элемент: " + fi.Name);
            var key = Ids.GetValue(branches.First().Value.Owner.Id) * 1000 + 1;
            result.Add(key, new List<AeroSection> { section });
            return result;
        }

        var sections = new List<List<AeroSection>>();
        if (branches.Count == 2)
        {
            foreach (var pair in branches)
                sections.Add(new List<AeroSection> { new TeeFi(fi, _previousElement, pair.Value) });
        }
        else if (branches.Count == 3)
        {
            foreach (var pair in branches)
                sections.Add(new List<AeroSection> { new CrossFi(fi, _previousElement, pair.Value) });
        }
        else
        {
            throw new InvalidOperationException("Неподдерживаемое число ответвлений: " + branches.Count + " — " + fi.Name);
        }

        var index = 0;
        foreach (var pair in branches)
        {
            var key = Ids.GetValue(pair.Value.Owner.Id) * 1000 + index + 1;
            result.Add(key, sections[index]);
            index++;
        }
        return result;
    }
}

/// <summary>Аэродинамический калькулятор: суммы потерь по путям, выбор
/// наибольшего пути, поправка для систем подпора.</summary>
public class AeroCalculator
{
    private const double Gravity = 9.81;
    private const double DefaultDensity = 1.2130584192439862;

    private readonly List<AeroSystem> _systems;
    private readonly double _outsideTemperature;
    private readonly double _windSpeed;

    public AeroCalculator(List<AeroSystem> systems, double outsideTemperature, double windSpeed)
    {
        _systems = systems;
        _outsideTemperature = outsideTemperature;
        _windSpeed = windSpeed;
    }

    public bool Run()
    {
        foreach (var system in _systems)
        {
            var maxLoss = 0.0;
            foreach (var path in system.CalculationTree)
            {
                var pathLoss = 0.0;
                var flag = system.StartBlowerFlag;
                var blowersLeft = path.Count(s => s is BlowerFi);
                var noBlower = blowersLeft == 0;

                for (var i = 0; i < path.Count; i++)
                {
                    if (path[i] is not FrictionLoss friction)
                    {
                        if (path[i] is BlowerFi)
                        {
                            blowersLeft--;
                            if (blowersLeft == 0)
                                flag = !system.StartBlowerFlag;
                        }
                        continue;
                    }

                    if (i == path.Count - 1 && noBlower)
                        flag = !flag;

                    if (friction.Element == null)
                        continue;

                    friction.TotalKMS = 0.0;
                    friction.WarningMessage = "";
                    friction.CalculateLoss(system.Temperature);
                    foreach (var attached in friction.Sections)
                    {
                        if (attached is not LocalLoss local)
                            continue;
                        local.BlowerFlag = flag;
                        local.KMS = 0.0;
                        local.WarningMessage = "";
                        local.CalculateLoss(system.Temperature);
                        friction.TotalKMS += local.KMS;
                        friction.WarningMessage += local.WarningMessage;
                        system.CalculationElements.Add(Ids.GetValue(local.Element.Id));
                    }
                    friction.CalculateLocalLoss(system.Temperature);
                    system.CalculationElements.Add(Ids.GetValue(friction.Element.Id));
                    if (!double.IsNaN(friction.WarningMessage.Length + friction.LossFriction))
                    {
                        friction.LossTotal = friction.LossFriction + friction.LossLocal + friction.LossOther;
                        pathLoss += friction.LossTotal;
                    }
                }

                double fireLoss;
                double total;
                if (system.SystemType == AeroSystemType.Fire)
                {
                    var densityOut = 353.0 / (273.0 + _outsideTemperature);
                    fireLoss = system.LossFire =
                        -0.6 * densityOut * _windSpeed * _windSpeed / 2.0
                        - Gravity * system.H * (densityOut - DefaultDensity);
                    total = pathLoss + fireLoss;
                }
                else
                {
                    fireLoss = 0.0;
                    total = pathLoss;
                }

                if (total >= maxLoss)
                {
                    maxLoss = total;
                    system.MaxLossPath = path;
                    system.LossTotal = pathLoss;
                    system.LossFire = fireLoss;
                    system.LossNormTotal = 1.2 * maxLoss / (353.0 / (273.0 + system.Temperature));
                }
            }
        }
        return true;
    }
}
