using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.UI;
using ClosedXML.Excel;
using NPlugin.Core.Localization;
using NPlugin.Core.Parametrization;
using NPlugin.Infrastructure;
using NPlugin.UI.ViewModels;

namespace NPlugin.Services;

public class ParametrizationService
{
    private readonly RevitActionRunner _runner;
    private readonly Document _document;

    public ParametrizationService(RevitActionRunner runner, Document document = null)
    {
        _runner = runner;
        _document = document;
    }

    public void Attach(ParametrizationViewModel vm)
    {
        vm.RunRequested += (config, checkOnly) => _runner.Run(ui =>
        {
            if (_document != null && ui.ActiveUIDocument?.Document?.Equals(_document) != true)
            {
                vm.Status = Loc.Get("Common_RefreshList");
                vm.Busy = false;
                return;
            }
            Run(ui.ActiveUIDocument, config, checkOnly, vm);
        });
    }

    private static void Run(UIDocument uidoc, ParametrizationConfig config, bool checkOnly, ParametrizationViewModel vm)
    {
        var doc = uidoc?.Document;
        if (doc == null || config == null)
        {
            vm.Status = Loc.Get("Status_NoDocument");
            return;
        }

        vm.Busy = true;
        var watch = Stopwatch.StartNew();
        var rows = new List<ParametrizationResultRow>();
        var simulatedValues = new Dictionary<long, Dictionary<string, object>>();
        var processed = 0;
        var differences = 0;
        var errors = 0;
        var matched = 0;
        var skippedSource = 0;
        var unchanged = 0;
        Transaction transaction = null;
        using (var scope = new CommandAnalyticsScope("Parametrization.Run"))
        try
        {
            if (!checkOnly)
            {
                transaction = new Transaction(doc, "N Plugin — параметризация");
                transaction.Start();
            }

            foreach (var strategy in config.Strategies.Where(s => s.Enabled))
            {
                using var workbook = OpenWorkbook(strategy.SourcePath);
                var worksheet = GetWorksheet(workbook, strategy.SourceWorksheet);
                foreach (var target in CollectTargets(uidoc, config.Scope, strategy.Kind))
                {
                    var source = GetSource(doc, target, strategy.Kind);
                    if (RequiresSource(strategy.Kind) && source == null)
                    {
                        skippedSource++;
                        continue;
                    }

                    foreach (var rule in strategy.Rules.Where(r => r.Enabled))
                    {
                        if (!string.IsNullOrWhiteSpace(rule.Categories) || !string.IsNullOrWhiteSpace(strategy.Categories))
                        {
                            if (!MatchesCategory(target, FirstNonEmpty(rule.Categories, strategy.Categories)))
                                continue;
                        }
                        var filter = FirstNonEmpty(rule.ParameterFilter, strategy.ParameterFilter);
                        if (!MatchesParameterFilter(target, filter))
                            continue;

                        matched++;
                        List<FormulaAssignment> assignments;
                        try
                        {
                            assignments = FormulaAssignments.Parse(rule.Formula);
                            if (assignments.Count == 0) throw new FormatException("Правило не содержит присваиваний.");
                        }
                        catch (Exception ex)
                        {
                            errors++;
                            AddRow(rows, strategy, rule, target, ex.Message);
                            continue;
                        }

                        if (!simulatedValues.TryGetValue(Ids.GetValue(target.Id), out var targetSimulated))
                        {
                            targetSimulated = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                            simulatedValues[Ids.GetValue(target.Id)] = targetSimulated;
                        }
                        var context = new RevitFormulaContext(doc, target, source, worksheet,
                            checkOnly ? targetSimulated : null);
                        var settings = new FormulaEvaluationSettings
                        {
                            Tolerance = rule.Tolerance,
                            CaseSensitive = rule.CaseSensitive,
                            Culture = Loc.Culture
                        };
                        foreach (var assignment in assignments)
                        {
                            try
                            {
                                var parameter = FindParameter(target, assignment.TargetParameter);
                                if (parameter == null)
                                    throw new InvalidOperationException("Параметр не найден: " + assignment.TargetParameter);
                                var value = FormulaEvaluator.Evaluate(assignment.Expression, context, settings);
                                if (!rule.WriteEmpty && (value == null || value as string == ""))
                                    continue;

                                value = NormalizeValue(doc, parameter, value);
                                if (assignment.Operator != "=")
                                {
                                    var current = ReadParameter(parameter);
                                    if (checkOnly && targetSimulated.TryGetValue(NormalizeParameterKey(assignment.TargetParameter), out var simulated)) current = simulated;
                                    var passed = ConditionMatches(parameter.StorageType, current, value, assignment.Operator, rule.Tolerance, rule.CaseSensitive);
                                    if (passed) unchanged++; else differences++;
                                    AddRow(rows, strategy, rule, target, (passed ? "Условие выполнено: " : "Условие не выполнено: ") + ConvertToString(current) + " " + assignment.Operator + " " + ConvertToString(value));
                                    continue;
                                }
                                var equal = ValuesEqual(parameter, value, rule.Tolerance, rule.CaseSensitive);
                                if (equal)
                                {
                                    unchanged++;
                                    if (checkOnly) targetSimulated[NormalizeParameterKey(assignment.TargetParameter)] = value;
                                    continue;
                                }
                                if (parameter.IsReadOnly) throw new InvalidOperationException("Параметр доступен только для чтения: " + parameter.Definition.Name);
                                if (checkOnly)
                                {
                                    differences++;
                                    AddRow(rows, strategy, rule, target, DisplayParameterValue(doc, parameter, ReadParameter(parameter)) + " → " + DisplayParameterValue(doc, parameter, value));
                                    targetSimulated[NormalizeParameterKey(assignment.TargetParameter)] = value;
                                }
                                else
                                {
                                    WriteParameter(doc, parameter, value);
                                    processed++;
                                    AddRow(rows, strategy, rule, target, DisplayParameterValue(doc, parameter, value));
                                }
                            }
                            catch (Exception ex)
                            {
                                errors++;
                                AddRow(rows, strategy, rule, target, ex.Message);
                            }
                        }
                    }
                }
            }

            if (transaction != null)
            {
                if (config.RollbackOnError && errors > 0)
                {
                    transaction.RollBack();
                    scope.Transaction(false);
                    vm.SetResults(rows, Loc.Get("Parametrization_RolledBack"));
                    return;
                }
                var committed = transaction.Commit() == TransactionStatus.Committed;
                scope.Transaction(committed);
                if (!committed) throw new InvalidOperationException("Revit отменил запись параметров.");
            }
            if (errors == 0) scope.Succeed();
            else if (processed > 0 || differences > 0) scope.PartiallySucceeded();
            vm.SetResults(rows, checkOnly
                ? $"Проверка завершена: отличий {differences}; ошибок {errors}; совпало {unchanged}; проверено правил {matched}; нет источника {skippedSource}; время {watch.Elapsed:mm\\:ss}."
                : $"Готово: записано значений {processed}; невыполненных условий {differences}; ошибок {errors}; совпало {unchanged}; проверено правил {matched}; нет источника {skippedSource}; время {watch.Elapsed:mm\\:ss}.");
        }
        catch (Exception ex)
        {
            if (transaction?.HasStarted() == true)
                transaction.RollBack();
            vm.Status = "Ошибка параметризации: " + ex.Message;
        }
        finally
        {
            transaction?.Dispose();
            vm.Busy = false;
        }
    }

    private static IEnumerable<Element> CollectTargets(UIDocument uidoc, ParametrizationScope scope, ParametrizationStrategyKind kind)
    {
        var doc = uidoc.Document;
        if (kind == ParametrizationStrategyKind.Types && scope == ParametrizationScope.Document)
            return new FilteredElementCollector(doc).WhereElementIsElementType().ToList();

        IEnumerable<Element> elements;
        if (scope == ParametrizationScope.SelectedElements)
            elements = uidoc.Selection.GetElementIds().Select(id => doc.GetElement(id)).Where(e => e != null);
        else if (scope == ParametrizationScope.ActiveView)
            elements = new FilteredElementCollector(doc, uidoc.ActiveView.Id).WhereElementIsNotElementType().ToList();
        else
            elements = new FilteredElementCollector(doc).WhereElementIsNotElementType().ToList();

        if (kind != ParametrizationStrategyKind.Types)
            return elements.ToList();

        var types = new Dictionary<long, Element>();
        foreach (var element in elements)
        {
            var type = doc.GetElement(element.GetTypeId());
            if (type != null)
                types[Ids.GetValue(type.Id)] = type;
        }
        return types.Values.ToList();
    }

    private static bool RequiresSource(ParametrizationStrategyKind kind) =>
        kind != ParametrizationStrategyKind.Elements && kind != ParametrizationStrategyKind.Types;

    private static Element GetSource(Document doc, Element target, ParametrizationStrategyKind kind)
    {
        switch (kind)
        {
            case ParametrizationStrategyKind.InHost:
                return (target as FamilyInstance)?.Host;
            case ParametrizationStrategyKind.InGroup:
                return doc.GetElement(target.GroupId);
            case ParametrizationStrategyKind.InAssembly:
                return doc.GetElement(target.AssemblyInstanceId);
            case ParametrizationStrategyKind.NestedFamilies:
                return (target as FamilyInstance)?.SuperComponent;
            case ParametrizationStrategyKind.OnLevel:
                return doc.GetElement(target.LevelId);
            case ParametrizationStrategyKind.InSpace:
                var spacePoint = GetPoint(target);
                return spacePoint == null ? null : doc.GetSpaceAtPoint(spacePoint);
            case ParametrizationStrategyKind.InRoom:
                var point = GetPoint(target);
                return point == null ? null : doc.GetRoomAtPoint(point);
            case ParametrizationStrategyKind.InMepSystem:
                if (target is MEPCurve curve)
                    return curve.MEPSystem;
                return MepGeometry.GetConnectors(target).Select(c => c.MEPSystem).FirstOrDefault(s => s != null);
            default:
                return null;
        }
    }

    private static XYZ GetPoint(Element element)
    {
        if (element.Location is LocationPoint point)
            return point.Point;
        if (element.Location is LocationCurve curve)
            return curve.Curve.Evaluate(0.5, true);
        var box = element.get_BoundingBox(null);
        return box == null ? null : (box.Min + box.Max) * 0.5;
    }

    private static bool MatchesCategory(Element element, string categories)
    {
        if (string.IsNullOrWhiteSpace(categories))
            return true;
        var names = categories.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim());
        foreach (var name in names)
        {
            if (string.Equals(element.Category?.Name, name, StringComparison.OrdinalIgnoreCase))
                return true;
            if (Enum.TryParse<BuiltInCategory>(name, true, out var builtIn) && element.Category != null
                && Ids.GetValue(element.Category.Id) == (long)builtIn)
                return true;
            if (long.TryParse(name, out var id) && element.Category != null && Ids.GetValue(element.Category.Id) == id)
                return true;
        }
        return false;
    }

    private static bool MatchesParameterFilter(Element element, string filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
            return true;
        foreach (var clause in filter.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var text = clause.Trim();
            string[] operators = { ">=", "<=", "!=", "<>", "=", ">", "<" };
            var op = operators.FirstOrDefault(o => text.IndexOf(o, StringComparison.Ordinal) > 0);
            if (op == null)
            {
                if (FindParameter(target: element, name: text) == null)
                    return false;
                continue;
            }
            var index = text.IndexOf(op, StringComparison.Ordinal);
            var parameter = FindParameter(element, text.Substring(0, index).Trim());
            if (parameter == null)
                return false;
            var actual = ReadParameter(parameter);
            var expected = text.Substring(index + op.Length).Trim().Trim('\'', '"');
            var comparison = Compare(actual, expected, out var equal);
            switch (op)
            {
                case "=": if (!equal) return false; break;
                case "!=":
                case "<>": if (equal) return false; break;
                case ">": if (comparison == null || comparison <= 0) return false; break;
                case ">=": if (comparison == null || comparison < 0) return false; break;
                case "<": if (comparison == null || comparison >= 0) return false; break;
                case "<=": if (comparison == null || comparison > 0) return false; break;
            }
        }
        return true;
    }

    private static int? Compare(object actual, string expected, out bool equal)
    {
        if (TryDouble(actual, out var left) && TryDouble(expected, out var right))
        {
            equal = Math.Abs(left - right) < 0.000001;
            return left.CompareTo(right);
        }
        var comparison = string.Compare(ConvertToString(actual), expected, StringComparison.OrdinalIgnoreCase);
        equal = comparison == 0;
        return comparison;
    }

    private static string NormalizeParameterKey(string name)
    {
        name = (name ?? "").Trim();
        if (name.StartsWith("$[", StringComparison.Ordinal) && name.EndsWith("]", StringComparison.Ordinal))
            return name.Substring(2, name.Length - 3);
        if (name.StartsWith("[", StringComparison.Ordinal) && name.EndsWith("]", StringComparison.Ordinal))
            return name.Substring(1, name.Length - 2);
        return name;
    }

    private static Parameter FindParameter(Element target, string name)
    {
        if (target == null || string.IsNullOrWhiteSpace(name))
            return null;
        name = NormalizeParameterKey(name);
        if (Guid.TryParse(name, out var guid)) return target.get_Parameter(guid);
        if (Enum.TryParse<BuiltInParameter>(name, true, out var builtIn) && Enum.IsDefined(typeof(BuiltInParameter), builtIn)) return target.get_Parameter(builtIn);
        var matches = target.Parameters.Cast<Parameter>()
            .Where(p => string.Equals(p.Definition?.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count > 1)
            throw new InvalidOperationException("Неоднозначный параметр «" + name + "». Укажите GUID или идентификатор встроенного параметра.");
        return matches.SingleOrDefault();
    }

    private static object ReadParameter(Parameter parameter)
    {
        if (parameter == null || !parameter.HasValue)
            return null;
        switch (parameter.StorageType)
        {
            case StorageType.Double: return parameter.AsDouble();
            case StorageType.Integer: return parameter.AsInteger();
            case StorageType.String: return parameter.AsString() ?? parameter.AsValueString() ?? "";
            case StorageType.ElementId: return Ids.GetValue(parameter.AsElementId());
            default: return parameter.AsValueString();
        }
    }

    private static string DisplayParameterValue(Document doc, Parameter parameter, object value)
    {
        if (parameter.StorageType == StorageType.Double && value != null && TryDouble(value, out var number))
        {
            var spec = parameter.Definition.GetDataType();
            if (UnitUtils.IsMeasurableSpec(spec))
                return UnitFormatUtils.Format(doc.GetUnits(), spec, number, false);
        }
        return ConvertToString(value);
    }

    private static object NormalizeValue(Document doc, Parameter parameter, object value)
    {
        if (parameter.StorageType == StorageType.Double && value is string formatted)
        {
            var spec = parameter.Definition.GetDataType();
            if (UnitUtils.IsMeasurableSpec(spec))
            {
                if (!UnitFormatUtils.TryParse(doc.GetUnits(), spec, formatted, out var parsed))
                    throw new FormatException("Невозможно преобразовать значение в единицы параметра: " + formatted);
                return parsed;
            }
        }
        if (parameter.StorageType == StorageType.ElementId)
            return Ids.GetValue(ResolveElementId(doc, parameter, value));
        return value;
    }
    private static void WriteParameter(Document doc, Parameter parameter, object value)
    {
        if (parameter.IsReadOnly)
            throw new InvalidOperationException("Параметр доступен только для чтения: " + parameter.Definition.Name);
        switch (parameter.StorageType)
        {
            case StorageType.Double:
                if (!parameter.Set(ToDouble(value)))
                    throw new InvalidOperationException("Revit не принял значение параметра " + parameter.Definition.Name);
                break;
            case StorageType.Integer:
                if (!parameter.Set(value is bool b ? (b ? 1 : 0) : checked((int)Math.Round(ToDouble(value)))))
                    throw new InvalidOperationException("Revit не принял значение параметра " + parameter.Definition.Name);
                break;
            case StorageType.String:
                if (!parameter.Set(ConvertToString(value)))
                    throw new InvalidOperationException("Revit не принял значение параметра " + parameter.Definition.Name);
                break;
            case StorageType.ElementId:
                if (!parameter.Set(ResolveElementId(doc, parameter, value)))
                    throw new InvalidOperationException("Revit не принял значение параметра " + parameter.Definition.Name);
                break;
            default:
                throw new InvalidOperationException("Тип параметра не поддерживается: " + parameter.Definition.Name);
        }
    }

    private static ElementId ResolveElementId(Document doc, Parameter parameter, object value)
    {
        if (value is ElementId id)
            return id;
        if (value is int || value is long || value is double)
            return Ids.Of(Convert.ToInt64(value, CultureInfo.InvariantCulture));
        var name = ConvertToString(value);
        var current = parameter.HasValue ? doc.GetElement(parameter.AsElementId()) : null;
        var category = current?.Category?.Id;
        var matches = new FilteredElementCollector(doc)
            .Where(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase) &&
                (current == null || e.GetType() == current.GetType() && (category == null || e.Category?.Id == category)))
            .Take(2).ToList();
        if (matches.Count == 0) throw new InvalidOperationException("Элемент не найден по имени: " + name);
        if (matches.Count > 1) throw new InvalidOperationException("Неоднозначное имя элемента: " + name + ". Укажите ElementId.");
        return matches[0].Id;
    }

    private static bool ValuesEqual(Parameter parameter, object value, double tolerance, bool caseSensitive) =>
        ConditionMatches(parameter.StorageType, ReadParameter(parameter), value, "==", tolerance, caseSensitive);

    private static bool ConditionMatches(StorageType storageType, object current, object expected, string operation, double tolerance, bool caseSensitive)
    {
        int comparison;
        if (storageType != StorageType.String && TryDouble(current, out var a) && TryDouble(expected, out var b))
            comparison = Math.Abs(a - b) <= tolerance ? 0 : a.CompareTo(b);
        else
            comparison = string.Compare(ConvertToString(current), ConvertToString(expected), caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
        switch (operation)
        {
            case "==": return comparison == 0;
            case "!=": case "<>": return comparison != 0;
            case ">": return comparison > 0;
            case ">=": return comparison >= 0;
            case "<": return comparison < 0;
            case "<=": return comparison <= 0;
            default: throw new FormatException("Неизвестный оператор: " + operation);
        }
    }
    private static bool TryDouble(object value, out double result)
    {
        if (value is double d) { result = d; return true; }
        if (value is int i) { result = i; return true; }
        if (value is long l) { result = l; return true; }
        if (value is bool b) { result = b ? 1 : 0; return true; }
        return double.TryParse(ConvertToString(value).Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out result);
    }

    private static double ToDouble(object value)
    {
        if (TryDouble(value, out var result))
            return result;
        throw new FormatException("Значение не является числом: " + ConvertToString(value));
    }

    private static string ConvertToString(object value)
    {
        if (value == null) return "";
        if (value is string text) return text;
        if (value is bool b) return b ? "True" : "False";
        return value is IFormattable formattable ? formattable.ToString(null, Loc.Culture) : value.ToString();
    }

    private static XLWorkbook OpenWorkbook(string path) =>
        string.IsNullOrWhiteSpace(path) ? null : new XLWorkbook(path);

    private static IXLWorksheet GetWorksheet(XLWorkbook workbook, string name)
    {
        if (workbook == null) return null;
        if (!string.IsNullOrWhiteSpace(name) && workbook.Worksheets.TryGetWorksheet(name, out var selected))
            return selected;
        return workbook.Worksheets.FirstOrDefault();
    }

    private static string FirstNonEmpty(string first, string second) => string.IsNullOrWhiteSpace(first) ? second : first;

    private static void AddRow(ICollection<ParametrizationResultRow> rows, ParametrizationStrategy strategy,
        ParametrizationRule rule, Element target, string result)
    {
        if (rows.Count >= 5000)
            return;
        rows.Add(new ParametrizationResultRow
        {
            Strategy = strategy.Name,
            Rule = rule.Name,
            ElementId = Ids.GetValue(target.Id).ToString(CultureInfo.InvariantCulture),
            Result = result
        });
    }

    private sealed class RevitFormulaContext : IFormulaContext
    {
        private readonly Document _doc;
        private readonly Element _target;
        private readonly Element _source;
        private readonly IXLWorksheet _worksheet;
        private readonly IDictionary<string, object> _simulated;

        public RevitFormulaContext(Document doc, Element target, Element source, IXLWorksheet worksheet,
            IDictionary<string, object> simulated = null)
        {
            _doc = doc;
            _target = target;
            _source = source;
            _worksheet = worksheet;
            _simulated = simulated;
        }

        public bool TryGetValue(string reference, out object value)
        {
            value = null;
            var source = reference.StartsWith("@", StringComparison.Ordinal);
            var element = source ? _source : _target;
            if (element == null)
                return false;
            var name = reference.Length > 0 && (reference[0] == '$' || reference[0] == '@')
                ? reference.Substring(1) : reference;
            name = name.Trim('[', ']');
            var separator = name.IndexOf('|');
            if (separator >= 0)
            {
                var owner = name.Substring(0, separator);
                var parameterName = name.Substring(separator + 1);
                var related = GetRelated(element, owner);
                if (related == null)
                    return false;
                value = ReadParameter(FindParameter(related, parameterName));
                return value != null || FindParameter(related, parameterName) != null;
            }

            if (!source && _simulated != null && _simulated.TryGetValue(name, out value))
                return true;

            var parameter = FindParameter(element, name);
            if (parameter != null)
            {
                value = ReadParameter(parameter);
                return true;
            }

            switch (name.ToLowerInvariant())
            {
                case "id":
                case "elementid": value = Ids.GetValue(element.Id); return true;
                case "name":
                case "имя": value = element.Name; return true;
                case "category":
                case "категория": value = element.Category?.Name ?? ""; return true;
                case "typename": value = _doc.GetElement(element.GetTypeId())?.Name ?? ""; return true;
                case "levelname": value = (_doc.GetElement(element.LevelId) as Level)?.Name ?? ""; return true;
                default: return false;
            }
        }

        public object GetCellValue(string address)
        {
            if (_worksheet == null || string.IsNullOrWhiteSpace(address))
                throw new InvalidOperationException("Не подключён источник данных Excel.");
            var cell = _worksheet.Cell(address.Trim().ToUpperInvariant());
            if (cell == null || cell.IsEmpty()) return "";
            if (cell.DataType == XLDataType.Number) return cell.GetDouble();
            if (cell.DataType == XLDataType.Boolean) return cell.GetBoolean();
            return cell.Value.ToString();
        }

        private Element GetRelated(Element element, string owner)
        {
            switch (owner.Trim().ToLowerInvariant())
            {
                case "type":
                case "тип": return _doc.GetElement(element.GetTypeId());
                case "level":
                case "уровень": return _doc.GetElement(element.LevelId);
                case "host":
                case "основа": return (element as FamilyInstance)?.Host;
                case "room":
                case "помещение": return GetPoint(element) == null ? null : _doc.GetRoomAtPoint(GetPoint(element));
                case "fromroom": return (element as FamilyInstance)?.FromRoom;
                case "toroom": return (element as FamilyInstance)?.ToRoom;
                default: return null;
            }
        }
    }
}
