using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using NPlugin.Services.Documentation;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
using NPlugin.Core;
using NPlugin.Infrastructure;
using NPlugin.UI.ViewModels;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Services;

/// <summary>
/// Сервис команды "Маркировать на виде": сбор категорий элементов активного вида,
/// подбор типов марок и запуск фаз маркировки.
/// </summary>
public class TagSolverService
{
    // Тип элемента или его категория → категория типов марок.
    private static readonly Dictionary<object, BuiltInCategory> WorkableAssociation = new Dictionary<object, BuiltInCategory>
    {
        { typeof(Pipe), BuiltInCategory.OST_PipeTags },
        { BuiltInCategory.OST_PipeFitting, BuiltInCategory.OST_PipeFittingTags },
        { BuiltInCategory.OST_PipeAccessory, BuiltInCategory.OST_PipeAccessoryTags },
        { typeof(Duct), BuiltInCategory.OST_DuctTags },
        { BuiltInCategory.OST_MechanicalEquipment, BuiltInCategory.OST_MechanicalEquipmentTags },
        { BuiltInCategory.OST_DuctAccessory, BuiltInCategory.OST_DuctAccessoryTags },
        { BuiltInCategory.OST_DuctTerminal, BuiltInCategory.OST_DuctTerminalTags },
        { typeof(DuctInsulation), BuiltInCategory.OST_DuctInsulationsTags },
        { BuiltInCategory.OST_DuctFitting, BuiltInCategory.OST_DuctFittingTags },
        { typeof(PipeInsulation), BuiltInCategory.OST_PipeInsulationsTags },
        { BuiltInCategory.OST_Sprinklers, BuiltInCategory.OST_SprinklerTags },
        { BuiltInCategory.OST_PlumbingFixtures, BuiltInCategory.OST_PlumbingFixtureTags },
        { BuiltInCategory.OST_ElectricalEquipment, BuiltInCategory.OST_ElectricalEquipmentTags },
        { BuiltInCategory.OST_ElectricalFixtures, BuiltInCategory.OST_ElectricalFixtureTags },
        { BuiltInCategory.OST_LightingFixtures, BuiltInCategory.OST_LightingFixtureTags },
        { BuiltInCategory.OST_CableTray, BuiltInCategory.OST_CableTrayTags },
        { BuiltInCategory.OST_CableTrayFitting, BuiltInCategory.OST_CableTrayFittingTags },
        { BuiltInCategory.OST_Conduit, BuiltInCategory.OST_ConduitTags },
        { BuiltInCategory.OST_ConduitFitting, BuiltInCategory.OST_ConduitFittingTags },
        { BuiltInCategory.OST_GenericModel, BuiltInCategory.OST_GenericModelTags },
    };

    // Соединительные детали по умолчанию выключены.
    private static readonly HashSet<object> DefaultOff = new HashSet<object>
    {
        BuiltInCategory.OST_PipeFitting,
        BuiltInCategory.OST_DuctFitting,
    };

    private readonly RevitActionRunner _runner;
    private readonly TagSolverViewModel _vm;
    private Document _loadedDocument;
    private Dictionary<long, List<TagGroup>> _leavesByView = new Dictionary<long, List<TagGroup>>();

    public TagSolverService(RevitActionRunner runner, TagSolverViewModel vm)
    {
        _runner = runner;
        _vm = vm;
    }

    public void Attach()
    {
        _vm.LoadRequested += () => _runner.Run(ui => Load(ui.ActiveUIDocument?.Document));
        _vm.SolveRequested += settings => _runner.Run(ui => Solve(ui.ActiveUIDocument?.Document, settings));
    }

    private bool SupportsView(View view) => _vm.PlanOnly
        ? view is ViewPlan && !view.IsTemplate && (view.ViewType == ViewType.FloorPlan || view.ViewType == ViewType.CeilingPlan || view.ViewType == ViewType.EngineeringPlan)
        : TagSolverEngine.IsSupportedView(view);

    private List<View> ResolveTargetViews(Document doc)
    {
        if (_vm.UseActiveView)
            return doc.ActiveView == null ? new List<View>() : new List<View> { doc.ActiveView };

        return _vm.AvailableViews
            .Where(v => v.IsSelected)
            .Select(v => doc.GetElement(Ids.Of(v.Id)) as View)
            .Where(v => v != null)
            .ToList();
    }

    private void Load(Document doc)
    {
        if (doc == null)
        {
            _vm.ShowError(Loc.Get("Status_NoDocument"));
            return;
        }

        // Для пакетного режима доступны планы и закреплённые ортогональные 3D-виды.
        var selectedIds = _loadedDocument == null || doc.Equals(_loadedDocument)
            ? new HashSet<long>(_vm.AvailableViews.Where(v => v.IsSelected).Select(v => v.Id))
            : new HashSet<long>();
        _leavesByView.Clear();
        _vm.AvailableViews.Clear();
        var candidateViews = new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View>()
            .Concat(new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<View>());
        foreach (var v in candidateViews
                     .Where(v => !v.IsTemplate && SupportsView(v))
                     .OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase))
        {
            _vm.AvailableViews.Add(new TagViewRow
            {
                Id = Ids.GetValue(v.Id),
                Name = v.Name,
                Details = v is ViewPlan plan ? string.Join(" · ", new[] { v.ViewType.ToString(), plan.GenLevel?.Name, v.Discipline.ToString(), (v.LookupParameter("Sub-Discipline") ?? v.LookupParameter("Поддисциплина"))?.AsString(), doc.GetElement(v.ViewTemplateId)?.Name }.Where(text => !string.IsNullOrWhiteSpace(text))) : v.ViewType.ToString(),
                IsSelected = selectedIds.Count > 0 ? selectedIds.Contains(Ids.GetValue(v.Id)) : Ids.GetValue(v.Id) == Ids.GetValue(doc.ActiveView?.Id ?? ElementId.InvalidElementId)
            });
        }

        var targets = ResolveTargetViews(doc);
        if (targets.Count == 0)
        {
            _vm.ShowError(Loc.Get("Navis_NoViewsSelected"));
            return;
        }
        var unsupported = targets.Where(v => !SupportsView(v)).Select(v => v.Name).ToList();
        if (unsupported.Count > 0)
        {
            _vm.ShowError(Loc.Get(_vm.PlanOnly ? "Tag_OnlyPlans" : "Tag_OnlyPinned3dAndPlans") + string.Join(", ", unsupported));
            return;
        }

        _vm.Busy = true;
        _vm.ShowProgress(Loc.Get("Tag_CollectingElements"));
        try
        {
            // группы по каждому виду — для расстановки
            _leavesByView = targets.ToDictionary(
                v => Ids.GetValue(v.Id),
                v => Leaves(BuildGroups(doc, new FilteredElementCollector(doc, v.Id).ToElements())));

            // дерево в окне — объединение элементов со всех выбранных видов
            var displayElements = targets
                .SelectMany(v => new FilteredElementCollector(doc, v.Id).ToElements())
                .GroupBy(e => Ids.GetValue(e.Id))
                .Select(g => g.First())
                .ToList();
            var displayRoots = BuildGroups(doc, displayElements);

            _vm.ElevationMarkTypes.Clear();
            foreach (var spotType in new FilteredElementCollector(doc)
                .OfClass(typeof(SpotDimensionType))
                .Cast<SpotDimensionType>()
                .Where(t => t.StyleType == DimensionStyleType.SpotElevation)
                .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
            {
                _vm.ElevationMarkTypes.Add(new TagTypeItem { Id = Ids.GetValue(spotType.Id), Name = spotType.Name });
            }
            _vm.SelectDefaultElevationType(targets.OfType<View3D>().Any());

            _loadedDocument = doc;
            _vm.SetCategories(displayRoots.Select(ToRow));
            _vm.ResetProgress(targets.Count);
            _vm.Status = Loc.Format("Tag_ViewsCount", targets.Count) + _vm.Status;
        }
        catch (Exception ex)
        {
            Log.Error("TagSolver: ошибка загрузки: " + ex);
            _vm.ShowError(Loc.Get("Error_Loading") + ex.Message);
        }
    }

    private static List<TagGroup> Leaves(List<TagGroup> roots) =>
        roots.Where(g => !g.HasChildren)
            .Concat(roots.Where(g => g.HasChildren).SelectMany(g => g.Children))
            .ToList();

    private void TagStepCancelable(string status)
    {
        _vm.TagStep(status);
        if (_vm.CancellationRequested) throw new OperationCanceledException();
    }

    private void Solve(Document doc, TagSolverSettings settings)
    {
        if (doc == null)
        {
            _vm.ShowError(Loc.Get("Status_NoDocument"));
            return;
        }
        if (!doc.Equals(_loadedDocument) || _leavesByView.Count == 0 ||
            !new HashSet<long>(ResolveTargetViews(doc).Select(v => Ids.GetValue(v.Id))).SetEquals(_leavesByView.Keys))
        {
            Load(doc);
            if (_leavesByView.Count > 0 && doc.Equals(_loadedDocument))
                _vm.Status = Loc.Get("Tag_ReviewRefreshedCategories");
            return;
        }

        var byKey = settings.Rows.ToDictionary(r => r.Key, r => r);
        if (byKey.Values.All(s => !s.IsSelected))
        {
            _vm.ShowError(Loc.Get("Common_NothingSelected"));
            return;
        }

        var pipeOptions = new PipeTaggingOptions
        {
            LayoutMode = settings.LayoutMode,
            TagVerticalPipes = settings.TagVerticalPipes,
            PipeIsSegment = settings.PipeIsSegment,
            MinPipeLength = ParseLength(settings.MinPipeLengthMm),
        };
        var withLeaders = settings.SolveCollisions;

        _vm.Busy = true;
        _vm.ResetProgress(_leavesByView.Count);
        var created = 0;
        var alreadyTagged = 0;
        var failedMarks = 0;
        var elevationCreated = 0;
        var moved = 0;
        var overlapPairs = 0;
        var failedViews = 0;
        var planReport = new List<string>();

        try
        {
            foreach (var pair in _leavesByView)
            {
                if (_vm.CancellationRequested) break;
                var view = doc.GetElement(Ids.Of(pair.Key)) as View;
                if (view == null || !SupportsView(view))
                {
                    _vm.ViewStep();
                    continue;
                }

                var leaves = pair.Value;
                foreach (var group in leaves)
                {
                    if (byKey.TryGetValue(group.Key, out var state))
                        group.SelectedTagTypeId = state.TagTypeId;
                }
                var selected = leaves.Where(g => byKey.TryGetValue(g.Key, out var s) && s.IsSelected).ToList();

                _vm.BeginView(Math.Max(1, selected.Sum(g => g.Elements.Count)));
                _vm.Status = Loc.Format("Tag_ProcessingView", view.Name);

                // Одна транзакция на вид: если любая фаза падает, изменения
                // текущего вида откатываются целиком, а остальные виды продолжают работу.
                using (var tx = new Transaction(doc, Loc.Get("Tx_ViewLayoutPrefix") + view.Name + "»"))
                {
                    tx.Start();
                    try
                    {
                        if (_vm.PlanOnly)
                        {
                            var planResult = PlanTaggingEngine.Apply((ViewPlan)view, selected, pipeOptions,
                                settings.PlanMode, settings.CreateTags, settings.SolveCollisions, settings.AllowCrowded, _vm.TagStep, () => _vm.CancellationRequested, settings.AutoSelectValidTagType);
                            var options = tx.GetFailureHandlingOptions();
                            options.SetFailuresPreprocessor(new TagLayoutFailures(new HashSet<ElementId>()));
                            options.SetClearAfterRollback(true);
                            tx.SetFailureHandlingOptions(options);
                            var analyzed = settings.PlanMode == PlanTaggingMode.Analyze;
                            var expected = analyzed ? TransactionStatus.RolledBack : TransactionStatus.Committed;
                            if ((analyzed ? tx.RollBack() : tx.Commit()) != expected)
                            {
                                failedViews++;
                                planReport.Add(view.Name + ": " + Loc.Get("PlanTag_TransactionFailed"));
                            }
                            else
                            {
                                created += planResult.Created;
                                alreadyTagged += planResult.AlreadyTagged;
                                failedMarks += planResult.Failed;
                                moved += planResult.Moved;
                                overlapPairs += planResult.OverlapPairs;
                                planReport.Add(view.Name + ": " + Loc.Format("Tag_MarksCreatedSummary", planResult.Created, planResult.AlreadyTagged) + Loc.Format("Tag_FailedMarksSuffix", planResult.Failed, 0));
                                planReport.AddRange(planResult.Issues);
                            }
                            _vm.ViewStep();
                            continue;
                        }
                        var viewCreated = 0;
                        var viewAlreadyTagged = 0;
                        var viewFailedMarks = 0;
                        var viewElevationCreated = 0;
                        var viewMoved = 0;
                        var viewOverlapPairs = 0;
                        var newSpotIds = new HashSet<ElementId>();

                        // Отметки создаются до решения наложений, чтобы они
                        // учитывались при размещении марок.
                        var existing = new HashSet<ElementId>(new FilteredElementCollector(doc, view.Id).OfClass(typeof(IndependentTag)).ToElementIds()
                            .Concat(new FilteredElementCollector(doc, view.Id).OfClass(typeof(SpotDimension)).ToElementIds()));
                        if (!_vm.PlanOnly && settings.PlaceElevationMarks)
                        {
                            var elevationOptions = new ElevationMarkOptions
                            {
                                OnEquipment = settings.ElevationOnEquipment,
                                OnTerminals = settings.ElevationOnTerminals,
                                OnDucts = settings.ElevationOnDucts,
                                OnPipes = settings.ElevationOnPipes,
                                TypeId = settings.ElevationMarkTypeId != 0 ? Ids.Of(settings.ElevationMarkTypeId) : null,
                            };
                            viewElevationCreated = TagElevationMarks.Place(view, selected, elevationOptions, TagStepCancelable, newSpotIds);
                        }

                        if (settings.CreateTags)
                        {
                            var placement = TagSolverEngine.TagAllElements(view, selected, pipeOptions, withLeaders,
                                !_vm.PlanOnly && settings.AllowDuplicateTags, TagStepCancelable, () => _vm.CancellationRequested);
                            viewCreated = placement.Created;
                            viewAlreadyTagged = placement.AlreadyTagged;
                            viewFailedMarks = placement.Failed;
                        }

                        if (settings.CreateTags)
                        {
                            doc.Regenerate();
                            var invalid = new FilteredElementCollector(doc, view.Id).OfClass(typeof(IndependentTag)).Cast<IndependentTag>()
                                .Where(tag => !existing.Contains(tag.Id) && !NPlugin.Core.Documentation.TagTextValidator.IsReadable(tag.TagText)).ToList();
                            foreach (var tag in invalid)
                            {
                                Log.Warn(view.Name + ": " + Loc.Get("PlanTag_InvalidText") + " — " + tag.TagText);
                                doc.Delete(tag.Id);
                            }
                            viewCreated = Math.Max(0, viewCreated - invalid.Count);
                            viewFailedMarks += invalid.Count;
                        }

                        if (settings.SolveCollisions)
                        {
                            var fixedIds = _vm.PlanOnly || settings.CreateTags || settings.PlaceElevationMarks ? existing : null;
                            viewMoved = TagSolverEngine.SolveTagOverlaps(doc, view, TagStepCancelable, settings.LayoutMode, fixedIds, pairs => viewOverlapPairs = pairs);
                            TagSolverEngine.EnableLeaderLines(doc, view, TagStepCancelable, fixedIds);
                        }

                        if (_vm.CancellationRequested) throw new OperationCanceledException();
                        var layoutFailures = new TagLayoutFailures(newSpotIds);
                        var handling = tx.GetFailureHandlingOptions();
                        handling.SetFailuresPreprocessor(layoutFailures);
                        handling.SetClearAfterRollback(true);
                        tx.SetFailureHandlingOptions(handling);
                        if (tx.Commit() != TransactionStatus.Committed)
                        {
                            failedViews++;
                            _vm.ViewStep();
                            continue;
                        }
                        viewElevationCreated = newSpotIds.Count(id => doc.GetElement(id) is SpotDimension);
                        viewFailedMarks += layoutFailures.RemovedCount;
                        created += viewCreated;
                        alreadyTagged += viewAlreadyTagged;
                        failedMarks += viewFailedMarks;
                        elevationCreated += viewElevationCreated;
                        moved += viewMoved;
                        overlapPairs += viewOverlapPairs;
                    }
                    catch (OperationCanceledException) when (_vm.CancellationRequested)
                    {
                        if (tx.GetStatus() == TransactionStatus.Started) tx.RollBack();
                        planReport.Add(view.Name + ": " + Loc.Get("PlanTag_Stopping"));
                        break;
                    }
                    catch (Exception ex)
                    {
                        if (tx.GetStatus() == TransactionStatus.Started)
                            tx.RollBack();
                        failedViews++;
                        if (_vm.PlanOnly) planReport.Add(view.Name + ": " + ex.Message);
                        Log.Error($"TagSolver: вид «{view.Name}» откатан: {ex}");
                    }
                }

                _vm.ViewStep();
            }

            if (_vm.CancellationRequested)
            {
                _vm.ShowError(Loc.Get("Tag_Stopped") + Environment.NewLine + Loc.Format("Tag_ProcessingDoneSummary", _vm.ViewsDone, failedViews) + Loc.Format("Tag_MarksCreatedSummary", created, alreadyTagged));
                return;
            }
            if (_vm.PlanOnly)
            {
                var report = Path.Combine(Paths.LogsDir, "PlanTagging-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".txt");
                Directory.CreateDirectory(Paths.LogsDir);
                if (settings.PlanMode == PlanTaggingMode.Analyze) planReport.Insert(0, Loc.Get("PlanTag_AnalysisOnly"));
                File.WriteAllLines(report, planReport);
                TaskDialog.Show("N Plugin", (settings.PlanMode == PlanTaggingMode.Analyze ? Loc.Get("PlanTag_AnalysisOnly") + Environment.NewLine : string.Empty) +
                    Loc.Format("Tag_ProcessingDoneSummary", _vm.ViewsDone, failedViews) + Loc.Format("Tag_MarksCreatedSummary", created, alreadyTagged) +
                    Loc.Format("Tag_FailedMarksFullSuffix", failedMarks, 0, moved) + Environment.NewLine + report);
                _vm.ShowResult(created, moved, 0, alreadyTagged, failedMarks, failedViews);
                return;
            }
            TaskDialog.Show("N Plugin",
                Loc.Format("Tag_ProcessingDoneSummary", _vm.ViewsDone, failedViews) +
                Loc.Format("Tag_MarksCreatedSummary", created, alreadyTagged) +
                Loc.Format("Tag_FailedMarksFullSuffix", failedMarks, elevationCreated, moved) +
                (overlapPairs > 0 ? Loc.Format("Tag_RemainingOverlaps", overlapPairs) : string.Empty));
            _vm.ShowResult(created, moved, elevationCreated, alreadyTagged, failedMarks, failedViews);
        }
        catch (Exception ex)
        {
            Log.Error("TagSolver: " + ex);
            _vm.ShowError(Loc.Get("Tag_ErrorTagging") + ex.Message);
        }
    }

    private sealed class TagLayoutFailures : IFailuresPreprocessor
    {
        private readonly HashSet<ElementId> _newSpots;
        public int RemovedCount { get; private set; }

        public TagLayoutFailures(HashSet<ElementId> newSpots) => _newSpots = newSpots;

        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            var failures = accessor.GetFailureMessages().Where(f => f.GetSeverity() >= FailureSeverity.Error).ToList();
            if (failures.Count == 0) return FailureProcessingResult.Continue;
            var invalidSpots = new HashSet<ElementId>();
            foreach (var failure in failures)
            {
                var definition = failure.GetFailureDefinitionId();
                var ids = failure.GetFailingElementIds();
                Log.Warn($"TagSolver: ошибка фиксации вида {definition.Guid}: {failure.GetDescriptionText()}; элементы {string.Join(",", ids.Select(id => Ids.GetValue(id)))}; новые отметки {_newSpots.Count}.");
                if ((definition != BuiltInFailures.DimensionFailures.SpotDimensionReferencesNoLongerHorizontal &&
                     definition != BuiltInFailures.DimensionFailures.SpotElevationMissesReference &&
                     definition != BuiltInFailures.DimensionFailures.SpotDimensionFormerSetMoribundCall &&
                     definition != BuiltInFailures.DimensionFailures.SpotDimensionFloatingPointError) ||
                     ids.Count == 0 || ids.Any(id => !_newSpots.Contains(id)))
                    return FailureProcessingResult.ProceedWithRollBack;
                invalidSpots.UnionWith(ids);
            }
            try
            {
                accessor.DeleteElements(invalidSpots.ToList());
                _newSpots.ExceptWith(invalidSpots);
                RemovedCount += invalidSpots.Count;
                return FailureProcessingResult.ProceedWithCommit;
            }
            catch (Exception ex)
            {
                Log.Error("TagSolver: не удалось убрать недействительную новую высотную отметку: " + ex.Message);
                return FailureProcessingResult.ProceedWithRollBack;
            }
        }
    }
    private static double ParseLength(string millimeters)
    {
        if (string.IsNullOrWhiteSpace(millimeters))
            return 0.0;
        return double.TryParse(millimeters, out var value) ? value.MillimetersToFeet() : 0.0;
    }

    private List<TagGroup> BuildGroups(Document doc, IEnumerable<Element> elements)
    {
        var roots = elements
            .Where(IsWorkable)
            .GroupBy(GetTypeOrCategory)
            .Select(g => CreateGroup(doc, g.Key, g.ToList()))
            .Where(g => g != null)
            .ToList();

        foreach (var group in roots)
            SplitSubGroups(group);
        return roots;
    }

    private static bool IsWorkable(Element element)
    {
        return GetTypeOrCategory(element) != null;
    }

    private static object GetTypeOrCategory(Element element)
    {
        if (element is FamilyInstance)
        {
            var category = element.Category;
            if (category == null)
                return null;
            var bic = (BuiltInCategory)(int)Ids.GetValue(category.Id);
            return WorkableAssociation.ContainsKey(bic) ? bic : null;
        }
        var type = element.GetType();
        if (WorkableAssociation.ContainsKey(type)) return type;
        var categoryId = element.Category == null ? (BuiltInCategory)0 : (BuiltInCategory)(int)Ids.GetValue(element.Category.Id);
        return WorkableAssociation.ContainsKey(categoryId) && !(element is ElementType) ? (object)categoryId : null;
    }

    private static TagGroup CreateGroup(Document doc, object key, List<Element> elements)
    {
        BuiltInCategory tagCategory;
        if (key is BuiltInCategory bic)
        {
            if (!WorkableAssociation.TryGetValue(bic, out tagCategory))
                return null;
        }
        else if (key is Type type)
        {
            if (!WorkableAssociation.TryGetValue(type, out tagCategory))
                return null;
        }
        else
        {
            return null;
        }

        var symbols = new FilteredElementCollector(doc)
            .OfClass(typeof(FamilySymbol))
            .OfCategory(tagCategory)
            .Cast<FamilySymbol>()
            .ToList();


        var first = elements[0];
        var kind = TagGroupKind.Generic;
        if (key is Type elementType)
        {
            if (elementType == typeof(Pipe))
                kind = TagGroupKind.Pipe;
            else if (elementType == typeof(Duct))
                kind = TagGroupKind.Duct;
            else if (elementType == typeof(DuctInsulation))
                kind = TagGroupKind.DuctInsulation;
        }
        var group = new TagGroup
        {
            Key = key is BuiltInCategory b ? "CAT:" + b : "TYPE:" + ((Type)key).FullName,
            Name = first.Category?.Name ?? (key as Type)?.Name ?? key.ToString(),
            Elements = elements,
            TagSymbols = symbols,
            Kind = kind,
            DefaultSelected = !DefaultOff.Contains(key),
            SelectedTagTypeId = symbols.Count > 0 ? Ids.GetValue(symbols[0].Id) : 0,
        };
        return group;
    }

    private static void SplitSubGroups(TagGroup group)
    {
        if (group.Kind == TagGroupKind.Pipe)
        {
            var subGroups = group.Elements.OfType<Pipe>()
                .GroupBy(p => Math.Round(p.Diameter.FeetToMillimeters()))
                .Where(g => g.Key > 0)
                .OrderBy(g => g.Key)
                .Select(g => new TagGroup
                {
                    Key = group.Key + "|D" + g.Key,
                    Name = "⌀ " + g.Key + Loc.Get("Unit_Mm"),
                    Elements = g.Cast<Element>().ToList(),
                    TagSymbols = group.TagSymbols,
                    Kind = TagGroupKind.Pipe,
                    SelectedTagTypeId = group.SelectedTagTypeId,
                })
                .ToList();
            if (subGroups.Count > 1)
            {
                group.HasChildren = true;
                group.Children.AddRange(subGroups);
            }
        }
        else if (group.Kind == TagGroupKind.Duct)
        {
            var subGroups = group.Elements.OfType<Duct>()
                .GroupBy(d => d.DuctType.Shape)
                .OrderBy(g => g.Key)
                .Select(g => new TagGroup
                {
                    Key = group.Key + "|P" + (int)g.Key,
                    Name = ProfileName(g.Key),
                    Elements = g.Cast<Element>().ToList(),
                    TagSymbols = group.TagSymbols,
                    Kind = TagGroupKind.Duct,
                    DuctProfile = g.Key,
                    SelectedTagTypeId = group.SelectedTagTypeId,
                })
                .ToList();
            if (subGroups.Count > 1)
            {
                group.HasChildren = true;
                group.Children.AddRange(subGroups);
            }
        }
    }

    private static string ProfileName(ConnectorProfileType profile) => profile switch
    {
        ConnectorProfileType.Round => Loc.Get("Aero_RoundProfile"),
        ConnectorProfileType.Rectangular => Loc.Get("Aero_RectProfile"),
        ConnectorProfileType.Oval => Loc.Get("Aero_OvalProfile"),
        _ => profile.ToString(),
    };

    private static TagCategoryRow ToRow(TagGroup group)
    {
        var row = new TagCategoryRow
        {
            Key = group.Key,
            Name = group.TagSymbols.Count == 0 ? group.Name + " — " + Loc.Get("Tag_NoLoadedFamily") : group.Name,
            Count = group.Elements.Count,
            IsPipeOptions = group.Kind == TagGroupKind.Pipe,
        };
        foreach (var symbol in group.TagSymbols)
            row.TagTypes.Add(new TagTypeItem { Id = Ids.GetValue(symbol.Id), Name = symbol.Name, FamilyName = symbol.FamilyName });
        row.SelectedTagType = row.TagTypes.FirstOrDefault();
        row.IsSelected = group.DefaultSelected;
        foreach (var child in group.Children)
            row.Children.Add(ToRow(child));
        return row;
    }
}
