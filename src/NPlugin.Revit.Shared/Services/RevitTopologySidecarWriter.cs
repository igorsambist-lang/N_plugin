using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using NPlugin.Core;
using NPlugin.Core.ClashAnalysis;
using NPlugin.Infrastructure;
using NPlugin.UI.ViewModels;

namespace NPlugin.Services;

public static class RevitTopologySidecarWriter
{
    public static void Write(Document host, IEnumerable<ClashRow> rows, string path)
    {
        if (host == null) throw new ArgumentNullException(nameof(host));
        var list = (rows ?? Enumerable.Empty<ClashRow>()).ToList();
        if (list.Count == 0) throw new InvalidOperationException("Нет импортированных коллизий для sidecar.");
        if (list.Select(row => row.ProjectId + "|" + row.RunId).Distinct(StringComparer.Ordinal).Count() != 1)
            throw new InvalidOperationException("Sidecar должен относиться к одному ProjectId и RunId.");
        if (string.IsNullOrWhiteSpace(list[0].ProjectId) || string.IsNullOrWhiteSpace(list[0].RunId))
            throw new InvalidOperationException("XML не содержит ProjectId/RunId sidecar N Plugin.");
        var sidecar = new RevitTopologySidecar
        {
            ProjectId = list[0].ProjectId,
            SourceRunId = list[0].RunId,
            SourceRevision = list[0].SourceRevision ?? "",
            HostDocumentPath = host.PathName ?? "",
        };
        var inputs = list.SelectMany(row => new[]
        {
            new Input(row.AModelId, row.AModel, row.AUniqueId, row.AId, row.ALinkInstanceId),
            new Input(row.BModelId, row.BModel, row.BUniqueId, row.BId, row.BLinkInstanceId),
        }).Where(input => input.ElementId > 0 || !string.IsNullOrWhiteSpace(input.UniqueId))
          .GroupBy(input => input.Key, StringComparer.Ordinal).Select(group => group.First()).ToList();
        foreach (var input in inputs)
        {
            var record = new RevitTopologyRecord
            {
                ModelId = input.ModelId ?? "",
                ModelName = input.ModelName ?? "",
                UniqueId = input.UniqueId ?? "",
                ElementId = input.ElementId,
                ResolutionQuality = "Unresolved",
                LinkInstancePath = string.IsNullOrWhiteSpace(input.LinkInstanceId) ? new List<string>() : new List<string> { input.LinkInstanceId },
            };
            var matches = ClashService.ResolveGeometry(host, input.ElementId, input.UniqueId, input.ModelName, input.LinkInstanceId,
                Transform.Identity, new HashSet<string>(StringComparer.OrdinalIgnoreCase)).ToList();
            record.ResolutionQuality = matches.Count > 1 ? "Ambiguous" : "Unresolved";
            if (matches.Count != 1 || matches[0].Element == null || matches[0].DataUnavailable)
            {
                record.Warnings.Add("Элемент не найден однозначно в активном документе/связях.");
                sidecar.Warnings.Add(record.ModelName + ":" + record.UniqueId + " · " + record.ResolutionQuality);
                sidecar.Elements.Add(record);
                continue;
            }
            var resolved = matches[0];
            var element = resolved.Element;
            record.ResolutionQuality = "Resolved";
            record.SourceDocumentPath = element.Document.PathName ?? "";
            if (File.Exists(record.SourceDocumentPath))
            {
                record.SourceWriteTimeUtc = File.GetLastWriteTimeUtc(record.SourceDocumentPath);
                record.SourceFileLength = new FileInfo(record.SourceDocumentPath).Length;
                record.SourceFileSha256 = HashFile(record.SourceDocumentPath);
            }
            record.IsPinned = element.Pinned;
            record.IsHosted = (element as FamilyInstance)?.Host != null;
            record.EndpointsAllowTranslation = ExplicitBoolean(element, "NPlugin Endpoints Allow Translation");
            record.SystemName = MepUtils.SystemName(element);
            ExtractGravity(element, record);
            ExtractNominalDiameter(element, record);
            ExtractSectionDimensions(element, record);
            ExtractAerodynamics(element, record);
            ExtractCriticalPath(element, record);
            ExtractRoutingPreferences(element, record);
            ExtractConnectors(element, resolved.HostTransform ?? Transform.Identity, record);
            if (element is MEPCurve curve && curve.Location is LocationCurve location && location.Curve is Line line)
            {
                record.IsStraightSegment = true;
                record.SegmentStart = Point(line.GetEndPoint(0), resolved.HostTransform);
                record.SegmentEnd = Point(line.GetEndPoint(1), resolved.HostTransform);
            }
            sidecar.Elements.Add(record);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, Json.Serialize(sidecar));
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static void ExtractGravity(Element element, RevitTopologyRecord record)
    {
        if (!(element is Pipe pipe))
        {
            if (element is MEPCurve) record.IsGravityFlow = false;
            return;
        }
        if (!(pipe.MEPSystem is PipingSystem system)) return;
        var type = system.SystemType.ToString();
        var gravity = type == "Sanitary" || type == "Storm" || type == "Drainage";
        var parameter = pipe.get_Parameter(BuiltInParameter.RBS_PIPE_SLOPE);
        if (parameter != null && parameter.HasValue) record.Slope = parameter.AsDouble();
        record.IsGravityFlow = gravity && record.Slope.HasValue ? record.Slope.Value > 0 : !gravity ? false : (bool?)null;
    }

    private static void ExtractNominalDiameter(Element element, RevitTopologyRecord record)
    {
        var parameter = element.get_Parameter(BuiltInParameter.RBS_CURVE_DIAMETER_PARAM);
        if (parameter == null || !parameter.HasValue) return;
        var value = parameter.AsDouble();
        if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0) return;
        record.NominalDiameterMillimeters = value * 304.8;
        record.NominalDiameterSource = "RBS_CURVE_DIAMETER_PARAM; Revit internal feet";
    }

    private static void ExtractSectionDimensions(Element element, RevitTopologyRecord record)
    {
        try
        {
            var shapes = MepGeometry.GetConnectors(element).Select(connector => connector.Shape)
                .Where(shape => shape != ConnectorProfileType.Invalid).Distinct().ToList();
            record.ProfileShape = shapes.Count == 1 ? shapes[0].ToString() : shapes.Count > 1 ? "Mixed" : "Unknown";
        }
        catch (Exception ex)
        {
            record.ProfileShape = "Unknown";
            record.Warnings.Add("Connector profile: " + ex.Message);
        }
        record.WidthMillimeters = LengthMillimeters(element.get_Parameter(BuiltInParameter.RBS_CURVE_WIDTH_PARAM));
        record.HeightMillimeters = LengthMillimeters(element.get_Parameter(BuiltInParameter.RBS_CURVE_HEIGHT_PARAM));
        if (record.NominalDiameterMillimeters.HasValue)
        {
            record.RoutingPrimarySizeMillimeters = record.NominalDiameterMillimeters;
            record.RoutingPrimarySizeSource = record.NominalDiameterSource;
            return;
        }
        var primarySize = element.LookupParameter("NPlugin Routing Primary Size");
        if (primarySize == null) return;
        var value = LengthMillimeters(primarySize);
        if (!value.HasValue)
        {
            record.Warnings.Add("NPlugin Routing Primary Size должен быть положительной длиной во внутренних единицах Revit.");
            return;
        }
        record.RoutingPrimarySizeMillimeters = value;
        record.RoutingPrimarySizeSource = "NPlugin Routing Primary Size; project-defined PrimarySizeCriterion mapping";
    }

    private static double? LengthMillimeters(Parameter parameter, bool allowZero = false)
    {
        if (parameter == null || !parameter.HasValue || parameter.StorageType != StorageType.Double ||
            parameter.Definition == null || parameter.Definition.GetDataType() != SpecTypeId.Length) return null;
        var value = parameter.AsDouble();
        return double.IsNaN(value) || double.IsInfinity(value) || value < 0 || (!allowZero && value <= 0) ? (double?)null : value * 304.8;
    }

    private static void ExtractAerodynamics(Element element, RevitTopologyRecord record)
    {
        if (!(element is Duct) && !(element is FlexDuct)) return;
        record.IsFlexibleDuct = element is FlexDuct;
        var roughness = element.Document.GetElement(element.GetTypeId())?.get_Parameter((BuiltInParameter)(-1140204));
        record.RoughnessMillimeters = LengthMillimeters(roughness, true);
        if (record.RoughnessMillimeters.HasValue) record.RoughnessSource = "DuctType roughness; BuiltInParameter -1140204; Revit internal feet";
        var flow = element.get_Parameter(BuiltInParameter.RBS_DUCT_FLOW_PARAM);
        if (flow != null && flow.HasValue)
        {
            if (flow.StorageType != StorageType.Double || flow.Definition == null || flow.Definition.GetDataType() != SpecTypeId.AirFlow)
                record.Warnings.Add("RBS_DUCT_FLOW_PARAM имеет неподдерживаемый тип данных.");
            else
            {
                var value = Math.Abs(flow.AsDouble()) * Math.Pow(0.3048, 3.0);
                if (!double.IsNaN(value) && !double.IsInfinity(value) && value > 0)
                {
                    record.FlowCubicMetersPerSecond = value;
                    record.FlowSource = "RBS_DUCT_FLOW_PARAM; absolute value; Revit internal ft³/s";
                }
            }
        }
        var temperature = element.LookupParameter("NPlugin Air Temperature Celsius");
        if (temperature == null || !temperature.HasValue) return;
        if (temperature.StorageType != StorageType.Double || temperature.Definition == null || temperature.Definition.GetDataType() != SpecTypeId.HvacTemperature)
        {
            record.Warnings.Add("NPlugin Air Temperature Celsius должен иметь тип температуры ОВ.");
            return;
        }
        var celsius = temperature.AsDouble() - 273.15;
        if (double.IsNaN(celsius) || double.IsInfinity(celsius) || celsius <= -273.15) return;
        record.AirTemperatureCelsius = celsius;
        record.AirTemperatureSource = "NPlugin Air Temperature Celsius; Revit internal Kelvin";
    }

    private static void ExtractCriticalPath(Element element, RevitTopologyRecord record)
    {
        try
        {
            var system = (element as MEPCurve)?.MEPSystem;
            if (system == null) return;
            var sectionNumbers = system.GetCriticalPathSectionNumbers();
            if (sectionNumbers == null || sectionNumbers.Count == 0) return;
            var containsElement = false;
            var totalKgfPerSquareFoot = 0.0;
            foreach (var sectionNumber in sectionNumbers)
            {
                var section = system.GetSectionByNumber(sectionNumber);
                if (section == null)
                {
                    record.Warnings.Add("Критический путь содержит недоступную секцию " + sectionNumber + ".");
                    return;
                }
                if (section.GetElementIds().Contains(element.Id)) containsElement = true;
                var loss = section.TotalPressureLoss;
                if (double.IsNaN(loss) || double.IsInfinity(loss) || loss < 0)
                {
                    record.Warnings.Add("Секция критического пути " + sectionNumber + " имеет неподтверждённую TotalPressureLoss.");
                    return;
                }
                totalKgfPerSquareFoot += loss;
            }
            if (!containsElement) return;
            record.SystemCriticalPathVerified = true;
            record.SystemCriticalPathPressureLossPascals = totalKgfPerSquareFoot * 9.80665 / (0.3048 * 0.3048);
            record.SystemCriticalPathSource = "MEPSystem.GetCriticalPathSectionNumbers + MEPSection.TotalPressureLoss; kgf/ft² → Pa";
        }
        catch (Exception ex)
        {
            record.Warnings.Add("Critical path: " + ex.Message);
        }
    }

    private static void ExtractRoutingPreferences(Element element, RevitTopologyRecord record)
    {
        if (!(element is MEPCurve curve)) return;
        try
        {
            var type = element.Document.GetElement(curve.GetTypeId()) as MEPCurveType;
            var manager = type?.RoutingPreferenceManager;
            if (manager == null) return;
            record.PreferredJunctionType = manager.PreferredJunctionType.ToString();
            foreach (var group in Enum.GetValues(typeof(RoutingPreferenceRuleGroupType)).Cast<RoutingPreferenceRuleGroupType>()
                .Where(value => value != RoutingPreferenceRuleGroupType.Undefined))
                for (var index = 0; index < manager.GetNumberOfRules(group); index++)
                {
                    var rule = manager.GetRule(group, index);
                    var part = rule.MEPPartId == null ? null : element.Document.GetElement(rule.MEPPartId);
                    var preference = new RoutingPreferenceRecord
                    {
                        GroupType = group.ToString(),
                        PartId = rule.MEPPartId == null ? (long?)null : Ids.GetValue(rule.MEPPartId),
                        PartName = part?.Name ?? "",
                        Description = rule.Description ?? "",
                        CriteriaCount = rule.NumberOfCriteria,
                        CriteriaVerified = true,
                    };
                    ExtractSupportedAngles(part, preference, record.Warnings);
                    ExtractLossCoefficient(part, preference, record.Warnings);
                    for (var criterionIndex = 0; criterionIndex < rule.NumberOfCriteria; criterionIndex++)
                        try
                        {
                            var criterion = rule.GetCriterion(criterionIndex);
                            var criterionRecord = new RoutingCriterionRecord { CriterionType = criterion?.GetType().Name ?? "" };
                            if (criterion is PrimarySizeCriterion size)
                            {
                                criterionRecord.RangeSemantics = criterion.IsEqual(PrimarySizeCriterion.All()) ? "All" :
                                    criterion.IsEqual(PrimarySizeCriterion.None()) ? "None" : "Explicit";
                                criterionRecord.MinimumSizeMillimeters = size.MinimumSize * 304.8;
                                criterionRecord.MaximumSizeMillimeters = size.MaximumSize * 304.8;
                                criterionRecord.SourceUnit = "RevitInternalFeet";
                            }
                            else preference.CriteriaVerified = false;
                            preference.Criteria.Add(criterionRecord);
                        }
                        catch (Exception ex)
                        {
                            preference.CriteriaVerified = false;
                            record.Warnings.Add("Routing criterion " + group + "[" + index + "][" + criterionIndex + "]: " + ex.Message);
                        }
                    record.RoutingPreferences.Add(preference);
                }
            record.RoutingPreferencesVerified = true;
        }
        catch (Exception ex)
        {
            record.RoutingPreferencesVerified = false;
            record.Warnings.Add("Routing Preferences: " + ex.Message);
        }
    }

    private static void ExtractLossCoefficient(Element part, RoutingPreferenceRecord preference, List<string> warnings)
    {
        var method = part?.get_Parameter(BuiltInParameter.RBS_DUCT_FITTING_LOSS_METHOD_PARAM);
        if (method == null || !method.HasValue || method.AsInteger() != (int)DuctLossMethodType.Coefficient) return;
        var coefficient = part.GetParameter(ParameterTypeId.RbsLossCoefficient);
        if (coefficient == null || !coefficient.HasValue || coefficient.StorageType != StorageType.Double)
        {
            warnings.Add(preference.PartName + ": Loss Coefficient не прочитан при DuctLossMethodType.Coefficient.");
            return;
        }
        var value = coefficient.AsDouble();
        if (double.IsNaN(value) || double.IsInfinity(value) || value < 0)
        {
            warnings.Add(preference.PartName + ": Loss Coefficient должен быть конечным неотрицательным числом.");
            return;
        }
        preference.LossCoefficient = value;
        preference.LossCoefficientSource = "ParameterTypeId.RbsLossCoefficient; DuctLossMethodType.Coefficient";
    }

    private static void ExtractSupportedAngles(Element part, RoutingPreferenceRecord preference, List<string> warnings)
    {
        var parameter = part?.LookupParameter("NPlugin Supported Angles");
        if (parameter == null) return;
        if (parameter.StorageType != StorageType.String || !parameter.HasValue)
        {
            warnings.Add(preference.PartName + ": NPlugin Supported Angles должен содержать строку углов через ';'.");
            return;
        }
        var angles = new List<double>();
        foreach (var token in (parameter.AsString() ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!double.TryParse(token.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var angle) ||
                double.IsNaN(angle) || double.IsInfinity(angle) || angle <= 0 || angle > 90)
            {
                warnings.Add(preference.PartName + ": некорректный NPlugin Supported Angles; допустимы числа (0; 90] через ';' с точкой как разделителем.");
                return;
            }
            angles.Add(angle);
        }
        if (angles.Count == 0)
        {
            warnings.Add(preference.PartName + ": NPlugin Supported Angles пуст.");
            return;
        }
        preference.SupportedAnglesDegrees = angles.Distinct().OrderBy(angle => angle).ToList();
        preference.SupportedAnglesSource = "NPlugin Supported Angles on MEPPartId; project-declared fitting constraint";
    }

    private static void ExtractConnectors(Element element, Transform transform, RevitTopologyRecord record)
    {
        try
        {
            var connectors = MepGeometry.GetConnectors(element);
            foreach (var connector in connectors)
            {
                var connected = new List<string>();
                foreach (Connector other in connector.AllRefs)
                    if (other?.Owner != null && other.Owner.Id != element.Id && !string.IsNullOrWhiteSpace(other.Owner.UniqueId))
                        connected.Add(other.Owner.UniqueId);
                record.Connectors.Add(new RevitConnectorRecord
                {
                    Origin = Point(connector.Origin, transform),
                    IsConnected = connector.IsConnected,
                    OwnerUniqueId = element.UniqueId ?? "",
                    ConnectedOwnerUniqueIds = connected.Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToList(),
                });
            }
            record.ConnectorTopologyVerified = connectors.Count > 0;
        }
        catch (Exception ex)
        {
            record.ConnectorTopologyVerified = false;
            record.Warnings.Add("Connectors: " + ex.Message);
        }
    }

    private static bool? ExplicitBoolean(Element element, string name)
    {
        var parameter = element.LookupParameter(name);
        if (parameter == null || !parameter.HasValue) return null;
        if (parameter.StorageType == StorageType.Integer) return parameter.AsInteger() != 0;
        if (parameter.StorageType == StorageType.String && bool.TryParse(parameter.AsString(), out var value)) return value;
        return null;
    }

    private static string HashFile(string path)
    {
        using (var sha = System.Security.Cryptography.SHA256.Create())
        using (var stream = File.OpenRead(path))
            return Convert.ToBase64String(sha.ComputeHash(stream));
    }

    private static ClashPointMillimeters Point(XYZ value, Transform transform)
    {
        var point = (transform ?? Transform.Identity).OfPoint(value);
        return new ClashPointMillimeters { X = point.X * 304.8, Y = point.Y * 304.8, Z = point.Z * 304.8 };
    }

    private sealed class Input
    {
        public Input(string modelId, string modelName, string uniqueId, long elementId, string linkInstanceId)
        {
            ModelId = modelId; ModelName = modelName; UniqueId = uniqueId; ElementId = elementId; LinkInstanceId = linkInstanceId;
        }
        public string ModelId { get; }
        public string ModelName { get; }
        public string UniqueId { get; }
        public long ElementId { get; }
        public string LinkInstanceId { get; }
        public string Key => ModelId + "|" + ModelName + "|" + LinkInstanceId + "|" + UniqueId + "|" + ElementId;
    }
}
