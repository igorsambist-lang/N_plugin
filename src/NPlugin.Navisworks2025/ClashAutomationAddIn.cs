using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using Autodesk.Navisworks.Api.Plugins;
using NPlugin.Core;
using NPlugin.Core.Clash;
using NPlugin.Core.Coordination;

namespace NPlugin.Navisworks2025;

[Plugin("NPlugin.ClashAutomation", "NPLG", DisplayName = "N Plugin · Автоматизация коллизий", ToolTip = "Выполняет версионный JSON-запрос N Plugin.")]
[AddInPlugin(AddInLocation.None)]
public sealed class ClashAutomationAddIn : AddInPlugin
{
    public const string PluginId = "NPlugin.ClashAutomation.NPLG";

    static ClashAutomationAddIn()
    {
        AppDomain.CurrentDomain.AssemblyResolve += ResolveLocalAssembly;
    }

    public override int Execute(params string[] parameters)
    {
        EarlyLog("Execute entered.");
        NavisworksAdapterRequest request = null;
        var response = new NavisworksAdapterResponse
        {
            Runtime = Environment.Version.ToString(),
            NavisworksBuild = typeof(Document).Assembly.GetName().Version.ToString(),
        };

        try
        {
            if (parameters == null || parameters.Length != 1 || !File.Exists(parameters[0]))
                throw new ArgumentException("Ожидается существующий JSON-файл запроса.");

            request = Json.Deserialize<NavisworksAdapterRequest>(File.ReadAllText(parameters[0]));
            Validate(request);
            response.RunId = request.RunId;
            Directory.CreateDirectory(request.OutputDirectory);
            if (request.Operation == "VerifyNwd")
                return ExecuteVerifyNwd(request, response);
            if (request.Operation == "ApplyResponses")
                return ExecuteApplyResponses(request, response);
            if (request.Operation == "AnalyzeNwc")
                return ExecuteAnalyzeNwc(request, response);
            if (request.Operation == "RunPlan")
                return ExecuteRunPlan(request, response);

            var document = Application.ActiveDocument;
            document.Clear();
            if (!document.TryAppendFiles(request.NwcFiles))
                throw new InvalidDataException("Navisworks не смог добавить один или несколько NWC-файлов.");

            var models = document.Models.Cast<Model>().ToList();
            if (models.Count != request.NwcFiles.Count)
                throw new InvalidDataException($"Ожидалось моделей: {request.NwcFiles.Count}; загружено: {models.Count}.");

            var selectionSets = CreateSelectionSets(document, models, request.RunId);
            var clash = document.GetClash();
            foreach (var plannedTest in request.Tests)
            {
                var test = CreateTest(plannedTest, document, models, selectionSets);
                clash.TestsData.TestsAddCopy(test);
                var persisted = (ClashTest)clash.TestsData.ResolveGuid(test.Guid);
                if (persisted == null)
                    throw new InvalidDataException("Тест не найден после добавления в NWF: " + plannedTest.TestId);
                if (!plannedTest.Frozen)
                    clash.TestsData.TestsRunTest(persisted);
            }

            var firstTest = (ClashTest)clash.TestsData.ResolveGuid(StableGuid(request.Tests[0].TestId));
            var firstResult = AllResults(firstTest).FirstOrDefault();
            if (firstResult == null)
                throw new InvalidDataException("Интеграционный Hard-тест не вернул результатов; невозможно проверить статус, комментарий и группу.");

            var firstResultGuid = firstResult.Guid;
            clash.TestsData.TestsEditResultStatus(firstResult, ClashResultStatus.Reviewed);
            var comments = new CommentCollection(firstResult.Comments);
            comments.Add(new Comment("N Plugin integration probe " + request.RunId, CommentStatus.New, "N Plugin"));
            clash.TestsData.TestsEditResultComments(firstResult, comments);
            CreateProbeGroup(document, firstTest, request.RunId);
            document.SaveFile(request.WorkingNwfPath);

            document.Clear();
            if (!document.TryOpenFile(request.WorkingNwfPath))
                throw new IOException("Не удалось повторно открыть NWF: " + request.WorkingNwfPath);

            response.ReopenVerified = VerifyPersistedState(document, request, firstResultGuid, selectionSets, out var reopenDetails);
            if (!response.ReopenVerified)
                throw new InvalidDataException("Проверка после повторного открытия NWF не пройдена: " + reopenDetails);

            if (request.UpdatedModelIndex >= 0)
            {
                var savedStates = CaptureResultStates(document, request);
                document.Clear();
                File.Copy(request.UpdatedModelReplacementPath, request.NwcFiles[request.UpdatedModelIndex], true);
                if (!document.TryOpenFile(request.WorkingNwfPath))
                    throw new IOException("Не удалось открыть NWF после обновления NWC.");

                var updatedClash = document.GetClash();
                foreach (var plannedTest in request.Tests.Where(t => !t.Frozen))
                {
                    var persisted = (ClashTest)updatedClash.TestsData.ResolveGuid(StableGuid(plannedTest.TestId));
                    if (persisted == null)
                        throw new InvalidDataException("После обновления NWC потерян TestId: " + plannedTest.TestId);
                    updatedClash.TestsData.TestsRunTest(persisted);
                }

                RestoreResultStates(document, request, savedStates, response);
                response.UpdateVerified = VerifyPersistedState(document, request, firstResultGuid, selectionSets, out var updateDetails);
                if (!response.UpdateVerified)
                    throw new InvalidDataException("Проверка после обновления NWC не пройдена: " + updateDetails);
                document.SaveFile(request.WorkingNwfPath);
            }

            var publishProperties = new PublishProperties
            {
                Title = "N Plugin integration probe " + request.RunId,
                Author = "N Plugin",
                Publisher = "N Plugin",
                EmbedTextures = true,
                EmbedDatabaseProperties = true,
                AllowResave = false,
            };
            document.PublishFile(request.PublishedNwdPath, publishProperties);
            WriteExchangeXml(document, request);
            response.Warnings.Add("XML создан сериализатором N Plugin; штатный Report этой операцией не вызывался.");

            CollectResults(document, request, response, selectionSets);
            var finalFirstTest = (ClashTest)document.GetClash().TestsData.ResolveGuid(StableGuid(request.Tests[0].TestId));
            var trackedResult = AllResults(finalFirstTest).First(result => result.Guid == firstResultGuid);
            response.Tests[0].FirstResultGuid = trackedResult.Guid.ToString();
            response.Tests[0].FirstResultStatus = trackedResult.Status.ToString();
            response.Tests[0].CommentCount = trackedResult.Comments.Count;
            response.WorkingNwfPath = request.WorkingNwfPath;
            response.PublishedNwdPath = request.PublishedNwdPath;
            response.ExchangeXmlPath = request.ExchangeXmlPath;
            response.Succeeded = true;
            SaveResponse(request, response);
            return 0;
        }
        catch (OperationCanceledException ex)
        {
            EarlyLog(ex.Message);
            response.Succeeded = false;
            response.Canceled = true;
            response.Error = ex.Message;
            if (request != null && !string.IsNullOrWhiteSpace(request.OutputDirectory))
            {
                try { SaveResponse(request, response); } catch { }
            }
            return 3;
        }
        catch (Exception ex)
        {
            EarlyLog(ex.ToString());
            response.Succeeded = false;
            response.Error = ex.ToString();
            if (request != null && !string.IsNullOrWhiteSpace(request.OutputDirectory))
            {
                try { SaveResponse(request, response); }
                catch { }
            }
            Console.Error.WriteLine(ex);
            return 2;
        }
    }

    private static int ExecuteVerifyNwd(NavisworksAdapterRequest request, NavisworksAdapterResponse response)
    {
        var document = Application.ActiveDocument;
        document.Clear();
        if (!document.TryOpenFile(request.PublishedNwdPath)) throw new InvalidDataException("NWD не открывается без исходных NWC.");
        response.PublishedModelCount = document.Models.Count;
        response.PublishedClashTestCount = document.GetClash().TestsData.Tests.OfType<ClashTest>().Count();
        response.PublishedNwdPath = request.PublishedNwdPath;
        response.Succeeded = response.PublishedModelCount > 0;
        SaveResponse(request, response);
        return response.Succeeded ? 0 : 3;
    }

    private static int ExecuteApplyResponses(NavisworksAdapterRequest request, NavisworksAdapterResponse response)
    {
        var document = Application.ActiveDocument;
        document.Clear();
        if (!document.TryOpenFile(request.WorkingNwfPath)) throw new IOException("Актуальный рабочий NWF недоступен.");
        var tests = document.GetClash().TestsData;
        foreach (var update in request.Responses)
        {
            var test = tests.ResolveGuid(StableGuid(update.TestId)) as ClashTest;
            var result = test == null ? null : AllResults(test).FirstOrDefault(item => item.Guid.ToString() == update.ResultGuid);
            if (result == null)
            {
                response.ResponseUpdates.Add(new NavisworksResponseUpdateResult { ResponseId = update.ResponseId, State = "Unmatched", Message = "Результат отсутствует; фиктивная коллизия не создана." });
                continue;
            }
            if (!Enum.TryParse<ClashResultStatus>(update.Status, true, out var status))
            {
                response.ResponseUpdates.Add(new NavisworksResponseUpdateResult { ResponseId = update.ResponseId, State = "Invalid", Message = "Неподдерживаемый нативный статус." });
                continue;
            }
            var responseComment = "NPlugin.ResponseId=" + update.ResponseId + "\n" + (update.Comment ?? "");
            if (result.Comments.Cast<Comment>().Any(comment => comment.Body == responseComment))
            {
                response.ResponseUpdates.Add(new NavisworksResponseUpdateResult { ResponseId = update.ResponseId, State = "Synchronized", Message = "Ответ уже применён." });
                continue;
            }
            tests.TestsEditResultStatus(result, status);
            var comments = new CommentCollection(result.Comments);
            comments.Add(new Comment(responseComment, CommentStatus.New, update.Author ?? ""));
            tests.TestsEditResultComments(result, comments);
            response.ResponseUpdates.Add(new NavisworksResponseUpdateResult { ResponseId = update.ResponseId, State = "Written" });
        }

        var temporaryNwf = request.WorkingNwfPath + "." + request.RunId + ".tmp.nwf";
        document.SaveFile(temporaryNwf);
        CommitFile(temporaryNwf, request.WorkingNwfPath);
        if (!string.IsNullOrWhiteSpace(request.PublishedNwdPath))
        {
            var temporaryNwd = request.PublishedNwdPath + "." + request.RunId + ".tmp.nwd";
            document.PublishFile(temporaryNwd, new PublishProperties { Title = "N Plugin responses " + request.RunId, Author = "N Plugin", EmbedDatabaseProperties = true, EmbedTextures = true });
            CommitFile(temporaryNwd, request.PublishedNwdPath);
        }
        if (!string.IsNullOrWhiteSpace(request.ExchangeXmlPath)) WriteExchangeXml(document, request);
        document.Clear();
        if (!document.TryOpenFile(request.WorkingNwfPath)) throw new IOException("NWF после согласования не открывается.");
        tests = document.GetClash().TestsData;
        foreach (var updateResult in response.ResponseUpdates.Where(item => item.State == "Written"))
        {
            var update = request.Responses.First(item => item.ResponseId == updateResult.ResponseId);
            var test = tests.ResolveGuid(StableGuid(update.TestId)) as ClashTest;
            var result = test == null ? null : AllResults(test).FirstOrDefault(item => item.Guid.ToString() == update.ResultGuid);
            if (result == null || result.Status.ToString() != update.Status || !result.Comments.Cast<Comment>().Any(comment =>
                    comment.Body == "NPlugin.ResponseId=" + update.ResponseId + "\n" + (update.Comment ?? "")))
            {
                updateResult.State = "NotSynchronized";
                updateResult.Message = "Контрольное чтение не подтвердило запись.";
            }
            else updateResult.State = "Synchronized";
        }
        response.WorkingNwfPath = request.WorkingNwfPath;
        response.PublishedNwdPath = request.PublishedNwdPath;
        response.ExchangeXmlPath = request.ExchangeXmlPath;
        response.ReopenVerified = true;
        response.Succeeded = true;
        SaveResponse(request, response);
        return 0;
    }

    private static int ExecuteAnalyzeNwc(NavisworksAdapterRequest request, NavisworksAdapterResponse response)
    {
        var document = Application.ActiveDocument;
        CheckCancellation(request);
        document.Clear();
        if (!document.TryAppendFiles(request.NwcFiles)) throw new InvalidDataException("Не удалось открыть NWC для анализа.");
        var models = document.Models.Cast<Model>().ToList();
        var analyses = new List<NwcModelAnalysis>();
        for (var index = 0; index < models.Count; index++)
        {
            CheckCancellation(request);
            var modelId = request.ModelIds != null && index < request.ModelIds.Count ? request.ModelIds[index] : "";
            var representationId = request.ModelRepresentationIds != null && index < request.ModelRepresentationIds.Count
                ? request.ModelRepresentationIds[index] : modelId;
            analyses.Add(AnalyzeModel(document, models[index], index, request.NwcFiles[index], modelId, representationId,
                () => CheckCancellation(request)));
        }
        if (string.IsNullOrWhiteSpace(request.AnalysisJsonPath)) request.AnalysisJsonPath = Path.Combine(request.OutputDirectory, "nwc-analysis.json");
        File.WriteAllText(request.AnalysisJsonPath, Json.Serialize(analyses));
        response.AnalysisJsonPath = request.AnalysisJsonPath;
        response.Succeeded = true;
        SaveResponse(request, response);
        return 0;
    }

    private static NwcModelAnalysis AnalyzeModel(Document document, Model model, int modelIndex, string sourcePath, string modelId,
        string representationId, Action checkCancellation)
    {
        var analysis = new NwcModelAnalysis
        {
            ModelId = string.IsNullOrWhiteSpace(modelId) ? NPlugin.Core.Exporting.ModelIdentity.HashPath(sourcePath) : modelId,
            RepresentationId = representationId,
            SourceSha256 = HashFile(sourcePath),
        };
        if (string.IsNullOrWhiteSpace(analysis.RepresentationId)) analysis.RepresentationId = analysis.ModelId;
        var logicalItems = model.RootItem.DescendantsAndSelf.Cast<ModelItem>().Where(IsLeafObject)
            .Select(item => item.FindFirstObjectAncestor() ?? item)
            .GroupBy(item => string.Join(".", document.Models.CreateIndexPath(item)))
            .Select(group => group.First());
        foreach (var item in logicalItems)
        {
            if (analysis.Elements.Count % 50 == 0) checkCancellation();
            var properties = item.PropertyCategories.Cast<PropertyCategory>().SelectMany(category => category.Properties.Cast<DataProperty>()
                .Select(property => new { Category = category, Property = property })).ToList();
            var path = document.Models.CreateIndexPath(item);
            var element = new NwcElementRecord
            {
                ModelId = analysis.ModelId,
                StableElementKey = analysis.ModelId + ":" + modelIndex + ":" + string.Join(".", path),
                ExamplePath = item.AncestorsAndSelf.Cast<ModelItem>().Reverse().Select(ancestor => ancestor.DisplayName).ToList(),
            };
            foreach (var pair in properties)
            {
                var value = PropertyValue(pair.Property.Value);
                var categoryName = pair.Category.CombinedName?.Name ?? pair.Category.Name ?? "";
                var propertyName = pair.Property.CombinedName?.Name ?? pair.Property.Name ?? "";
                var guidMatch = Regex.Match(categoryName + " " + propertyName,
                    "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
                element.Properties.Add(new NwcPropertyValue
                {
                    CategoryStableId = categoryName,
                    CategoryDisplayName = pair.Category.DisplayName,
                    PropertyStableId = propertyName,
                    PropertyDisplayName = pair.Property.DisplayName,
                    ParameterGuid = guidMatch.Success ? guidMatch.Value : "",
                    Value = value,
                    ValueKind = pair.Property.Value?.DataType.ToString() ?? "None",
                    IsTypeProperty = (pair.Category.DisplayName ?? "").IndexOf("type", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                     (pair.Category.DisplayName ?? "").IndexOf("тип", StringComparison.OrdinalIgnoreCase) >= 0,
                });
                if (IsProperty(pair.Property, "Element ID", "ID элемента") && long.TryParse(value, out var elementId)) element.ElementId = elementId;
                if (IsProperty(pair.Property, "Unique ID", "UniqueId", "Уникальный идентификатор")) element.RevitUniqueId = value;
                if (IsProperty(pair.Property, "Category", "Категория"))
                {
                    element.CategoryStableId = categoryName + "|" + propertyName + "|" + value;
                    element.CategoryDisplayName = value;
                }
            }
            if (element.CategoryStableId.Length == 0)
            {
                element.CategoryStableId = item.ClassName;
                element.CategoryDisplayName = item.ClassDisplayName;
            }
            analysis.Elements.Add(element);
        }
        return analysis;
    }

    private static string PropertyValue(VariantData data)
    {
        if (data == null || data.IsNone) return "";
        if (data.IsDisplayString) return data.ToDisplayString();
        if (data.IsIdentifierString) return data.ToIdentifierString();
        if (data.IsBoolean) return data.ToBoolean() ? "true" : "false";
        if (data.IsInt32) return data.ToInt32().ToString(CultureInfo.InvariantCulture);
        if (data.IsDoubleLength) return data.ToDoubleLength().ToString("R", CultureInfo.InvariantCulture);
        if (data.IsDoubleArea) return data.ToDoubleArea().ToString("R", CultureInfo.InvariantCulture);
        if (data.IsDoubleVolume) return data.ToDoubleVolume().ToString("R", CultureInfo.InvariantCulture);
        if (data.IsDoubleAngle) return data.ToDoubleAngle().ToString("R", CultureInfo.InvariantCulture);
        if (data.IsAnyDouble) return data.ToAnyDouble().ToString("R", CultureInfo.InvariantCulture);
        if (data.IsDateTime) return data.ToDateTime().ToString("O");
        if (data.IsNamedConstant) return data.ToNamedConstant().DisplayName;
        if (data.IsPoint2D) return data.ToPoint2D().ToString();
        if (data.IsPoint3D) return data.ToPoint3D().ToString();
        return data.ToString();
    }

    private static bool IsLeafObject(ModelItem item)
    {
        return item.HasGeometry && !item.Children.Cast<ModelItem>().Any(child => child.HasGeometry);
    }

    private static bool IsProperty(DataProperty property, params string[] names)
    {
        var display = property.DisplayName;
        var name = property.Name;
        return names.Any(candidate => string.Equals(display, candidate, StringComparison.OrdinalIgnoreCase) || string.Equals(name, candidate, StringComparison.OrdinalIgnoreCase));
    }

    private static string HashFile(string path)
    {
        using (var sha = SHA256.Create())
        using (var stream = File.OpenRead(path)) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
    }

    private static int ExecuteRunPlan(NavisworksAdapterRequest request, NavisworksAdapterResponse response)
    {
        var document = Application.ActiveDocument;
        CheckCancellation(request);
        if (request.ContinueExistingNwf && File.Exists(request.WorkingNwfPath))
        {
            document.Clear();
            if (!document.TryOpenFile(request.WorkingNwfPath))
                throw new InvalidDataException("Не удалось открыть рабочий NWF: " + request.WorkingNwfPath);
        }
        else
        {
            document.Clear();
            if (!document.TryAppendFiles(request.NwcFiles))
                throw new InvalidDataException("Navisworks не смог добавить NWC-комплект.");
        }

        CheckCancellation(request);
        var models = document.Models.Cast<Model>().ToList();
        if (models.Count != request.NwcFiles.Count)
            throw new InvalidDataException($"Состав NWF не совпадает с заданием: ожидалось {request.NwcFiles.Count}, загружено {models.Count}.");
        var selectionSets = CreateSelectionSets(document, models, request.RunId);
        var tests = document.GetClash().TestsData;
        var savedStates = request.ContinueExistingNwf ? CaptureResultStates(document, request) : new Dictionary<string, TestResultState>(StringComparer.Ordinal);
        foreach (var planned in request.Tests)
        {
            CheckCancellation(request);
            var test = CreateTest(planned, document, models, selectionSets);
            if (!planned.Frozen) ApplyExclusions(document, request, planned, test, response);
            var persisted = (ClashTest)tests.ResolveGuid(test.Guid);
            if (persisted == null)
            {
                tests.TestsAddCopy(test);
                persisted = (ClashTest)tests.ResolveGuid(test.Guid);
            }
            else
            {
                tests.TestsEditTestFromCopy(persisted, test);
                persisted = (ClashTest)tests.ResolveGuid(test.Guid);
            }
            if (!planned.Frozen) tests.TestsRunTest(persisted);
            CheckCancellation(request);
        }
        CheckCancellation(request);
        if (request.ContinueExistingNwf) RestoreResultStates(document, request, savedStates, response);
        if (request.Grouping != null) ApplyGrouping(document, request, response);

        var temporaryNwf = request.WorkingNwfPath + "." + request.RunId + ".tmp.nwf";
        CheckCancellation(request);
        document.SaveFile(temporaryNwf);
        var temporaryNwd = request.PublishedNwdPath + "." + request.RunId + ".tmp.nwd";
        if (!string.IsNullOrWhiteSpace(request.PublishedNwdPath))
        {
            document.PublishFile(temporaryNwd, new PublishProperties
            {
                Title = "N Plugin " + request.RunId,
                Author = "N Plugin",
                Publisher = "N Plugin",
                EmbedTextures = true,
                EmbedDatabaseProperties = true,
                AllowResave = false,
            });
        }
        WriteExchangeXml(document, request);
        response.Warnings.Add("XML создан сериализатором N Plugin; штатный Report этой операцией не вызывался.");

        CommitFile(temporaryNwf, request.WorkingNwfPath);
        if (!string.IsNullOrWhiteSpace(request.PublishedNwdPath)) CommitFile(temporaryNwd, request.PublishedNwdPath);
        document.Clear();
        if (!document.TryOpenFile(request.WorkingNwfPath))
            throw new IOException("Сохранённый NWF не открывается для контрольного чтения.");
        CollectResults(document, request, response, selectionSets);
        response.WorkingNwfPath = request.WorkingNwfPath;
        response.PublishedNwdPath = request.PublishedNwdPath;
        response.ExchangeXmlPath = request.ExchangeXmlPath;
        response.ReopenVerified = true;
        response.Succeeded = true;
        SaveResponse(request, response);
        return 0;
    }

    private static void ApplyExclusions(Document document, NavisworksAdapterRequest request, NavisworksAdapterTest planned,
        ClashTest test, NavisworksAdapterResponse response)
    {
        var rules = planned.Exclusions.Where(rule => rule.IsEnabled).ToList();
        if (rules.Count == 0 || rules.Any(rule => rule.IsCriticalPair)) return;
        foreach (var rule in rules)
        {
            if (string.Equals(rule.Scope, "Section", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(rule.SectionCode) ||
                string.Equals(rule.Scope, "Model", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(rule.ModelId) ||
                string.Equals(rule.Scope, "Test", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(rule.TestId) ||
                string.Equals(rule.Scope, "Side", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(rule.Side))
                throw new InvalidDataException("Для области исключения не указан идентификатор: " + rule.Scope);
            if (!string.IsNullOrEmpty(rule.Side) && !new[] { "A", "B", "Both", "SelectionA", "SelectionB" }
                    .Contains(rule.Side, StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("Неизвестная сторона исключения: " + rule.Side);
        }
        FilterSelection(document, request, test.SelectionA.Selection, rules, "A", planned.DisplayName, response);
        FilterSelection(document, request, test.SelectionB.Selection, rules, "B", planned.DisplayName, response);
    }

    private static void FilterSelection(Document document, NavisworksAdapterRequest request, Selection selection,
        List<ExclusionRule> rules, string side, string testName, NavisworksAdapterResponse response)
    {
        var applicable = rules.Where(rule => string.IsNullOrEmpty(rule.Side) ||
            string.Equals(rule.Side, "Both", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(rule.Side, side, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(rule.Side, "Selection" + side, StringComparison.OrdinalIgnoreCase)).ToList();
        if (applicable.Count == 0) return;

        var leaves = selection.GetSelectedItems(document).Cast<ModelItem>()
            .SelectMany(item => item.DescendantsAndSelf.Cast<ModelItem>()).Where(IsLeafObject)
            .GroupBy(item => string.Join(".", document.Models.CreateIndexPath(item))).Select(group => group.First()).ToList();
        var retained = new ModelItemCollection();
        var matched = new Dictionary<string, bool>(StringComparer.Ordinal);
        var matchCounts = new int[applicable.Count];
        foreach (var leaf in leaves)
        {
            var owner = leaf.FindFirstObjectAncestor() ?? leaf;
            var index = document.Models.CreateIndexPath(leaf).First();
            var modelId = index < request.ModelIds.Count ? request.ModelIds[index] : "";
            var key = string.Join(".", document.Models.CreateIndexPath(owner));
            if (!matched.TryGetValue(key, out var exclude))
            {
                var element = new NwcElementRecord { ModelId = modelId };
                foreach (var category in owner.PropertyCategories.Cast<PropertyCategory>())
                    foreach (var property in category.Properties.Cast<DataProperty>())
                    {
                        var categoryId = category.CombinedName?.Name ?? category.Name ?? "";
                        var propertyId = property.CombinedName?.Name ?? property.Name ?? "";
                        var id = categoryId + "|" + propertyId;
                        var guid = Regex.Match(id, "[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}").Value;
                        var value = PropertyValue(property.Value);
                        if (property.Value?.IsDoubleLength == true) value += " m";
                        element.Properties.Add(new NwcPropertyValue
                        {
                            CategoryStableId = categoryId,
                            PropertyStableId = propertyId,
                            ParameterGuid = guid,
                            Value = value,
                        });
                        foreach (var mapping in request.ParameterPropertyMap.Where(pair => pair.Value == id))
                            element.Properties.Add(new NwcPropertyValue { ParameterGuid = mapping.Key, Value = value });
                    }
                var section = index < request.ModelSections.Count ? request.ModelSections[index] : "";
                for (var ruleIndex = 0; ruleIndex < applicable.Count; ruleIndex++)
                {
                    var rule = applicable[ruleIndex];
                    if ((!string.IsNullOrEmpty(rule.ModelId) && rule.ModelId != modelId) ||
                        (!string.IsNullOrEmpty(rule.SectionCode) && !string.Equals(rule.SectionCode, section, StringComparison.OrdinalIgnoreCase)) ||
                        !ExclusionEvaluator.Matches(element, rule.Root)) continue;
                    exclude = true;
                    matchCounts[ruleIndex]++;
                }
                matched.Add(key, exclude);
            }
            if (!exclude) retained.Add(leaf);
        }
        if (retained.Count == 0)
            throw new InvalidDataException("После исключений сторона " + side + " пуста: " + testName);
        for (var ruleIndex = 0; ruleIndex < applicable.Count; ruleIndex++)
            response.Warnings.Add(testName + ": сторона " + side + ", правило " +
                (string.IsNullOrWhiteSpace(applicable[ruleIndex].Name) ? applicable[ruleIndex].RuleId : applicable[ruleIndex].Name) +
                ", совпадений: " + matchCounts[ruleIndex] + ".");
        if (retained.Count == leaves.Count) return;
        selection.CopyFrom(retained);
        response.Warnings.Add(testName + ": сторона " + side + ", исключено элементов: " + matched.Values.Count(value => value) + ".");
    }

    private static void ApplyGrouping(Document document, NavisworksAdapterRequest request, NavisworksAdapterResponse response)
    {
        var options = request.Grouping;
        if (options.AppendExistingGroups && !options.PreserveExistingGroups)
            throw new InvalidDataException("Пополнение групп требует сохранения существующих групп.");
        var tests = document.GetClash().TestsData;
        var selected = options.TestIds ?? new List<string>();
        foreach (var planned in request.Tests.Where(test => !test.Frozen && (selected.Count == 0 || selected.Contains(test.TestId))))
        {
            var test = (ClashTest)tests.ResolveGuid(StableGuid(planned.TestId));
            var savedGroups = (request.ExistingGroups ?? new List<ClashGroupRecord>())
                .Where(group => group.TestId == planned.TestId).GroupBy(group => group.GroupId)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
            var groups = test.Children.OfType<ClashResultGroup>().Select(group =>
            {
                savedGroups.TryGetValue(group.Guid.ToString(), out var saved);
                return new GroupState
                {
                    Guid = group.Guid,
                    DisplayName = group.DisplayName,
                    ResultGuids = AllResults(group.Children).Select(item => item.Guid).ToList(),
                    GroupKey = saved?.GroupKey ?? "",
                    IsManualLocked = saved?.IsManualLocked ?? true,
                };
            }).ToList();
            var byResult = AllResults(test).ToDictionary(item => item.Guid.ToString());
            var records = byResult.Values.Select(result =>
            {
                var item = options.PrioritySide == GroupingPrioritySide.SelectionA ? result.Item1 : result.Item2;
                var values = options.Criteria.ToDictionary(criterion => criterion.CriterionId,
                    criterion => GroupingValue(document, request, item, result, criterion), StringComparer.OrdinalIgnoreCase);
                return new ClashResultRecord
                {
                    TestId = planned.TestId,
                    ResultId = result.Guid.ToString(),
                    Status = NativeClashStatusInfo.Parse(result.Status.ToString()),
                    Point = new ClashPointMeters { X = result.Center.X, Y = result.Center.Y, Z = result.Center.Z },
                    GroupingValuesA = options.PrioritySide == GroupingPrioritySide.SelectionA ? values : new Dictionary<string, string>(),
                    GroupingValuesB = options.PrioritySide == GroupingPrioritySide.SelectionB ? values : new Dictionary<string, string>(),
                };
            }).ToList();
            var planOptions = Json.Deserialize<ClashGroupingOptions>(Json.Serialize(options));
            planOptions.TestIds = new List<string> { planned.TestId };
            if (planOptions.IncludeRunDateInName && string.IsNullOrWhiteSpace(planOptions.RunDateText))
                planOptions.RunDateText = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var existingRecords = groups.Select(group => new ClashGroupRecord
            {
                GroupId = group.Guid.ToString(),
                GroupKey = group.GroupKey,
                DisplayName = group.DisplayName,
                TestId = planned.TestId,
                IsManualLocked = group.IsManualLocked,
                ResultIds = group.ResultGuids.Select(guid => guid.ToString()).ToList(),
            }).ToList();
            var preview = ClashGroupPlanner.Preview(records, existingRecords, planOptions);
            if (preview.DecisionCount > 0)
                throw new InvalidDataException("Группировка требует решения координатора: найдены дубли составных ключей.");
            if (!options.PreserveExistingGroups)
                groups.RemoveAll(group => preview.DeletedGroupIds.Contains(group.Guid.ToString()));
            var used = options.PreserveExistingGroups
                ? new HashSet<Guid>(groups.SelectMany(group => group.ResultGuids))
                : new HashSet<Guid>(groups.Where(group => group.IsManualLocked).SelectMany(group => group.ResultGuids));
            var replaced = new HashSet<Guid>();
            foreach (var assignment in preview.Groups.Where(group => group.Action != GroupAction.Ungrouped && group.Action != GroupAction.Unchanged))
            {
                var members = records.Where(record => assignment.ResultIds.Contains(record.ResultId)).ToList();
                var nearby = options.ProximityRadiusMeters > 0 || options.Criteria.Any(criterion => criterion.Kind == GroupingCriterionKind.Distance);
                if (nearby && (options.ProximityRadiusMeters <= 0 || options.MaximumGroupDiameterMeters <= 0))
                    throw new InvalidDataException("Укажите положительный радиус и максимальный диаметр группировки.");
                var clusters = nearby ? ProximityGroupPlanner.Build(members, options.ProximityRadiusMeters, options.MaximumGroupDiameterMeters)
                    : new List<List<ClashResultRecord>> { members };
                foreach (var cluster in clusters)
                {
                    var key = assignment.CompositeKey + (nearby ? "|near:" + cluster[0].ResultId : "");
                    GroupState group = null;
                    if (Guid.TryParse(assignment.TargetGroupId, out var targetId))
                        group = groups.FirstOrDefault(item => item.Guid == targetId);
                    var id = group?.Guid ?? StableGuid("group:" + key);
                    if (group == null) group = groups.FirstOrDefault(item => item.Guid == id);
                    var additions = cluster.Select(record => byResult[record.ResultId].Guid).Where(guid => !used.Contains(guid)).ToList();
                    if (additions.Count == 0 && assignment.Action != GroupAction.Replace) continue;
                    if (group != null && options.PreserveExistingGroups && !options.AppendExistingGroups && additions.Count > 0)
                    {
                        id = StableGuid("group:" + key + "|batch:" + additions.OrderBy(guid => guid).First());
                        group = groups.FirstOrDefault(item => item.Guid == id);
                    }
                    if (group == null)
                    {
                        group = new GroupState { Guid = id, DisplayName = assignment.DisplayName, GroupKey = assignment.CompositeKey };
                        groups.Add(group);
                    }
                    if (assignment.Action == GroupAction.Replace && replaced.Add(group.Guid)) group.ResultGuids.Clear();
                    group.DisplayName = assignment.DisplayName;
                    group.GroupKey = assignment.CompositeKey;
                    group.IsManualLocked = false;
                    group.ResultGuids.AddRange(additions);
                    used.UnionWith(additions);
                }
            }
            RestoreGroups(tests, test, groups);
            response.Groups.RemoveAll(group => group.TestId == planned.TestId);
            response.Groups.AddRange(groups.Select(group => new ClashGroupRecord
            {
                GroupId = group.Guid.ToString(),
                GroupKey = group.GroupKey,
                DisplayName = group.DisplayName,
                TestId = planned.TestId,
                IsManualLocked = group.IsManualLocked,
                ResultIds = group.ResultGuids.Select(guid => guid.ToString()).ToList(),
            }));
        }
    }

    private static Dictionary<string, string> CollectGroupingValues(Document document, NavisworksAdapterRequest request,
        ClashResult result, ModelItem item, IList<GroupingCriterion> selectedCriteria)
    {
        var values = selectedCriteria.ToDictionary(criterion => criterion.CriterionId,
            criterion => GroupingValue(document, request, item, result, criterion), StringComparer.OrdinalIgnoreCase);
        var builtIn = new List<GroupingCriterion>
        {
            new GroupingCriterion { Kind = GroupingCriterionKind.Category },
            new GroupingCriterion { Kind = GroupingCriterionKind.Model },
            new GroupingCriterion { Kind = GroupingCriterionKind.Section },
            new GroupingCriterion { Kind = GroupingCriterionKind.Level },
            new GroupingCriterion { Kind = GroupingCriterionKind.GridIntersection },
            new GroupingCriterion { Kind = GroupingCriterionKind.Zone },
            new GroupingCriterion { Kind = GroupingCriterionKind.System },
            new GroupingCriterion { Kind = GroupingCriterionKind.Responsible },
            new GroupingCriterion { Kind = GroupingCriterionKind.CommonElement },
        };
        for (var level = 1; level <= 8; level++)
            builtIn.Add(new GroupingCriterion { Kind = GroupingCriterionKind.Layer, LayerLevel = level });
        foreach (var criterion in builtIn)
        {
            var key = ClashGroupingValueKey.Canonical(criterion);
            values[key] = GroupingValue(document, request, item, result, criterion);
        }
        return values;
    }

    private static string GroupingValue(Document document, NavisworksAdapterRequest request, ModelItem item, ClashResult result,
        GroupingCriterion criterion)
    {
        if (criterion.Kind == GroupingCriterionKind.Responsible) return result.AssignedTo;
        if (item == null) return "";
        var owner = item.FindFirstObjectAncestor() ?? item;
        var index = document.Models.CreateIndexPath(owner).First();
        if (criterion.Kind == GroupingCriterionKind.Model)
            return index < request.ModelIds.Count ? request.ModelIds[index] : owner.Model?.FileName;
        if (criterion.Kind == GroupingCriterionKind.Section)
            return index < request.ModelSections.Count ? request.ModelSections[index] : "";
        if (criterion.Kind == GroupingCriterionKind.CommonElement)
            return string.Join(".", document.Models.CreateIndexPath(owner));
        if (criterion.Kind == GroupingCriterionKind.Layer)
        {
            var layers = owner.AncestorsAndSelf.Cast<ModelItem>().Reverse().Where(ancestor => ancestor.IsLayer).ToList();
            return layers.ElementAtOrDefault(Math.Max(0, criterion.LayerLevel - 1))?.DisplayName ?? "";
        }
        if (!string.IsNullOrWhiteSpace(criterion.StablePropertyId))
        {
            var ids = criterion.StablePropertyId.Split('|');
            if (ids.Length != 2) throw new InvalidDataException("Свойство группировки должно иметь формат category|property.");
            var category = owner.PropertyCategories.Cast<PropertyCategory>().FirstOrDefault(entry => (entry.CombinedName?.Name ?? entry.Name) == ids[0]);
            var property = category?.Properties.Cast<DataProperty>().FirstOrDefault(entry => (entry.CombinedName?.Name ?? entry.Name) == ids[1]);
            var value = PropertyValue(property?.Value);
            return criterion.Kind == GroupingCriterionKind.CategoryAndProperties ? FindPropertyValue(owner, "Category", "Категория") + " / " + value : value;
        }
        switch (criterion.Kind)
        {
            case GroupingCriterionKind.Level: return FindPropertyValue(owner, "Level", "Reference Level", "Уровень");
            case GroupingCriterionKind.GridIntersection: return FindPropertyValue(owner, "Grid Intersection", "Пересечение осей");
            case GroupingCriterionKind.Zone: return FindPropertyValue(owner, "Zone", "Зона");
            case GroupingCriterionKind.System: return FindPropertyValue(owner, "System Name", "System", "Имя системы", "Система");
            case GroupingCriterionKind.Category:
            case GroupingCriterionKind.CategoryAndProperties: return FindPropertyValue(owner, "Category", "Категория");
            default: return "";
        }
    }

    private static void CommitFile(string temporary, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination));
        if (File.Exists(destination)) File.Replace(temporary, destination, destination + ".bak", true);
        else File.Move(temporary, destination);
    }

    private static void CheckCancellation(NavisworksAdapterRequest request)
    {
        if (File.Exists(Path.Combine(request.OutputDirectory, "cancel.request")))
            throw new OperationCanceledException("Операция остановлена пользователем на безопасной границе.");
    }

    private static void Validate(NavisworksAdapterRequest request)
    {
        if (request == null || request.SchemaVersion != 1)
            throw new InvalidDataException("Поддерживается только schemaVersion = 1.");
        if (string.IsNullOrWhiteSpace(request.RunId))
            throw new InvalidDataException("RunId обязателен.");
        if (request.Operation == "VerifyNwd")
        {
            if (!File.Exists(request.PublishedNwdPath)) throw new FileNotFoundException("NWD не найден.", request.PublishedNwdPath);
            return;
        }
        if (request.Operation == "ApplyResponses")
        {
            if (!File.Exists(request.WorkingNwfPath)) throw new FileNotFoundException("Рабочий NWF не найден.", request.WorkingNwfPath);
            if (request.Responses == null || request.Responses.Count == 0) throw new InvalidDataException("Нет ответов для согласования.");
            return;
        }
        var isAnalysis = request.Operation == "AnalyzeNwc";
        if (request.NwcFiles == null || request.NwcFiles.Count == 0)
            throw new InvalidDataException("Не задан NWC-комплект.");
        if (!isAnalysis && (request.Tests == null || request.Tests.Count == 0))
            throw new InvalidDataException("Не заданы проверки.");
        if (request.Tests == null) request.Tests = new List<NavisworksAdapterTest>();
        if (request.NwcFiles.Any(path => !File.Exists(path) || !string.Equals(Path.GetExtension(path), ".nwc", StringComparison.OrdinalIgnoreCase)))
            throw new FileNotFoundException("Один или несколько NWC-файлов недоступны.");
        if (request.UpdatedModelIndex >= request.NwcFiles.Count)
            throw new ArgumentOutOfRangeException(nameof(request.UpdatedModelIndex));
        if (request.UpdatedModelIndex >= 0 && !File.Exists(request.UpdatedModelReplacementPath))
            throw new FileNotFoundException("Файл обновления NWC не найден.", request.UpdatedModelReplacementPath);
        if (request.Tests.Any(t => t.SelectionAModelIndex < 0 || t.SelectionAModelIndex >= request.NwcFiles.Count ||
                                   t.SelectionBModelIndex < 0 || t.SelectionBModelIndex >= request.NwcFiles.Count))
            throw new InvalidDataException("Индекс стороны проверки выходит за состав сборки.");
        if (request.Tests.Select(t => t.TestId).Distinct(StringComparer.Ordinal).Count() != request.Tests.Count)
            throw new InvalidDataException("TestId должен быть уникальным.");
    }

    private static Dictionary<int, Guid> CreateSelectionSets(Document document, IList<Model> models, string runId)
    {
        var folder = new FolderItem
        {
            DisplayName = "N Plugin",
            Guid = StableGuid("selection-folder"),
        };
        var persistedFolder = (FolderItem)document.SelectionSets.ResolveGuid(folder.Guid);
        if (persistedFolder == null)
        {
            document.SelectionSets.AddCopy(folder);
            persistedFolder = (FolderItem)document.SelectionSets.ResolveGuid(folder.Guid);
        }
        var result = new Dictionary<int, Guid>();
        for (var i = 0; i < models.Count; i++)
        {
            var items = new ModelItemCollection { models[i].RootItem };
            var selectionSet = new SelectionSet(items)
            {
                DisplayName = "NPlugin_Model_" + i.ToString(CultureInfo.InvariantCulture),
                Guid = StableGuid("selection-model:" + i.ToString(CultureInfo.InvariantCulture)),
            };
            if (document.SelectionSets.ResolveGuid(selectionSet.Guid) == null)
                document.SelectionSets.AddCopy(persistedFolder, selectionSet);
            result[i] = selectionSet.Guid;
        }
        return result;
    }

    private static ClashTest CreateTest(NavisworksAdapterTest planned, Document document, IList<Model> models,
        IDictionary<int, Guid> selectionSets)
    {
        var test = new ClashTest
        {
            DisplayName = planned.DisplayName,
            CustomTestName = planned.DisplayName,
            Guid = StableGuid(planned.TestId),
            TestType = ParseTestType(planned.Type),
            Tolerance = planned.ToleranceMeters,
            Status = ClashTestStatus.New,
            MergeComposites = false,
        };
        test.SelectionA.SelfIntersect = planned.SelfIntersect;
        test.SelectionB.SelfIntersect = false;
        SetSelection(document, test.SelectionA.Selection, ModelIndices(planned.SelectionAModelIndices, planned.SelectionAModelIndex), models, selectionSets,
            planned.SelectionAStableCategoryId, planned.SelectionAParameterPropertyId, planned.SelectionAParameterValue);
        SetSelection(document, test.SelectionB.Selection, ModelIndices(planned.SelectionBModelIndices, planned.SelectionBModelIndex), models, selectionSets,
            planned.SelectionBStableCategoryId, planned.SelectionBParameterPropertyId, planned.SelectionBParameterValue);
        if (!test.SelectionA.SelfIntersect && planned.SelectionAModelIndex == planned.SelectionBModelIndex)
            test.SelectionB.SelfIntersect = false;
        return test;
    }

    private static List<int> ModelIndices(IList<int> indices, int fallback)
    {
        return indices != null && indices.Count > 0 ? indices.Distinct().ToList() : new List<int> { fallback };
    }

    private static void SetSelection(Document document, Selection selection, IList<int> modelIndices, IList<Model> models,
        IDictionary<int, Guid> selectionSets, string stableCategoryId, string parameterPropertyId, string parameterValue)
    {
        if (!string.IsNullOrWhiteSpace(stableCategoryId) || !string.IsNullOrWhiteSpace(parameterPropertyId))
        {
            var propertyId = string.IsNullOrWhiteSpace(parameterPropertyId) ? stableCategoryId : parameterPropertyId;
            var parts = propertyId.Split('|');
            if (parts.Length < 2) throw new InvalidDataException("Некорректный стабильный идентификатор свойства: " + propertyId);
            var value = string.IsNullOrWhiteSpace(parameterPropertyId) ? parts.Length > 2 ? parts[2] : "" : parameterValue;
            var found = new ModelItemCollection();
            foreach (var modelIndex in modelIndices)
            {
                var search = new Search { Locations = SearchLocations.DescendantsAndSelf, PruneBelowMatch = false };
                search.Selection.CopyFrom(new ModelItemCollection { models[modelIndex].RootItem });
                search.SearchConditions.Add(SearchCondition.HasPropertyByName(parts[0], parts[1]).EqualValue(VariantData.FromDisplayString(value ?? "")));
                found.AddRange(search.FindAll(document, false));
            }
            if (found.Count == 0) throw new InvalidDataException("Поисковая сторона пуста: " + propertyId + " = " + value);
            selection.CopyFrom(found);
            return;
        }
        var sources = new SelectionSourceCollection();
        foreach (var modelIndex in modelIndices)
        {
            if (!models[modelIndex].RootItem.DescendantsAndSelf.Cast<ModelItem>().Any(IsLeafObject))
                throw new InvalidDataException("Модель не содержит геометрии для проверки: " + models[modelIndex].FileName);
            var selectionSetGuid = selectionSets[modelIndex];
            var selectionSet = (SelectionSet)document.SelectionSets.ResolveGuid(selectionSetGuid);
            if (selectionSet == null) throw new InvalidDataException("Поисковый набор не найден: " + selectionSetGuid);
            sources.Add(document.SelectionSets.CreateSelectionSource(selectionSet));
        }
        selection.CopyFrom(sources);
    }

    private static ClashTestType ParseTestType(string value)
    {
        switch (value)
        {
            case "Hard": return ClashTestType.Hard;
            case "HardConservative": return ClashTestType.HardConservative;
            case "Clearance": return ClashTestType.Clearance;
            case "Duplicates":
            case "Duplicate": return ClashTestType.Duplicate;
            default: throw new InvalidDataException("Неизвестный тип проверки: " + value);
        }
    }

    private static void CreateProbeGroup(Document document, ClashTest test, string runId)
    {
        var editable = (ClashTest)test.CreateCopy();
        var results = editable.Children.OfType<ClashResult>().Take(2).ToList();
        if (results.Count == 0)
            throw new InvalidDataException("Нет результатов для группировки.");

        var group = new ClashResultGroup
        {
            DisplayName = "NPlugin_Probe_" + runId,
            Guid = StableGuid("probe-group:" + test.Guid.ToString("N")),
        };
        foreach (var result in results)
        {
            var movableCopy = result.CreateCopy();
            editable.Children.Remove(result);
            group.Children.Add(movableCopy);
        }
        editable.Children.Add(group);
        var tests = document.GetClash().TestsData;
        var index = tests.Tests.IndexOf(test);
        tests.TestsReplaceWithCopy(index, editable);
    }

    private static bool VerifyPersistedState(Document document, NavisworksAdapterRequest request, Guid firstResultGuid,
        IDictionary<int, Guid> selectionSets, out string details)
    {
        if (!VerifyTestIdentity(document, request, selectionSets, out details))
            return false;
        var test = (ClashTest)document.GetClash().TestsData.ResolveGuid(StableGuid(request.Tests[0].TestId));
        var result = AllResults(test).FirstOrDefault(r => r.Guid == firstResultGuid);
        if (result == null)
        {
            details = "ResultGuid не сохранился.";
            return false;
        }
        if (result.Status != ClashResultStatus.Reviewed || !result.Comments.Cast<Comment>().Any(c => c.Body.Contains(request.RunId)))
        {
            details = "Статус или комментарий не сохранились.";
            return false;
        }
        if (test.Children.OfType<ClashResultGroup>().Count() != 1)
        {
            details = "Группа не сохранилась.";
            return false;
        }
        return true;
    }

    private static bool VerifyTestIdentity(Document document, NavisworksAdapterRequest request,
        IDictionary<int, Guid> selectionSets, out string details)
    {
        foreach (var planned in request.Tests)
        {
            var test = document.GetClash().TestsData.ResolveGuid(StableGuid(planned.TestId)) as ClashTest;
            if (test == null || test.DisplayName != planned.DisplayName || Math.Abs(test.Tolerance - planned.ToleranceMeters) > 1e-12)
            {
                details = "Не совпали TestId, имя или допуск: " + planned.TestId;
                return false;
            }
        }
        foreach (var pair in selectionSets)
        {
            if (document.SelectionSets.ResolveGuid(pair.Value) == null)
            {
                details = "Потерян поисковый набор модели " + pair.Key;
                return false;
            }
        }
        details = "";
        return true;
    }

    private static Dictionary<string, TestResultState> CaptureResultStates(Document document, NavisworksAdapterRequest request)
    {
        var result = new Dictionary<string, TestResultState>(StringComparer.Ordinal);
        foreach (var planned in request.Tests)
        {
            var test = (ClashTest)document.GetClash().TestsData.ResolveGuid(StableGuid(planned.TestId));
            if (test == null) continue;
            var state = new TestResultState();
            foreach (var clashResult in AllResults(test))
            {
                state.Results[clashResult.Guid] = new ResultState
                {
                    Status = clashResult.Status,
                    Description = clashResult.Description,
                    AssignedTo = clashResult.AssignedTo,
                    ApprovedBy = clashResult.ApprovedBy,
                    Comments = clashResult.Comments.Cast<Comment>().Select(comment => new CommentState
                    {
                        Body = comment.Body,
                        Author = comment.Author,
                        Status = comment.Status,
                        CreatedAt = comment.CreationDate,
                    }).ToList(),
                };
            }
            foreach (var group in test.Children.OfType<ClashResultGroup>())
                state.Groups.Add(new GroupState
                {
                    Guid = group.Guid,
                    DisplayName = group.DisplayName,
                    ResultGuids = AllResults(group.Children).Select(item => item.Guid).ToList(),
                });
            result[planned.TestId] = state;
        }
        return result;
    }

    private static void RestoreResultStates(Document document, NavisworksAdapterRequest request,
        IDictionary<string, TestResultState> savedStates, NavisworksAdapterResponse response)
    {
        var tests = document.GetClash().TestsData;
        foreach (var planned in request.Tests.Where(item => !item.Frozen))
        {
            var test = (ClashTest)tests.ResolveGuid(StableGuid(planned.TestId));
            if (!savedStates.TryGetValue(planned.TestId, out var state)) continue;
            if (state.Groups.Count > 0)
                RestoreGroups(tests, test, state.Groups);
            test = (ClashTest)tests.ResolveGuid(StableGuid(planned.TestId));
            var current = AllResults(test).ToDictionary(item => item.Guid);
            foreach (var saved in state.Results)
            {
                if (!current.TryGetValue(saved.Key, out var clashResult))
                {
                    response.Warnings.Add("Результат отсутствует после обновления и не создан искусственно: " + saved.Key);
                    continue;
                }
                tests.TestsEditResultStatus(clashResult, saved.Value.Status);
                tests.TestsEditResultDescription(clashResult, saved.Value.Description ?? "");
                tests.TestsEditResultAssignedTo(clashResult, saved.Value.AssignedTo ?? "");
                tests.TestsEditResultApprovedBy(clashResult, saved.Value.ApprovedBy ?? "");
                var comments = new CommentCollection();
                foreach (var comment in saved.Value.Comments)
                    comments.Add(new Comment(comment.Body, comment.Status, comment.Author));
                tests.TestsEditResultComments(clashResult, comments);
            }
        }
    }

    private static void RestoreGroups(DocumentClashTests tests, ClashTest test, IList<GroupState> groups)
    {
        var existingGroups = test.Children.OfType<ClashResultGroup>().ToList();
        if (existingGroups.Count == groups.Count && groups.All(expected => existingGroups.Any(actual =>
                actual.Guid == expected.Guid && actual.DisplayName == expected.DisplayName &&
                AllResults(actual.Children).Select(item => item.Guid).OrderBy(guid => guid).SequenceEqual(expected.ResultGuids.OrderBy(guid => guid)))))
            return;

        var editable = (ClashTest)test.CreateCopy();
        var copies = AllResults(editable).Select(result => (ClashResult)result.CreateCopy()).ToList();
        editable.Children.Clear();
        var grouped = new HashSet<Guid>();
        foreach (var expected in groups)
        {
            var existing = existingGroups.FirstOrDefault(group => group.Guid == expected.Guid);
            var group = existing == null ? new ClashResultGroup { Guid = expected.Guid, DisplayName = expected.DisplayName }
                : (ClashResultGroup)existing.CreateCopy();
            group.Children.Clear();
            foreach (var copy in copies.Where(result => expected.ResultGuids.Contains(result.Guid)))
            {
                group.Children.Add(copy);
                grouped.Add(copy.Guid);
            }
            editable.Children.Add(group);
        }
        foreach (var copy in copies.Where(result => !grouped.Contains(result.Guid))) editable.Children.Add(copy);
        var index = tests.Tests.IndexOf(test);
        tests.TestsReplaceWithCopy(index, editable);
    }

    private sealed class TestResultState
    {
        public Dictionary<Guid, ResultState> Results { get; } = new Dictionary<Guid, ResultState>();
        public List<GroupState> Groups { get; } = new List<GroupState>();
    }

    private sealed class ResultState
    {
        public ClashResultStatus Status { get; set; }
        public string Description { get; set; } = "";
        public string AssignedTo { get; set; } = "";
        public string ApprovedBy { get; set; } = "";
        public List<CommentState> Comments { get; set; } = new List<CommentState>();
    }

    private sealed class CommentState
    {
        public string Body { get; set; } = "";
        public string Author { get; set; } = "";
        public CommentStatus Status { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    private sealed class GroupState
    {
        public Guid Guid { get; set; }
        public string DisplayName { get; set; } = "";
        public string GroupKey { get; set; } = "";
        public bool IsManualLocked { get; set; }
        public List<Guid> ResultGuids { get; set; } = new List<Guid>();
    }

    private static void CollectResults(Document document, NavisworksAdapterRequest request,
        NavisworksAdapterResponse response, IDictionary<int, Guid> selectionSets)
    {
        foreach (var planned in request.Tests)
        {
            var test = (ClashTest)document.GetClash().TestsData.ResolveGuid(StableGuid(planned.TestId));
            var results = AllResults(test).ToList();
            var nativeGroups = test.Children.OfType<ClashResultGroup>().ToList();
            var memberships = new Dictionary<Guid, string>();
            foreach (var nativeGroup in nativeGroups)
                foreach (var member in AllResults(nativeGroup.Children))
                    memberships[member.Guid] = nativeGroup.Guid.ToString();
            var first = results.FirstOrDefault();
            var checkedKeys = CheckedElementKeys(document, test.SelectionA.Selection.GetSelectedItems(document))
                .Concat(CheckedElementKeys(document, test.SelectionB.Selection.GetSelectedItems(document)))
                .Distinct(StringComparer.Ordinal).ToList();
            response.Tests.Add(new NavisworksAdapterTestResult
            {
                TestId = planned.TestId,
                Guid = test.Guid.ToString(),
                DisplayName = test.DisplayName,
                Type = test.TestType.ToString(),
                ToleranceMeters = test.Tolerance,
                ResultCount = results.Count,
                GroupCount = nativeGroups.Count,
                FirstResultGuid = first == null ? "" : first.Guid.ToString(),
                FirstResultStatus = first == null ? "" : first.Status.ToString(),
                CommentCount = first == null ? 0 : first.Comments.Count,
                CheckedElementKeys = checkedKeys,
                PersistedSelectionSetGuid = selectionSets[planned.SelectionAModelIndex].ToString(),
            });

            var criteria = request.Grouping?.Criteria ?? new List<GroupingCriterion>();
            var records = new Dictionary<string, ClashResultRecord>(StringComparer.Ordinal);
            foreach (var clashResult in results)
            {
                var record = new ClashResultRecord
                {
                    ProjectId = request.ProjectId,
                    RunId = request.RunId,
                    TestId = planned.TestId,
                    ResultId = clashResult.Guid.ToString(),
                    NativeGuid = clashResult.Guid.ToString(),
                    Status = NativeClashStatusInfo.Parse(clashResult.Status.ToString()),
                    GroupId = memberships.TryGetValue(clashResult.Guid, out var groupId) ? groupId : "",
                    Point = new ClashPointMeters { X = clashResult.Center.X, Y = clashResult.Center.Y, Z = clashResult.Center.Z },
                    GroupingValuesA = CollectGroupingValues(document, request, clashResult, clashResult.Item1, criteria),
                    GroupingValuesB = CollectGroupingValues(document, request, clashResult, clashResult.Item2, criteria),
                };
                records.Add(record.ResultId, record);
                response.Results.Add(record);
            }
            foreach (var nativeGroup in nativeGroups)
            {
                var memberIds = AllResults(nativeGroup.Children).Select(item => item.Guid.ToString()).ToList();
                var tracked = response.Groups.FirstOrDefault(group => group.TestId == planned.TestId && group.GroupId == nativeGroup.Guid.ToString());
                if (tracked != null)
                {
                    tracked.DisplayName = nativeGroup.DisplayName;
                    tracked.ResultIds = memberIds;
                    continue;
                }
                var keys = request.Grouping == null ? new List<string>() : memberIds.Where(records.ContainsKey)
                    .Select(id => ClashGroupPlanner.BuildResultGroupKey(records[id], request.Grouping))
                    .Where(key => !string.IsNullOrWhiteSpace(key)).Distinct(StringComparer.Ordinal).ToList();
                var groupKey = keys.Count == 1 ? keys[0] : "";
                response.Groups.Add(new ClashGroupRecord
                {
                    GroupId = nativeGroup.Guid.ToString(),
                    GroupKey = groupKey,
                    DisplayName = nativeGroup.DisplayName,
                    TestId = planned.TestId,
                    IsManualLocked = string.IsNullOrWhiteSpace(groupKey) || nativeGroup.Guid != StableGuid("group:" + groupKey),
                    ResultIds = memberIds,
                });
            }
        }
    }

    private static List<string> CheckedElementKeys(Document document, ModelItemCollection selected)
    {
        if (selected == null) return new List<string>();
        return selected.Cast<ModelItem>().SelectMany(item => item.DescendantsAndSelf.Cast<ModelItem>())
            .Where(IsLeafObject).Select(item => item.FindFirstObjectAncestor() ?? item)
            .Select(item => new
            {
                Item = item,
                Model = item.Model ?? item.AncestorsAndSelf.Cast<ModelItem>().FirstOrDefault(ancestor => ancestor.HasModel)?.Model,
            })
            .Select(entry =>
            {
                var modelKey = entry.Model != null && entry.Model.SourceGuid != Guid.Empty ? entry.Model.SourceGuid.ToString()
                    : entry.Model?.FileName ?? entry.Model?.SourceFileName ?? "model";
                return modelKey + ":" + string.Join(".", document.Models.CreateIndexPath(entry.Item));
            })
            .Distinct(StringComparer.Ordinal).ToList();
    }

    private static IEnumerable<ClashResult> AllResults(ClashTest test)
    {
        return AllResults(test.Children);
    }

    private static IEnumerable<ClashResult> AllResults(IEnumerable<SavedItem> items)
    {
        foreach (var item in items)
        {
            if (item is ClashResult result)
                yield return result;
            else if (item is ClashResultGroup group)
                foreach (var child in AllResults(group.Children))
                    yield return child;
        }
    }

    private sealed class ReportTest
    {
        public NavisworksAdapterTest Request { get; set; }
        public ClashTest Test { get; set; }
    }

    private static List<ReportTest> ReportTests(Document document, NavisworksAdapterRequest request)
    {
        if (request.Tests != null && request.Tests.Count > 0)
            return request.Tests.Select(planned => new ReportTest
            {
                Request = planned,
                Test = (ClashTest)document.GetClash().TestsData.ResolveGuid(StableGuid(planned.TestId)),
            }).ToList();
        return document.GetClash().TestsData.Tests.OfType<ClashTest>().Select(test => new ReportTest
        {
            Test = test,
            Request = new NavisworksAdapterTest
            {
                TestId = (request.Responses ?? new List<NavisworksResponseUpdate>()).Where(update => StableGuid(update.TestId) == test.Guid)
                    .Select(update => update.TestId).FirstOrDefault() ?? test.Guid.ToString(),
                DisplayName = test.DisplayName,
                Type = test.TestType.ToString(),
            },
        }).ToList();
    }

    private static void WriteExchangeXml(Document document, NavisworksAdapterRequest request)
    {
        var tests = new List<XElement>();
        foreach (var reportTest in ReportTests(document, request))
        {
            var planned = reportTest.Request;
            var test = reportTest.Test;
            var resultElements = test.Children.Select(WriteResultNode).Where(node => node != null);
            tests.Add(new XElement("clashtest",
                new XAttribute("name", test.DisplayName),
                new XElement("clashresults", resultElements)));
        }
        var xml = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement("exchange",
                new XAttribute("units", "m"),
                new XAttribute("generatedBy", "NPlugin"),
                new XElement("batchtest",
                    new XElement("clashtests", tests))));
        xml.Save(request.ExchangeXmlPath);
        WriteExchangeMetadata(document, request);
    }

    private static void WriteExchangeMetadata(Document document, NavisworksAdapterRequest request)
    {
        var metadata = new ClashExchangeMetadata { ProjectId = request.ProjectId ?? "", RunId = request.RunId, SourceRevision = request.SourceRevision ?? "" };
        foreach (var reportTest in ReportTests(document, request))
        {
            var planned = reportTest.Request;
            var test = reportTest.Test;
            var testMetadata = new ClashExchangeTestMetadata
            {
                TestId = planned.TestId,
                Name = test.DisplayName,
                NativeGuid = test.Guid.ToString(),
                Kind = planned.Type,
            };
            foreach (var result in AllResults(test))
                testMetadata.Results.Add(new ClashExchangeResultMetadata
                {
                    ResultId = result.Guid.ToString(),
                    NativeGuid = result.Guid.ToString(),
                    Objects = new List<ClashExchangeObjectMetadata> { MetadataObject(result.Item1, request), MetadataObject(result.Item2, request) },
                });
            metadata.Tests.Add(testMetadata);
        }
        File.WriteAllText(request.ExchangeXmlPath + ".nplugin.json", Json.Serialize(metadata));
    }

    private static ClashExchangeObjectMetadata MetadataObject(ModelItem item, NavisworksAdapterRequest request)
    {
        if (item == null) return new ClashExchangeObjectMetadata();
        var model = item.Model ?? item.AncestorsAndSelf.Cast<ModelItem>().FirstOrDefault(ancestor => ancestor.HasModel)?.Model;
        var modelIndex = request.NwcFiles.ToList().FindIndex(path => string.Equals(Path.GetFileName(path), model?.FileName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetFileName(path), Path.GetFileName(model?.SourceFileName), StringComparison.OrdinalIgnoreCase));
        var uniqueId = FindPropertyValue(item, "Unique ID", "UniqueId", "Уникальный идентификатор");
        var linkId = FindPropertyValue(item, "Link Instance ID", "Revit Link Instance ID", "ID экземпляра связи");
        var idText = FindPropertyValue(item, "Element ID", "ID элемента");
        long elementId;
        return new ClashExchangeObjectMetadata
        {
            ModelId = modelIndex >= 0 && request.ModelIds != null && modelIndex < request.ModelIds.Count ? request.ModelIds[modelIndex] : "",
            UniqueId = uniqueId,
            LinkInstanceId = linkId,
            ElementId = long.TryParse(idText, out elementId) ? elementId : (long?)null,
            StableItemGuid = item.InstanceGuid.ToString(),
        };
    }

    private static string FindPropertyValue(ModelItem item, params string[] names)
    {
        foreach (var property in item.PropertyCategories.Cast<PropertyCategory>().SelectMany(category => category.Properties.Cast<DataProperty>()))
            if (names.Any(name => string.Equals(property.DisplayName, name, StringComparison.OrdinalIgnoreCase) || string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)))
                return PropertyValue(property.Value);
        return "";
    }

    private static XElement WriteResultNode(SavedItem item)
    {
        if (item is ClashResultGroup group)
        {
            return new XElement("clashgroup",
                new XAttribute("name", group.DisplayName),
                new XAttribute("guid", group.Guid),
                new XElement("clashresults", group.Children.Select(WriteResultNode).Where(node => node != null)));
        }
        if (!(item is ClashResult result))
            return null;

        var node = new XElement("clashresult",
            new XAttribute("name", result.DisplayName),
            new XAttribute("guid", result.Guid),
            new XAttribute("status", result.Status.ToString().ToLowerInvariant()),
            new XAttribute("distance", result.Distance.ToString("R", CultureInfo.InvariantCulture)),
            new XElement("description", result.Description ?? ""),
            new XElement("clashpoint",
                new XElement("pos3f",
                    new XAttribute("x", result.Center.X.ToString("R", CultureInfo.InvariantCulture)),
                    new XAttribute("y", result.Center.Y.ToString("R", CultureInfo.InvariantCulture)),
                    new XAttribute("z", result.Center.Z.ToString("R", CultureInfo.InvariantCulture)))),
            new XElement("clashobjects", WriteObject(result.Item1), WriteObject(result.Item2)),
            new XElement("comments", result.Comments.Cast<Comment>().Select(comment => new XElement("comment",
                new XAttribute("author", comment.Author ?? ""),
                new XAttribute("createdAt", comment.CreationDate.ToString("O")),
                new XElement("body", comment.Body ?? "")))));
        return node;
    }

    private static XElement WriteObject(ModelItem item)
    {
        if (item == null)
            return new XElement("clashobject");
        var attributes = item.PropertyCategories.Cast<PropertyCategory>()
            .SelectMany(category => category.Properties.Cast<DataProperty>())
            .Where(property => property.DisplayName.IndexOf("Element ID", StringComparison.OrdinalIgnoreCase) >= 0 ||
                               property.Name.IndexOf("ElementId", StringComparison.OrdinalIgnoreCase) >= 0)
            .Take(1)
            .Select(property => new XElement("objectattribute",
                new XElement("name", "Element ID"),
                new XElement("value", property.Value.ToString())));
        var path = item.AncestorsAndSelf.Cast<ModelItem>().Reverse().Select(modelItem => modelItem.DisplayName);
        return new XElement("clashobject",
            new XElement("pathlink", path.Select(value => new XElement("node", value))),
            attributes,
            new XElement("smarttags",
                new XElement("smarttag", new XElement("name", "Item Name"), new XElement("value", item.DisplayName)),
                new XElement("smarttag", new XElement("name", "File Name"), new XElement("value", item.Model?.SourceFileName ?? item.Model?.FileName ?? "")),
                new XElement("smarttag", new XElement("name", "Unique ID"), new XElement("value", FindPropertyValue(item, "Unique ID", "UniqueId", "Уникальный идентификатор"))),
                new XElement("smarttag", new XElement("name", "Instance GUID"), new XElement("value", item.InstanceGuid))));
    }

    internal static Guid StableGuid(string value)
    {
        using (var sha = SHA256.Create())
        {
            var hash = sha.ComputeHash(Encoding.UTF8.GetBytes("NPlugin.Coordination.v1:" + value));
            var bytes = hash.Take(16).ToArray();
            return new Guid(bytes);
        }
    }

    private static void SaveResponse(NavisworksAdapterRequest request, NavisworksAdapterResponse response)
    {
        Directory.CreateDirectory(request.OutputDirectory);
        File.WriteAllText(Path.Combine(request.OutputDirectory, "adapter-response.json"), Json.Serialize(response));
    }

    private static void EarlyLog(string message)
    {
        try
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NPlugin", "logs");
            Directory.CreateDirectory(directory);
            File.AppendAllText(Path.Combine(directory, "navisworks-adapter.log"), DateTime.UtcNow.ToString("O") + " " + message + Environment.NewLine);
        }
        catch { }
    }

    private static System.Reflection.Assembly ResolveLocalAssembly(object sender, ResolveEventArgs args)
    {
        var requested = new System.Reflection.AssemblyName(args.Name);
        var candidate = Path.Combine(Path.GetDirectoryName(typeof(ClashAutomationAddIn).Assembly.Location), requested.Name + ".dll");
        return File.Exists(candidate) ? System.Reflection.Assembly.LoadFrom(candidate) : null;
    }
}
