using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.UI;
using NPlugin.Core.HeatLoss.Calc;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Journal;
using NPlugin.Core.HeatLoss.Reporting;
using NPlugin.Core.HeatLoss.Settings;
using NPlugin.Infrastructure;
using NPlugin.UI.ViewModels;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Services;

/// <summary>
/// Расчёт на вкладке «Теплопотери» (ТЗ п. 3.10): область анализа, кнопка «Рассчитать»
/// (сброс + пересчёт; повторно — только изменившиеся помещения), пошаговый прогресс с отменой
/// (чанками через ExternalEvent, UI не зависает), журнал по завершении/отмене (п. 3.11).
/// </summary>
public class ResultsService
{
    private const int ChunkSize = 15;

    private readonly HeatLossProfile _profile;
    private readonly SessionLog _log;
    private readonly RevitActionRunner _runner;
    private readonly HeatLossAnalyzer _analyzer;

    /// <summary>Кэш по Room.UniqueId; ревизия включает тепловые входы и 3D-геометрию обеих сторон границ.</summary>
    private readonly Dictionary<string, CachedRoom> _cache = new Dictionary<string, CachedRoom>(StringComparer.OrdinalIgnoreCase);

    private sealed class CachedRoom
    {
        public string Hash;
        public HeatLossAnalyzer.RoomResult Result;
    }

    private HeatLossAnalyzer.AnalysisContext _ctx;
    private ThermalBoundaryExtractor _geometryExtractor;
    private Autodesk.Revit.ApplicationServices.Application _observedApplication;
    private bool _modelChanged;
    private Queue<Space> _queue;
    private readonly List<HeatLossAnalyzer.RoomResult> _runResults = new List<HeatLossAnalyzer.RoomResult>();
    private readonly HashSet<string> _runCacheKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private AnalysisScope _scope;
    private ResultsViewModel _vm;
    private int _total;
    private int _processed;
    private double _roomMsSum;
    private bool _cancelled;
    private readonly HeatLossIntegratedCalculator _calculator = new HeatLossIntegratedCalculator();
    private HeatLossResult _lastLosses;
    private HeatLossIntegratedResult _lastIntegrated;
    private HeatLossReportSnapshot _lastReport;
    private readonly HeatLossWriteService _writeService;
    private CancellationTokenSource _exportCancellation;

    public ResultsService(HeatLossProfile profile, SessionLog log, RevitActionRunner runner)
    {
        _profile = profile;
        _log = log;
        _runner = runner;
        _analyzer = new HeatLossAnalyzer(profile, log);
        _writeService = new HeatLossWriteService(profile, log);
    }

    /// <summary>Помещения без пространств — в проблемные (пометка, не блокировка, ТЗ п. 3.2.7).</summary>
    private List<ProblemItem> _noSpaceProblems = new List<ProblemItem>();

    /// <summary>Единственная кнопка расчёта (ТЗ п. 3.10.3). Область: вся модель / этаж / выделенные в модели пространства.</summary>
    public void Calculate(UIApplication ui, ResultsViewModel vm)
    {
        InvalidateCurrentResult(vm);
        vm.SetBusy(true);
        vm.StartProgress(1, Loc.Get("Heat_ModelRead"));
        _cancelled = false;
        try { _ctx = _analyzer.Prepare(ui, collectSegments: false); }
        catch (Exception ex) { vm.ApplyBlocked(ex.Message); vm.SetBusy(false); return; }
        if (_cancelled || vm.CancelRequested)
        {
            vm.ApplyCancelled();
            vm.SetBusy(false);
            return;
        }
        if (_ctx.Blocked)
        {
            vm.ApplyBlocked(_ctx.BlockReason);
            vm.SetBusy(false);
            return;
        }

        _noSpaceProblems = _ctx.Rooms
            .Where(r => !ctxHasSpace(r) && !ExcludedRoom(_ctx, r))
            .Select(r => new ProblemItem
            {
                Kind = ProblemKind.NoSpace,
                Message = Loc.Get("Heat_RoomWithoutSpace") + (r.Number ?? "?") + " «" + (r.Name ?? "") + "»",
                ElementId = r.UniqueId,
                RoomNumber = r.Number ?? "",
            })
            .ToList();

        _scope = vm.CaptureScope();
        if (_scope.Kind == AnalysisScopeKind.SingleSpace)
        {
            _scope.SpaceIds = ui.ActiveUIDocument.Selection.GetElementIds()
                .Select(id => ui.ActiveUIDocument.Document.GetElement(id))
                .OfType<Space>()
                .Select(s => s.UniqueId)
                .ToList();
            if (_scope.SpaceIds.Count == 0)
            {
                vm.ApplyBlocked(Loc.Get("Heat_NoSelectedSpaces"));
                vm.SetBusy(false);
                return;
            }

            _scope.SpaceCount = _scope.SpaceIds.Count;
        }

        var rooms = SpacesInScope(_ctx, _scope).ToList();
        if (_scope.Kind != AnalysisScopeKind.SingleSpace)
            _scope.SpaceCount = rooms.Count;
        if (rooms.Count == 0)
        {
            vm.ApplyBlocked(Loc.Get("Heat_NoSpacesInScope"));
            vm.SetBusy(false);
            return;
        }

        _vm = vm;
        _modelChanged = false;
        StopObserving();
        _observedApplication = ui.Application;
        _observedApplication.DocumentChanged += OnModelChanged;
        vm.StartProgress(1, "Подготовка 3D-оболочки");
        Schedule(PrepareGeometry);
    }

    private void Schedule(Action<UIApplication> next)
    {
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background,
            new Action(() => _runner.RunForDocument(_ctx.HostDoc, ui =>
            {
                try { next(ui); } catch (Exception ex) { AbortGeometry(ex.Message); }
            }, () => AbortGeometry("Активный документ изменился."))));
    }

    private void OnModelChanged(object sender, Autodesk.Revit.DB.Events.DocumentChangedEventArgs args)
    {
        var document = args.GetDocument();
        if (_ctx?.HostDoc?.Equals(document) == true || _ctx?.Ar?.Doc?.Equals(document) == true)
        {
            _modelChanged = true;
            _cancelled = true;
        }
    }

    private void StopObserving()
    {
        if (_observedApplication == null) return;
        _observedApplication.DocumentChanged -= OnModelChanged;
        _observedApplication = null;
    }

    private void PrepareGeometry(UIApplication ui)
    {
        if (_cancelled || _vm.CancelRequested) { AbortGeometry(null); return; }
        try
        {
            _geometryExtractor = new ThermalBoundaryExtractor(_profile, _log);
            _geometryExtractor.BeginCollect(_ctx.HostDoc, _ctx.Ar);
            _vm.StartProgress(Math.Max(1, _geometryExtractor.PreparationTotal), "Построение 3D-оболочек");
            Schedule(PrepareGeometryChunk);
        }
        catch (Exception ex) { AbortGeometry(ex.Message); }
    }

    private void PrepareGeometryChunk(UIApplication ui)
    {
        if (_cancelled || _vm.CancelRequested) { AbortGeometry(null); return; }
        var more = _geometryExtractor.PrepareNextSpace();
        _vm.ReportProgress(_geometryExtractor.PreparedSpaces, Math.Max(1, _geometryExtractor.PreparationTotal),
            "", "", 0, 0, "Построение 3D-оболочек");
        if (more) { Schedule(PrepareGeometryChunk); return; }
        _geometryExtractor.FinishPreparation();
        _vm.StartProgress(Math.Max(1, _geometryExtractor.TotalSpaces), "Извлечение 3D-границ");
        Schedule(ProcessGeometryChunk);
    }

    private void ProcessGeometryChunk(UIApplication ui)
    {
        if (_cancelled || _vm.CancelRequested) { AbortGeometry(null); return; }
        try
        {
            var more = _geometryExtractor.ProcessNextSpace();
            _vm.ReportProgress(_geometryExtractor.ProcessedSpaces, Math.Max(1, _geometryExtractor.TotalSpaces),
                "", "", 0, 0, "Извлечение 3D-границ");
            if (more) { Schedule(ProcessGeometryChunk); return; }
            _analyzer.ApplyCollection(_ctx, _geometryExtractor.FinishCollect());
            _geometryExtractor = null;
            StartCalculation();
        }
        catch (Exception ex) { AbortGeometry(ex.Message); }
    }

    private void AbortGeometry(string error)
    {
        _geometryExtractor?.Dispose();
        _geometryExtractor = null;
        StopObserving();
        foreach (var key in _runCacheKeys) _cache.Remove(key);
        _runCacheKeys.Clear();
        _runResults.Clear();
        if (_modelChanged) error = "Модель изменилась во время анализа. Повторите расчёт.";
        InvalidateCurrentResult(_vm);
        if (string.IsNullOrEmpty(error)) _vm.ApplyCancelled();
        else _vm.ApplyBlocked(error);
        _vm.SetBusy(false);
    }

    private void StartCalculation()
    {
        var vm = _vm;
        var rooms = SpacesInScope(_ctx, _scope).ToList();
        var version = GlobalVersion();
        var pending = rooms.Where(r => HashChanged(r, version)).ToList();
        if (pending.Count == 0 && _cache.Count > 0)
        {
            var snapshot = FinishSnapshot();
            AttachLosses(snapshot, vm);
            _lastSnapshot = snapshot;
            vm.ApplySnapshot(snapshot, _lastReport);
            vm.SetJournalNote(Loc.Get("Heat_NoChangesTableActual"));
            StopObserving();
            vm.SetBusy(false);
            return;
        }

        _vm = vm;
        _queue = new Queue<Space>(pending);
        _runResults.Clear();
        _runCacheKeys.Clear();
        _total = pending.Count;
        _processed = 0;
        _roomMsSum = 0.0;
        _cancelled = false;
        vm.StartProgress(_total, Loc.Get("Heat_GeometryCollection"));
        Schedule(ProcessChunk);
    }

    /// <summary>Отмена (ТЗ п. 3.10.6): частичные результаты отбрасываются, журнал — частично + факт отмены.</summary>
    public void Cancel(ResultsViewModel vm)
    {
        if (_exportCancellation != null)
        {
            _exportCancellation.Cancel();
            return;
        }
        _cancelled = true;
        _queue = new Queue<Space>();
        InvalidateCurrentResult(vm);
    }

    /// <summary>Обновить статусы проблемных элементов (ТЗ п. 3.10.8).</summary>
    public void RefreshProblems(UIApplication ui, ResultsViewModel vm)
    {
        var ctx = _analyzer.Prepare(ui);
        if (ctx.Blocked)
            return;

        foreach (var problem in vm.Problems)
        {
            if (problem.Resolved)
                continue;

            switch (problem.Kind)
            {
                case ProblemKind.NoSpace:
                    problem.Resolved = ctx.RoomToSpace.ContainsKey(problem.ElementId ?? "");
                    break;
                case ProblemKind.NoTemperature:
                    if (ctx.RoomToSpace.TryGetValue(problem.ElementId ?? "", out var space)
                        && ctx.Temperatures.TryGetValue(space.UniqueId, out var temp))
                        problem.Resolved = temp.HasValue;
                    break;
            }
        }

        vm.RefreshSummary();
    }

    /// <summary>«Показать в Revit»: выделение и зум к элементу (ТЗ п. 3.10.8).</summary>
    public void ShowElement(UIApplication ui, string uniqueId)
    {
        if (string.IsNullOrEmpty(uniqueId))
            return;

        var element = ui.ActiveUIDocument?.Document.GetElement(uniqueId);
        if (element != null)
        {
            ui.ActiveUIDocument.Selection.SetElementIds(new List<ElementId> { element.Id });
            ui.ActiveUIDocument.ShowElements(element);
            return;
        }

        var document = ui.ActiveUIDocument?.Document;
        if (document == null)
            return;
        var links = new FilteredElementCollector(document).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>();
        var hasUnavailableLink = false;
        foreach (var link in links)
        {
            var linkedDocument = link.GetLinkDocument();
            if (linkedDocument == null)
            {
                hasUnavailableLink = true;
                continue;
            }
            if (linkedDocument.GetElement(uniqueId) == null)
                continue;
            ui.ActiveUIDocument.Selection.SetElementIds(new List<ElementId> { link.Id });
            ui.ActiveUIDocument.ShowElements(link);
            _log.Warn(Loc.Get("Heat_LinkElementSelected") + linkedDocument.Title + " / " + link.Name + " / " + uniqueId);
            return;
        }
        if (hasUnavailableLink)
            _log.Warn(Loc.Get("Dimension_UnloadedLink") + ": " + uniqueId);
        else
            _log.Warn(Loc.Get("Clash_ElementNotInActiveDoc") + " " + uniqueId);
    }

    private void ProcessChunk(UIApplication ui)
    {
        var vm = _vm;
        var processedInChunk = 0;
        while (_queue.Count > 0 && processedInChunk < ChunkSize && !_cancelled)
        {
            var room = _queue.Dequeue();
            var watch = Stopwatch.StartNew();
            var result = _analyzer.AnalyzeSpace3D(_ctx, room);
            watch.Stop();

            var key = SpaceKey(room);
            _cache[key] = new CachedRoom { Hash = CurrentHash(room, GlobalVersionCached()), Result = result };
            _runCacheKeys.Add(key);
            _runResults.Add(result);

            _processed++;
            _roomMsSum += watch.Elapsed.TotalMilliseconds;
            var avgMinutes = _roomMsSum / _processed / 1000.0 / 60.0;
            vm.ReportProgress(_processed, _total, room.Number ?? "", room.Name ?? "",
                result.Segments.Count, avgMinutes, Loc.Get("Heat_ClassificationAndOrientation"));
            processedInChunk++;
        }

        if (_cancelled)
        {
            foreach (var key in _runCacheKeys)
                _cache.Remove(key);
            _runCacheKeys.Clear();
            _runResults.Clear();
            _log.Warn(Loc.Get("Heat_CalcCancelledAt") + _processed + Loc.Get("Common_Of") + _total + Loc.Get("Heat_RoomsSuffix"));
            WriteJournal(null, cancelled: true);
            StopObserving();
            if (_modelChanged) vm.ApplyBlocked("Модель изменилась во время анализа. Повторите расчёт.");
            else vm.ApplyCancelled();
            vm.SetBusy(false);
            return;
        }

        if (_queue.Count > 0)
        {
            Schedule(ProcessChunk); // следующая порция — pump Revit обрабатывает, UI не зависает
            return;
        }

        var snapshot = FinishSnapshot();
        AttachLosses(snapshot, vm);
        vm.ApplySnapshot(snapshot, _lastReport);
        vm.SetBusy(false);
        _lastSnapshot = snapshot;
        SnapshotStore.Save(snapshot);
        WriteJournal(snapshot, cancelled: false);
        StopObserving();
    }

    /// <summary>Сквозной расчёт по физическим границам, Г.7 и подтверждённым воздушным входам.</summary>
    private void AttachLosses(AnalysisSnapshot snapshot, ResultsViewModel vm)
    {
        _lastLosses = null;
        _lastIntegrated = null;
        var roomInputs = RoomsExplication();
        try
        {
            var profileRevision = _profile.GetRevision();
            var geometryRevision = HeatLossIntegratedInputFactory.CreateGeometryRevision(snapshot);
            var air = HeatLossIntegratedInputFactory.CreateAirInput(roomInputs, geometryRevision,
                _ctx?.HostDoc?.ProjectInformation?.UniqueId, _ctx?.HostDoc?.Title, _profile.DesignTOut,
                profileRevision, _profile.Mapping.TemperatureParam, _profile.Mapping.VentilationParam, _profile.InfiltrationNotApplicableReason, _profile.ClimateSource, _profile.DesignWindSpeed);
            HeatLossIntegratedInputFactory.AddModelInfiltrationPaths(air, snapshot);
            var input = HeatLossIntegratedInputFactory.Create(new HeatLossInput
            {
                GeometryRows = snapshot.PhysicalRows.Count > 0 ? snapshot.PhysicalRows : snapshot.Rows,
                Rooms = roomInputs,
            }, ThermalProperties(profileRevision),
                _profile.DesignTOut.HasValue ? _profile.ClimateSource : null,
                _profile.DesignTOut.HasValue ? profileRevision : null, _profile.DesignTOut, geometryRevision, air);
            input.Ground = GroundAutomaticInputFactory.Create(snapshot, input.Transmission);
            var supplementalProvided = _profile.AirInput != null || (_profile.GroundInputs?.Count ?? 0) > 0;
            if (supplementalProvided && _profile.SupplementalGeometryRevision != geometryRevision)
            {
                input.AdapterProblems.Add(new HeatingDesignProblem
                {
                    Code = "SupplementalGeometryChanged",
                    Message = "Дополнительные исходные данные относятся к другой ревизии. Повторно выгрузите шаблон.",
                    IsBlocking = true,
                });
            }
            else if (supplementalProvided)
            {
                if (_profile.AirInput != null)
                {
                    var previous = _profile.AirInput.Zones.ToDictionary(zone => zone.ZoneId, StringComparer.Ordinal);
                    if (air.Zones.Any(zone => !previous.TryGetValue(zone.ZoneId, out var savedZone)
                        || NPlugin.Core.Json.Serialize(savedZone.ModelAirflow) != NPlugin.Core.Json.Serialize(zone.ModelAirflow))
                        || previous.Count != air.Zones.Count)
                    {
                        input.AdapterProblems.Add(new HeatingDesignProblem
                        {
                            Code = "ModelAirflowChanged",
                            Message = "Расходы воздуха в модели изменились. Проверьте актуальные черновики и сохраните их повторно.",
                            IsBlocking = true,
                        });
                    }
                    else input.Air = _profile.AirInput;
                }
                var overrides = _profile.GroundInputs ?? new List<GroundConstructionInput>();
                var overriddenIds = new HashSet<string>(overrides.Select(item => item.BoundaryId), StringComparer.Ordinal);
                input.Ground = input.Ground.Where(item => !overriddenIds.Contains(item.BoundaryId)).Concat(overrides).ToList();
            }
            input.AdapterProblems.AddRange(HeatLossIntegratedInputFactory.ValidatePhysicalCoverage(snapshot, roomInputs));
            vm.SetCalculationInput(input);
            _lastIntegrated = _calculator.Calculate(input);
            _lastLosses = HeatLossIntegratedCalculator.ToLegacyResult(_lastIntegrated);
            if (_lastLosses.Errors.Count > 0)
            {
                foreach (var error in _lastLosses.Errors)
                {
                    ((List<ProblemItem>)snapshot.Problems).Add(new ProblemItem
                    {
                        Kind = ProblemKind.Other,
                        Message = error.Code + ": " + error.Message,
                        ElementId = error.ZoneId,
                        RoomNumber = error.ZoneId,
                    });
                }
                snapshot.Summary.HasErrors = true;
                snapshot.Summary.ProblemsCount = snapshot.Problems.Count(problem => !problem.Resolved);
            }
            if (!_lastLosses.HasCalculation)
                return;
            var totalW = _lastLosses.LossesBySpace.Sum(kv => kv.Value);
            snapshot.Summary.LossesTotalKw = totalW / 1000.0;
            snapshot.Summary.LossesUsedDefaults = false;
        }
        catch (Exception ex)
        {
            _log.Warn(Loc.Get("Heat_ThermalCalcFailed") + ex.Message);
            snapshot.Summary.HasErrors = true;
            ((List<ProblemItem>)snapshot.Problems).Add(new ProblemItem
            {
                Kind = ProblemKind.Other,
                Message = Loc.Get("Heat_ThermalCalcFailed") + ex.Message,
            });
            snapshot.Summary.ProblemsCount = snapshot.Problems.Count(problem => !problem.Resolved);
        }
        finally
        {
            _lastReport = CreateReport(snapshot, _lastLosses, roomInputs, _lastIntegrated);
        }
    }

    private HeatLossReportSnapshot CreateReport(
        AnalysisSnapshot snapshot,
        HeatLossResult losses,
        IReadOnlyList<RoomExplication> rooms,
        HeatLossIntegratedResult integrated = null)
    {
        var profileRevision = _profile.GetRevision();
        var metadata = new HeatLossReportMetadata
        {
            OutdoorTemperatureC = _profile.DesignTOut,
            ClimateSource = _profile.DesignTOut.HasValue ? _profile.ClimateSource : null,
            ClimateRevision = _profile.DesignTOut.HasValue ? profileRevision : null,
            DeltaThresholdK = _profile.DeltaThreshold,
            DocumentUniqueId = _ctx?.HostDoc?.ProjectInformation?.UniqueId,
            ModelRevision = _globalVersion,
            ProfileRevision = profileRevision,
            ThermalTypes = (_profile.TypeThermal ?? new Dictionary<string, TypeThermalProps>()).OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new HeatLossThermalTypeReport
            {
                TypeCode = pair.Key,
                ResistanceM2KW = pair.Value.R,
                PositionCoefficient = pair.Value.N,
                DoorAllowanceKey = pair.Value.Door,
                Source = "HeatLossProfile.TypeThermal",
                Revision = profileRevision,
                IsConfirmed = true,
            }).ToList(),
        };
        return HeatLossReportFactory.Create(snapshot, losses, rooms, metadata, integrated);
    }

    private void InvalidateCurrentResult(ResultsViewModel vm)
    {
        _lastSnapshot = null;
        _lastLosses = null;
        _lastIntegrated = null;
        _lastReport = null;
        vm.InvalidateResults();
    }

    private IReadOnlyList<ThermalPropertySet> ThermalProperties(string profileRevision)
    {
        var approved = new HashSet<string>(_profile.ConstructionTypes.Where(type => type.Approved)
            .Select(type => type.Code), StringComparer.Ordinal);
        return (_profile.TypeThermal ?? new Dictionary<string, TypeThermalProps>())
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new ThermalPropertySet
            {
                PropertySetId = pair.Key,
                ConstructionTypeKey = pair.Key,
                ResistanceM2KW = pair.Value.R,
                Source = "HeatLossProfile.TypeThermal",
                Revision = profileRevision,
                IsConfirmed = approved.Contains(pair.Key),
            }).ToList();
    }

    /// <summary>Экспликация по SpaceId; номер остаётся только отображаемым атрибутом.</summary>
    private List<RoomExplication> RoomsExplication()
    {
        var list = new List<RoomExplication>();
        foreach (var space in SpacesInScope(_ctx, _scope))
        {
            _ctx.SpaceToRoom.TryGetValue(space.UniqueId, out var room);
            var decisionKey = SpacePreparationAdapter.DecisionKey(_ctx.HostDoc, space);
            var temp = _ctx.Temperatures.TryGetValue(space.UniqueId, out var value) ? value : null;
            double? ventilation = null;
            var ventilationParameter = space.LookupParameter(_profile.Mapping.VentilationParam);
            if (ventilationParameter != null && ParamValue.TryReadDouble(ventilationParameter, SpecTypeId.AirFlow, out var readVentilation))
                ventilation = readVentilation;
            list.Add(new RoomExplication
            {
                SpaceId = space.UniqueId,
                Number = space.Number ?? string.Empty,
                Name = space.Name ?? string.Empty,
                LevelName = _ctx.HostDoc.GetElement(space.LevelId) is Level lvl ? lvl.Name : string.Empty,
                Temperature = temp,
                BindingStatus = room == null ? "RequiresReview" : null,
                DecisionKey = decisionKey,
                Decision = _profile.DecisionFor(decisionKey),
                RequiresBindingReview = room == null,
                SpaceArea = space.Area * 0.09290304,
                RoomArea = space.Area * 0.09290304,
                Volume = space.Volume * 0.028316846592,
                Ventilation = ventilation ?? 0.0,
                ModelAirflow = ReadModelAirflow(space),
                IsVentilationConfirmed = ventilation.HasValue,
                VentilationSource = ventilation.HasValue ? "Space." + _profile.Mapping.VentilationParam : null,
                VentilationRevision = ventilation.HasValue ? "model:" + space.UniqueId : null,
            });
        }
        return list;
    }

    internal static ModelAirflowSnapshot ReadModelAirflow(Space space)
    {
        double? Read(BuiltInParameter id)
        {
            var parameter = space.get_Parameter(id);
            return parameter != null && ParamValue.TryReadDouble(parameter, SpecTypeId.AirFlow, out var value) && value >= 0 ? value : (double?)null;
        }
        return new ModelAirflowSnapshot
        {
            ActualSupplyM3PerHour = Read(BuiltInParameter.ROOM_ACTUAL_SUPPLY_AIRFLOW_PARAM),
            ActualExhaustM3PerHour = Read(BuiltInParameter.ROOM_ACTUAL_EXHAUST_AIRFLOW_PARAM),
            ActualReturnM3PerHour = Read(BuiltInParameter.ROOM_ACTUAL_RETURN_AIRFLOW_PARAM),
            SpecifiedSupplyM3PerHour = Read(BuiltInParameter.ROOM_DESIGN_SUPPLY_AIRFLOW_PARAM),
            SpecifiedExhaustM3PerHour = Read(BuiltInParameter.ROOM_DESIGN_EXHAUST_AIRFLOW_PARAM),
            SpecifiedReturnM3PerHour = Read(BuiltInParameter.ROOM_DESIGN_RETURN_AIRFLOW_PARAM),
            RequiredOutdoorM3PerHour = Read(BuiltInParameter.ROOM_OUTDOOR_AIRFLOW_PARAM),
        };
    }
    private AnalysisSnapshot _lastSnapshot;

    /// <summary>Восстановление сохранённого расчёта при открытии окна (вкладки не менялись — расчёт прежний).</summary>
    public void LoadPersisted(ResultsViewModel vm)
    {
        var snapshot = SnapshotStore.Load();
        if (snapshot == null || snapshot.Rows.Count == 0)
            return;

        _lastSnapshot = snapshot;
        _lastReport = CreateReport(snapshot, new HeatLossResult(), new List<RoomExplication>());
        _lastReport.PreliminaryReason = Loc.Get("Heat_PersistedSnapshotPreliminary");
        if (snapshot.Summary.LossesTotalKw.HasValue)
            _lastReport.Building.TotalDesignLoadW = snapshot.Summary.LossesTotalKw.Value * 1000.0;
        vm.ApplySnapshot(snapshot, _lastReport);
        vm.SetJournalNote(Loc.Get("Heat_SnapshotLoaded") + snapshot.CreatedUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm")
                          + Loc.Get("Heat_SaveCloseHint"));
    }

    /// <summary>Явное сохранение результата («Сохранить и закрыть»).</summary>
    public void SaveCurrent(ResultsViewModel vm)
    {
        if (_lastSnapshot == null || _lastSnapshot.Rows.Count == 0)
        {
            vm.SetJournalNote(Loc.Get("Heat_NothingToSave"));
            return;
        }

        SnapshotStore.Save(_lastSnapshot);
        vm.SetJournalNote(Loc.Get("Heat_ResultSavedOpenParen") + _lastSnapshot.CreatedUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm") + ").");
    }

    public async void ExportExcel(UIApplication ui, ResultsViewModel vm)
    {
        if (_lastReport == null)
        {
            vm.SetJournalNote(Loc.Get("Heat_ExportEmptyTable"));
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "Excel (*.xlsx)|*.xlsx",
            FileName = "теплопотери_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm") + ".xlsx",
        };
        if (dialog.ShowDialog() != true)
            return;

        var report = _lastReport;
        _exportCancellation = new CancellationTokenSource();
        var cancellationToken = _exportCancellation.Token;
        vm.SetBusy(true);
        vm.StartExportProgress(report.PhysicalBoundaries?.Count > 0 ? 8 : 7);
        try
        {
            IProgress<string> progress = new Progress<string>(vm.ReportExportProgress);
            var files = await Task.Run(() =>
            {
                HeatLossWorkbookExporter.Export(report, dialog.FileName, cancellationToken, progress);
                cancellationToken.ThrowIfCancellationRequested();
                return HeatLossReportSerializer.WriteMachineSnapshot(report, dialog.FileName);
            }, cancellationToken);
            vm.ApplyExportCompleted();
            vm.SetJournalNote(Loc.Get("Heat_ExportCompleted") + dialog.FileName + "; " + string.Join("; ", files));
            if (System.Windows.MessageBox.Show(Loc.Get("Export_SuccessOpenQuestion"), Loc.Get("Title_HeatLoss"),
                    System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Information)
                == System.Windows.MessageBoxResult.Yes)
            {
                System.Diagnostics.Process.Start(dialog.FileName);
            }
        }
        catch (OperationCanceledException)
        {
            vm.ApplyExportCancelled();
            vm.SetJournalNote(Loc.Get("Heat_ExportCancelled"));
        }
        catch (Exception ex)
        {
            _log.Warn(Loc.Get("Error_ExcelExportFailed") + ex.Message);
            vm.ApplyExportCancelled();
            vm.SetJournalNote(Loc.Get("Error_ExportFailed") + ex.Message);
        }
        finally
        {
            _exportCancellation.Dispose();
            _exportCancellation = null;
            vm.SetBusy(false);
        }
    }

    private bool CheckWriteGeometry(UIApplication ui, ResultsViewModel vm)
    {
        if (_lastReport?.Status != HeatLossReportStatus.Verified)
            return true; // the normal write planner explains a preliminary report
        try
        {
            var context = _analyzer.Prepare(ui);
            if (!context.Blocked && _scope != null)
            {
                var spaces = SpacesInScope(context, _scope).ToList();
                var snapshot = _analyzer.Finalize(context, _scope, spaces.Select(space => _analyzer.AnalyzeSpace3D(context, space)).ToList());
                if (string.Equals(_lastReport.GeometryRevision, HeatLossIntegratedInputFactory.CreateGeometryRevision(snapshot), StringComparison.Ordinal))
                    return true;
            }
        }
        catch (Exception ex)
        {
            _log.Warn("Повторная проверка геометрии: " + ex.Message);
        }
        InvalidateCurrentResult(vm);
        vm.SetJournalNote("Геометрия изменилась или не доступна. Перед записью повторите расчёт.");
        return false;
    }

    public void PreviewWrite(UIApplication ui, ResultsViewModel vm)
    {
        if (_lastReport == null)
        {
            vm.SetJournalNote(Loc.Get("Heat_WriteNoReport"));
            return;
        }
        if (!CheckWriteGeometry(ui, vm)) return;
        var preview = _writeService.Preview(ui, _lastReport);
        vm.SetJournalNote(Loc.Get("Heat_WritePreviewReady"));
        System.Windows.MessageBox.Show(_writeService.FormatPreview(preview), Loc.Get("Heat_WritePreviewTitle"),
            System.Windows.MessageBoxButton.OK, preview.CanApply ? System.Windows.MessageBoxImage.Information : System.Windows.MessageBoxImage.Warning);
    }

    public void WriteHeatingLoads(UIApplication ui, ResultsViewModel vm)
    {
        if (_lastReport == null)
        {
            vm.SetJournalNote(Loc.Get("Heat_WriteNoReport"));
            return;
        }
        if (!CheckWriteGeometry(ui, vm)) return;
        var preview = _writeService.Preview(ui, _lastReport);
        if (!preview.CanApply)
        {
            vm.SetJournalNote(Loc.Get("Heat_WriteBlocked"));
            System.Windows.MessageBox.Show(_writeService.FormatPreview(preview), Loc.Get("Heat_WritePreviewTitle"),
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            return;
        }
        var confirmation = _writeService.FormatPreview(preview) + Environment.NewLine + Loc.Get("Heat_WriteConfirm");
        if (System.Windows.MessageBox.Show(confirmation, Loc.Get("Heat_WritePreviewTitle"), System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning) != System.Windows.MessageBoxResult.Yes)
            return;

        vm.SetBusy(true);
        try
        {
            var result = _writeService.Apply(ui, _lastReport);
            vm.SetJournalNote((result.Applied ? Loc.Get("Heat_WriteSuccess") : Loc.Get("Heat_WriteBlocked")) + result.Message);
        }
        finally
        {
            vm.SetBusy(false);
        }
    }

    private AnalysisSnapshot FinishSnapshot()
    {
        var results = _scope == null
            ? _runResults
            : SpacesInScope(_ctx, _scope)
                .Select(r => _cache.TryGetValue(SpaceKey(r), out var cached) ? cached.Result : null)
                .Where(r => r != null)
                .ToList();
        var snapshot = _analyzer.Finalize(_ctx, _scope, results);
        var scopeRoomIds = new HashSet<string>(_ctx.Rooms.Where(room => _scope.Kind == AnalysisScopeKind.WholeModel
            || _scope.Kind == AnalysisScopeKind.Level && _ctx.Ar.Doc.GetElement(room.LevelId) is Level level && level.Name == _scope.LevelName)
            .Select(room => room.UniqueId), StringComparer.OrdinalIgnoreCase);
        ((List<ProblemItem>)snapshot.Problems).AddRange(_noSpaceProblems.Where(p => scopeRoomIds.Contains(p.ElementId)));

        // Пространства ОВиК без помещения АР (П5) + проблемы границ — по области.
        // SpaceToRoom: ключ — UniqueId пространства, значение — помещение.
        var pairedSpaceIds = new HashSet<string>(_ctx.SpaceToRoom.Keys, StringComparer.OrdinalIgnoreCase);
        foreach (var space in SpatialCollector.Spaces(_ctx.HostDoc))
        {
            var decision = _profile.DecisionFor(SpacePreparationAdapter.DecisionKey(_ctx.HostDoc, space));
            if (decision.IsConfirmed || pairedSpaceIds.Contains(space.UniqueId))
                continue;
            if (!SpaceInScope(_ctx, _scope, space))
                continue;
            ((List<ProblemItem>)snapshot.Problems).Add(new ProblemItem
            {
                Kind = ProblemKind.NoArRoom,
                Message = Loc.Get("Heat_SpaceNoArRoom") + (space.Number ?? "?") + " «" + (space.Name ?? "") + Loc.Get("Heat_NotIncludedInCalc"),
                ElementId = space.UniqueId,
                ZoneId = space.UniqueId,
                RoomNumber = space.Number ?? "",
            });
        }

        foreach (var space in SpacesInScope(_ctx, _scope))
        {
            var decision = _profile.DecisionFor(SpacePreparationAdapter.DecisionKey(_ctx.HostDoc, space));
            if (decision.Kind != HeatLossZoneDecisionKind.Excluded || !decision.IsConfirmed) continue;
            foreach (var problem in snapshot.Problems.Where(problem => problem.ZoneId == space.UniqueId))
                problem.Resolved = true;
        }
        foreach (var room in _ctx.Rooms.Where(room => scopeRoomIds.Contains(room.UniqueId) && ExcludedRoom(_ctx, room)))
        {
            var decision = _profile.DecisionFor(SpacePreparationAdapter.DecisionKey(_ctx.Ar.Doc, room, _ctx.Ar.Link?.UniqueId ?? ""));
            ((List<ProblemItem>)snapshot.Problems).Add(new ProblemItem
            {
                Kind = ProblemKind.Other, ElementId = room.UniqueId, RoomNumber = room.Number,
                Message = "Помещение АР исключено: " + decision.Reason, Resolved = true,
            });
        }
        snapshot.Summary.ProblemsCount = snapshot.Problems.Count(p => !p.Resolved);
        snapshot.Summary.HasErrors = snapshot.Problems.Any(problem => !problem.Resolved &&
            (problem.Kind == ProblemKind.NoSpace || problem.Kind == ProblemKind.NoArRoom ||
             problem.Kind == ProblemKind.NorthMissing || problem.Kind == ProblemKind.Unclassified || problem.Kind == ProblemKind.NoBoundary));
        return snapshot;
    }

    private static bool SpaceInScope(HeatLossAnalyzer.AnalysisContext ctx, AnalysisScope scope, Space space)
    {
        switch (scope.Kind)
        {
            case AnalysisScopeKind.SingleSpace:
                return scope.SpaceIds != null && scope.SpaceIds.Contains(space.UniqueId);
            case AnalysisScopeKind.Level:
                return ctx.HostDoc.GetElement(space.LevelId) is Level level && level.Name == scope.LevelName;
            default:
                return true;
        }
    }

    private bool ExcludedRoom(HeatLossAnalyzer.AnalysisContext ctx, Room room)
    {
        var decision = _profile.DecisionFor(SpacePreparationAdapter.DecisionKey(ctx.Ar.Doc, room, ctx.Ar.Link?.UniqueId ?? ""));
        return decision.Kind == HeatLossZoneDecisionKind.Excluded && decision.IsConfirmed;
    }

    private bool ctxHasSpace(Room room) => _ctx.RoomToSpace.ContainsKey(room.UniqueId);

    /// <summary>Заполнить списки уровней и пространств для выбора области (предпросмотр состава, ТЗ п. 3.10.1–3.10.2).</summary>
    public void LoadScopeOptions(UIApplication ui, ResultsViewModel vm)
    {
        var ctx = _analyzer.Prepare(ui, collectSegments: false);
        if (ctx.Blocked)
            return;

        // Уровни — только те, где есть пространства (счётчик — число пространств уровня).
        var levels = SpatialCollector.Spaces(ctx.HostDoc)
            .GroupBy(s => s.LevelId)
            .Select(g => new ScopeLevelOption
            {
                Name = ctx.HostDoc.GetElement(g.Key) is Level level ? level.Name : "?",
                SpaceCount = g.Count(),
            })
            .OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var spaces = SpatialCollector.Spaces(ctx.HostDoc)
            .Select(space => new ScopeSpaceOption
            {
                Id = space.UniqueId,
                Label = "№" + (space.Number ?? "?") + " «" + (space.Name ?? "") + "»",
            })
            .OrderBy(s => s.Label, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (levels.Count == 0)
            _log.Warn(Loc.Get("Heat_EmptyLevelScope") + ctx.Rooms.Count
                      + Loc.Get("Heat_RoomSpacePairsSuffix") + ctx.RoomToSpace.Count
                      + Loc.Get("Heat_SpacesInHostSuffix") + SpatialCollector.Spaces(ctx.HostDoc).Count);

        vm.SetScopeOptions(levels, spaces);
    }

    private IEnumerable<Space> SpacesInScope(HeatLossAnalyzer.AnalysisContext ctx, AnalysisScope scope)
    {
        return SpatialCollector.Spaces(ctx.HostDoc).Where(space => SpaceInScope(ctx, scope, space));
    }

    private static string SpaceKey(Space space) => space.UniqueId;
    private string _globalVersion;

    private string GlobalVersion()
    {
        string buildStamp;
        try
        {
            // Время записи dll — меняется при каждой пересборке (версия сборки у installed-плагина всегда 1.0.0.0).
            buildStamp = System.IO.File.GetLastWriteTime(typeof(ResultsService).Assembly.Location).Ticks.ToString();
        }
        catch
        {
            buildStamp = typeof(ResultsService).Assembly.GetName().Version?.ToString() ?? "0";
        }

        _globalVersion = string.Join(";",
            buildStamp,
            _profile.Version,
            _profile.Mapping.TemperatureParam,
            _profile.Mapping.VentilationParam,
            _profile.DeltaThreshold,
            _profile.Dimensions,
            _profile.GroundEdition,
            _profile.North,
            _profile.Sectors.BaseAzimuth,
            _profile.GroundLevelOffset,
            _profile.DesignTOut?.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
            string.Join(",", (_profile.TypeThermal ?? new Dictionary<string, TypeThermalProps>()).OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => pair.Key + ":" + pair.Value.R.ToString("R", System.Globalization.CultureInfo.InvariantCulture))),
            string.Join(",", (_ctx?.Temperatures ?? new Dictionary<string, double?>()).OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => pair.Key + ":" + pair.Value?.ToString("R", System.Globalization.CultureInfo.InvariantCulture))),
            string.Join(",", _profile.ConstructionTypes.Select(t => t.Code + ":" + t.Approved + ":" + t.FamilyType + ":" + t.CategoryId)));
        return _globalVersion;
    }

    private string GlobalVersionCached() => _globalVersion ?? GlobalVersion();

    private bool HashChanged(Space room, string version)
    {
        return !_cache.TryGetValue(SpaceKey(room), out var cached) || cached.Hash != CurrentHash(room, version);
    }

    private string CurrentHash(Space room, string version)
    {
        var space = room;
        var temp = space != null && _ctx.Temperatures.TryGetValue(space.UniqueId, out var t) ? t : null;
        double? ventilation = null;
        var ventilationParameter = space?.LookupParameter(_profile.Mapping.VentilationParam);
        if (ventilationParameter != null && ParamValue.TryReadDouble(ventilationParameter, SpecTypeId.AirFlow, out var readVentilation))
            ventilation = readVentilation;
        var geometry = space == null
            ? ""
            : string.Join(",", _ctx.PhysicalBoundaries
                .Where(boundary => boundary.ZoneAId == space.UniqueId || boundary.ZoneBId == space.UniqueId)
                .OrderBy(boundary => boundary.PhysicalBoundaryId, StringComparer.Ordinal)
                .Select(boundary => boundary.PhysicalBoundaryId + ":" + boundary.GeometryRevision));
        return version + "|" + room.Number + "|" + room.Name + "|" + temp + "|"
            + ventilation?.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "|" + geometry;
    }

    private void WriteJournal(AnalysisSnapshot snapshot, bool cancelled)
    {
        try
        {
            var entry = new JournalEntry
            {
                StartedUtc = _log.StartedUtc,
                FinishedUtc = DateTime.UtcNow,
                Scope = _scope?.DisplayName ?? "—",
                SpacesTotal = snapshot?.Summary.SpacesTotal ?? _total,
                SpacesDone = snapshot?.Summary.SpacesDone ?? _processed,
                ConstructionsDone = snapshot?.Summary.ConstructionsDone ?? 0,
                WarningsCount = _log.Warnings.Count,
                Cancelled = cancelled,
            };
            entry.Mismatches.AddRange(_log.Mismatches);
            entry.Warnings.AddRange(_log.Warnings);
            entry.AppliedOperations.AddRange(_log.AppliedOperations);
            entry.Problems.AddRange(snapshot == null
                ? _log.Problems
                : snapshot.Problems.Select(p => "[" + p.Kind + "] " + p.Message));
            entry.Problems.AddRange(_log.Problems);

            var path = new JournalWriter().Write(entry, _profile.Journal, DateTime.Now);

            // Детализация теплового расчёта (расчётный модуль СП 50).
            if (_lastLosses != null && _lastLosses.HasCalculation)
            {
                try
                {
                    var sb = new StringBuilder();
                    sb.AppendLine();
                    sb.AppendLine(Loc.Get("Excel_HeatLossTitle") + (_profile.DesignTOut?.ToString() ?? "—") + " °C)");
                    foreach (var kv in _lastLosses.LossesByRoom.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                        sb.AppendLine(Loc.Get("Heat_RoomWord") + (string.IsNullOrEmpty(kv.Key) ? "?" : kv.Key) + ": " + Math.Round(kv.Value) + Loc.Get("Unit_WattSpaced"));
                    sb.AppendLine(Loc.Get("Calc_Smoke_Total") + Math.Round(_lastLosses.LossesByRoom.Sum(k => k.Value) / 1000.0, 3) + Loc.Get("Unit_KilowattSpaced"));
                    File.AppendAllText(path, sb.ToString(), Encoding.UTF8);
                }
                catch
                {
                    // приложение детализации к журналу не критично
                }
            }

            if (_profile.Journal.AutoOpen)
                JournalWriter.TryOpen(path);

            _vm?.SetJournalNote(Loc.Get("Heat_JournalPrefix") + path
                + (_lastLosses != null && _lastLosses.HasCalculation
                    ? Loc.Get("Heat_SumLossesSuffix") + Math.Round(_lastLosses.LossesByRoom.Sum(k => k.Value) / 1000.0, 2) + Loc.Get("Unit_KilowattSpaced")
                    : string.Empty));
        }
        catch (Exception ex)
        {
            _log.Warn(Loc.Get("Heat_CannotWriteJournal") + ex.Message);
            _vm?.SetJournalNote(Loc.Get("Heat_JournalNotWritten") + ex.Message);
        }
    }
}
