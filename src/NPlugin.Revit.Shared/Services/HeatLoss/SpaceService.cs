using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.UI;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Rules;
using NPlugin.Core.HeatLoss.Settings;
using NPlugin.Infrastructure;
using NPlugin.UI.ViewModels;
using NPlugin.UI.Views.HeatLoss;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Services;

/// <summary>Чтение Room/Space, диагностика и явно подтверждаемый план подготовки пространств.</summary>
public class SpaceService
{
    private const double MetersToFeet = 1.0 / 0.3048;
    private readonly HeatLossProfile _profile;
    private readonly SessionLog _log;
    private readonly RevitActionRunner _runner;

    public SpaceService(HeatLossProfile profile, SessionLog log, RevitActionRunner runner)
    {
        _profile = profile;
        _log = log;
        _runner = runner;
    }

    public static ArSource ResolveArSource(UIApplication ui, HeatLossProfile profile, Document hostDoc)
    {
        var ar = ArSource.Resolve(ui, profile.ModelPath, hostDoc, profile.ModelLinkInstanceId);
        if (ar?.Doc == null)
            return null;
        return ar;
    }

    /// <summary>Обновление экспликации — исключительно чтение модели; операции записи строятся отдельным планом.</summary>
    public void Sync(UIApplication ui, ExplicationViewModel vm)
    {
        var hostDoc = ui.ActiveUIDocument?.Document;
        var ar = hostDoc == null ? null : ResolveArSource(ui, _profile, hostDoc);
        if (ar == null)
        {
            vm.ApplySync(new ExplicationSyncResult
            {
                HasSpaces = false,
                ModelFound = false,
                ModelLabel = Loc.Get("Heat_ModelNotFoundLower"),
                Status = Loc.Get("Heat_SelectArModelHint"),
            });
            return;
        }

        vm.SetBusy(true);
        try
        {
            var rooms = CollectRooms(ar.Doc);
            var spaces = SpatialCollector.Spaces(hostDoc);
            var plan = BuildPlan(ar, hostDoc, rooms, spaces, true);
            StoreBindings(plan.Bindings);
            var roomSnapshots = plan.Rooms.ToDictionary(room => room.Key);
            var spaceSnapshots = plan.Spaces.ToDictionary(space => space.Key);
            var matchesBySpace = plan.Matches.GroupBy(match => match.SpaceKey).ToDictionary(group => group.Key, group => group.ToList());
            var matchedRoomKeys = new HashSet<string>(plan.Matches.Select(match => match.RoomKey));
            var pairs = PairsFromPlan(ar, hostDoc, plan);

            var result = new List<RoomExplication>();
            var unpairedSpaces = 0;
            foreach (var space in spaces)
            {
                var snapshot = spaceSnapshots.Values.First(snapshotItem => snapshotItem.UniqueId == space.UniqueId);
                matchesBySpace.TryGetValue(snapshot.Key, out var matches);
                var match = matches?.FirstOrDefault();
                var room = match == null ? null : roomSnapshots[match.RoomKey];
                var pair = match == null ? null : pairs.FirstOrDefault(item => item.Space.UniqueId == space.UniqueId && item.Room.UniqueId == room.UniqueId);
                if (match == null)
                    unpairedSpaces++;
                var ventilation = ReadDouble(space, _profile.Mapping.VentilationParam);

                result.Add(new RoomExplication
                {
                    SpaceId = space.UniqueId,
                    RoomId = room?.UniqueId,
                    Number = space.Number ?? "",
                    Name = NameNormalizer.StripDuplicateNumber(space.Name, space.Number),
                    LevelName = LevelName(hostDoc, space.LevelId),
                    Temperature = ReadDouble(space, _profile.Mapping.TemperatureParam),
                    Ventilation = ventilation ?? 0.0,
                    IsVentilationConfirmed = ventilation.HasValue,
                    VentilationSource = ventilation.HasValue ? "Space." + _profile.Mapping.VentilationParam : null,
                    VentilationRevision = ventilation.HasValue ? "model:" + space.UniqueId : null,
                    IsCorner = pair != null && DetectCorner(ar.Doc, pair.Room, rooms),
                    RoomArea = room?.Area ?? 0.0,
                    SpaceArea = snapshot.Area,
                    Volume = snapshot.Volume,
                    DecisionKey = snapshot.Key,
                    Decision = _profile.DecisionFor(snapshot.Key),
                    RequiresBindingReview = match == null,
                    BindingStatus = match == null
                        ? DiagnosticStatus(plan, null, snapshot.Key, "SpacePrepare_Diagnostic_SpaceWithoutRoom")
                        : matches.Count > 1 ? Loc.Get("SpacePrepare_MultipleMatch") : Loc.Get("SpacePrepare_Matched"),
                });
            }

            foreach (var roomSnapshot in plan.Rooms.Where(room => !matchedRoomKeys.Contains(room.Key)))
            {
                result.Add(new RoomExplication
                {
                    RoomId = roomSnapshot.UniqueId,
                    Number = roomSnapshot.Number ?? "",
                    Name = roomSnapshot.Name ?? "",
                    LevelName = roomSnapshot.LevelName,
                    RoomArea = roomSnapshot.Area,
                    Volume = roomSnapshot.Volume,
                    DecisionKey = roomSnapshot.Key,
                    Decision = _profile.DecisionFor(roomSnapshot.Key),
                    RequiresBindingReview = true,
                    BindingStatus = DiagnosticStatus(plan, roomSnapshot.Key, null, "SpacePrepare_Diagnostic_MissingSpace"),
                });
            }

            var unpairedRooms = plan.Rooms.Count(room => !matchedRoomKeys.Contains(room.Key));
            var status = Loc.Get("Common_SpacesCountPrefix") + spaces.Count
                         + (ar.IsLinked ? Loc.Get("Heat_ArLinkPrefix") + (ar.Link.Name ?? ar.Doc.Title) + "», " + ar.Link.UniqueId + ")" : "")
                         + Loc.Get("Heat_BoundToRoomsSuffix") + plan.Matches.Count
                         + Loc.Get("Heat_WithoutRoomSuffix") + unpairedSpaces
                         + Loc.Get("Heat_RoomsWithoutSpaceSuffix") + unpairedRooms
                         + Loc.Get("Heat_ProblemsSuffix") + plan.Diagnostics.Count;

            var linkProblems = CheckBoundaryLinks(hostDoc, ar);
            var spaceWarnings = CheckSpaceWarnings(hostDoc);
            if (spaceWarnings.Count > 0) status += " · Пространства с пересечениями или дубликатами: " + spaceWarnings.Select(problem => problem.ZoneId).Distinct().Count();
            if (linkProblems.Count > 0) status += " · " + string.Join("; ", linkProblems.Select(problem => problem.Message));
            vm.ApplySync(new ExplicationSyncResult
            {
                Rooms = result,
                HasSpaces = spaces.Count > 0,
                ModelLabel = ar.Doc.Title,
                Status = status,
                ProblemsCount = unpairedSpaces + unpairedRooms,
                RoomsWithoutSpaces = unpairedRooms,
            });
        }
        finally
        {
            vm.SetBusy(false);
        }
    }

    /// <summary>Целевое создание недостающих Space и обновление идентификаторов после предпросмотра.</summary>
    public void PlaceSpaces(UIApplication ui, ExplicationViewModel vm) => PreviewAndApply(ui, vm, true);

    /// <summary>Отдельный предпросмотр переноса имени/номера; удаление пространств не выполняется.</summary>
    public void TransferSpaces(UIApplication ui, ExplicationViewModel vm) => PreviewAndApply(ui, vm, false);

    private void PreviewAndApply(UIApplication ui, ExplicationViewModel vm, bool includeCreate)
    {
        var hostDoc = ui.ActiveUIDocument?.Document;
        var ar = hostDoc == null ? null : ResolveArSource(ui, _profile, hostDoc);
        if (ar == null)
        {
            System.Windows.MessageBox.Show(Loc.Get("Heat_ArModelNotFoundOpen"), Loc.Get("Title_HeatLoss"));
            return;
        }

        var rooms = CollectRooms(ar.Doc);
        if (rooms.Count == 0)
        {
            System.Windows.MessageBox.Show(Loc.Get("Heat_NoRoomsFound"), Loc.Get("Title_HeatLoss"));
            return;
        }

        var initialPlan = BuildPlan(ar, hostDoc, rooms, SpatialCollector.Spaces(hostDoc), includeCreate);
        if (includeCreate)
        {
            var missing = new HashSet<string>(initialPlan.Diagnostics.Where(d => d.Code == SpacePreparationDiagnosticCode.MissingHostLevel).Select(d => d.RoomKey));
            var hostLevels = new FilteredElementCollector(hostDoc).OfClass(typeof(Level)).Cast<Level>()
                .Select(SpacePreparationAdapter.LevelOption).ToList();
            _profile.LevelMappings = _profile.LevelMappings ?? new Dictionary<string, SpatialLevelMapping>();
            var rows = new List<SpatialLevelMappingRow>();
            foreach (var group in initialPlan.Rooms.Where(room => !string.IsNullOrEmpty(room.LevelId)).GroupBy(room => room.LevelId))
            {
                var room = group.First();
                var key = SpacePreparationAdapter.LevelMappingKey(hostDoc, room.DocumentKey, room.LinkInstanceId, room.LevelId);
                _profile.LevelMappings.TryGetValue(key, out var existing);
                if (existing == null && !group.Any(item => missing.Contains(item.Key))) continue;
                var confirmed = existing == null ? null : SpatialLevelMatcher.Resolve(room.LevelName, room.LevelElevation, hostLevels, existing);
                rows.Add(new SpatialLevelMappingRow(key, room.LevelName, room.LevelElevation, group.Count(), hostLevels, confirmed?.Id));
            }
            if (rows.Count > 0 && new SpatialLevelMappingWindow(rows).ShowDialog() == true)
            {
                foreach (var row in rows)
                {
                    if (string.IsNullOrEmpty(row.SelectedLevel?.Id))
                        _profile.LevelMappings.Remove(row.Key);
                    else
                        _profile.LevelMappings[row.Key] = new SpatialLevelMapping { HostLevelId = row.SelectedLevel.Id,
                            SourceElevationM = row.SourceElevationM, HostElevationM = row.SelectedLevel.ElevationM };
                }
                initialPlan = BuildPlan(ar, hostDoc, rooms, SpatialCollector.Spaces(hostDoc), includeCreate);
            }
        }
        var dialogVm = new SpacePreparationViewModel(initialPlan);
        if (new SpacePreparationWindow(dialogVm).ShowDialog() != true)
            return;

        var newManualBindings = dialogVm.NewManualBindings();
        if (newManualBindings.Count > 0)
        {
            StoreBindings(initialPlan.Bindings);
            var bindings = _profile.SpaceBindings ?? new List<SpaceBindingRecord>();
            foreach (var binding in newManualBindings)
                bindings.RemoveAll(existing => existing.RoomKey == binding.RoomKey && existing.SpaceKey == binding.SpaceKey);
            bindings.AddRange(newManualBindings);
            _profile.SpaceBindings = bindings;
        }

        var plan = BuildPlan(ar, hostDoc, rooms, SpatialCollector.Spaces(hostDoc), includeCreate);
        var selectedIds = dialogVm.SelectedOperations().Select(operation => operation.OperationId);
        var selected = SpatialPreparationPlanner.SelectOperations(plan, selectedIds);
        StoreBindings(plan.Bindings);

        if (selected.Count == 0)
        {
            vm.SetStatusNote(Loc.Get("Heat_NoChangesTableActual"));
            Sync(ui, vm);
            return;
        }

        vm.SetBusy(true);
        try
        {
            var applied = ApplyOperations(hostDoc, ar, selected);
            NPlugin.Core.Log.Info("HeatLoss: применено операций подготовки пространств: " + applied);
        }
        catch (Exception ex)
        {
            _log.Warn(Loc.Get("SpacePrepare_ApplyFailed") + ex.Message);
            System.Windows.MessageBox.Show(Loc.Get("SpacePrepare_ApplyFailed") + ex.Message,
                Loc.Get("Title_HeatLoss"), System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
        }
        finally
        {
            vm.SetBusy(false);
        }

        Sync(ui, vm);
    }

    private int ApplyOperations(Document hostDoc, ArSource ar, IEnumerable<SpacePreparationOperation> operations)
    {
        var operationList = operations.ToList();
        var applied = 0;
        using (var tx = new Transaction(hostDoc, Loc.Get("Tx_SpacePreparationApply")))
        {
            tx.Start();
            try
            {
                foreach (var operation in operationList)
                {
                    if (operation.Kind == SpacePreparationOperationKind.CreateSpace)
                    {
                        var room = ar.Doc.GetElement(operation.RoomId) as Room;
                        var level = hostDoc.GetElement(operation.HostLevelId) as Level;
                        var phase = hostDoc.GetElement(operation.HostPhaseId) as Phase;
                        if (room == null || level == null || phase == null)
                            throw new InvalidOperationException(Loc.Get("SpacePrepare_StaleOperation") + " " + operation.RoomNumber);

                        var space = hostDoc.Create.NewSpace(level, phase, new UV(operation.LocationX * MetersToFeet, operation.LocationY * MetersToFeet));
                        if (space == null)
                            throw new InvalidOperationException(Loc.Get("SpacePrepare_CreateFailed") + " " + operation.RoomNumber);
                        var sourceLevel = ar.Doc.GetElement(room.LevelId) as Level;
                        if (sourceLevel == null || room.UpperLimit == null) throw new InvalidOperationException("Не определены высотные границы АР: " + operation.RoomNumber);
                        var sourceBase = ar.ToHost.OfPoint(new XYZ(0, 0, sourceLevel.ProjectElevation + room.BaseOffset)).Z;
                        var sourceTop = ar.ToHost.OfPoint(new XYZ(0, 0, room.UpperLimit.ProjectElevation + room.LimitOffset)).Z;
                        if (sourceTop <= sourceBase) throw new InvalidOperationException("Некорректная высота помещения АР: " + operation.RoomNumber);
                        var upperLevel = new FilteredElementCollector(hostDoc).OfClass(typeof(Level)).Cast<Level>()
                            .Where(candidate => candidate.ProjectElevation >= level.ProjectElevation)
                            .OrderBy(candidate => Math.Abs(candidate.ProjectElevation - sourceTop))
                            .ThenBy(candidate => candidate.UniqueId, StringComparer.Ordinal).First();
                        if (space.UpperLimit == null || space.UpperLimit.Id != upperLevel.Id)
                        {
                            space.UpperLimit = upperLevel;
                            hostDoc.Regenerate();
                        }
                        var baseOffset = sourceBase - level.ProjectElevation;
                        var topOffset = sourceTop - upperLevel.ProjectElevation;
                        try
                        {
                            SetSpaceOffset(space, BuiltInParameter.ROOM_LOWER_OFFSET, baseOffset);
                            SetSpaceOffset(space, BuiltInParameter.ROOM_UPPER_OFFSET, topOffset);
                        }
                        catch (Exception ex)
                        {
                            throw new InvalidOperationException("Не удалось задать высоту Space " + operation.RoomNumber
                                + ": нижнее смещение " + baseOffset.ToString("0.###") + " ft, верхнее " + topOffset.ToString("0.###")
                                + " ft, уровень " + upperLevel.Name, ex);
                        }
                        space.Number = operation.RoomNumber ?? "";
                        space.Name = operation.RoomName ?? "";
                        hostDoc.Regenerate();
                        var actualPhaseId = space.get_Parameter(BuiltInParameter.ROOM_PHASE)?.AsElementId();
                        if (!(space.Location is LocationPoint) || space.LevelId != level.Id || actualPhaseId != phase.Id || space.Area <= 0.0
                            || space.UpperLimit?.Id != upperLevel.Id || Math.Abs(space.BaseOffset - baseOffset) > 1e-6
                            || Math.Abs(space.LimitOffset - topOffset) > 1e-6)
                            throw new InvalidOperationException(Loc.Get("SpacePrepare_VerificationFailed") + " " + operation.RoomNumber);
                        var sourceSnapshot = SpacePreparationAdapter.Rooms(ar, hostDoc, new[] { room }).Single();
                        var targetSnapshot = SpacePreparationAdapter.Spaces(hostDoc, new[] { space }).Single();
                        if (SpatialPreparationPlanner.ValidateManualBinding(sourceSnapshot, targetSnapshot).HasValue)
                            throw new InvalidOperationException("Созданное пространство не пересекается с помещением АР в нужной фазе: " + operation.RoomNumber);
                    }
                    else
                    {
                        var space = hostDoc.GetElement(operation.SpaceId) as Space;
                        if (space == null || !string.Equals(space.Number ?? "", operation.ExpectedSpaceNumber ?? "", StringComparison.Ordinal)
                            || !string.Equals(space.Name ?? "", operation.ExpectedSpaceName ?? "", StringComparison.Ordinal))
                            throw new InvalidOperationException(Loc.Get("SpacePrepare_StaleOperation") + " " + operation.RoomNumber);
                        space.Number = operation.RoomNumber ?? "";
                        space.Name = operation.RoomName ?? "";
                    }

                    applied++;
                }

                tx.Commit();
            }
            catch
            {
                if (tx.HasStarted())
                    tx.RollBack();
                throw;
            }
        }

        foreach (var operation in operationList)
        {
            _log.AppliedOperations.Add(DateTime.UtcNow.ToString("O") + "; " + Environment.UserName + "; "
                + operation.Kind + "; Room=" + operation.RoomId + "; Space=" + operation.SpaceId);
        }
        return applied;
    }

    private static void SetSpaceOffset(Space space, BuiltInParameter id, double offset)
    {
        var parameter = space.get_Parameter(id);
        if (parameter == null || parameter.IsReadOnly || parameter.StorageType != StorageType.Double || double.IsNaN(offset) || double.IsInfinity(offset))
            throw new InvalidOperationException("Недоступен параметр высотного ограничения: " + id);
        if (Math.Abs(parameter.AsDouble() - offset) > 1e-6 && !parameter.Set(offset))
            throw new InvalidOperationException("Revit отклонил высотное ограничение: " + id);
    }

    /// <summary>Запись отредактированных тепловых параметров выполняется отдельным действием пользователя в таблице.</summary>
    public void WriteBack(UIApplication ui, RoomExplicationRow row, string field)
    {
        var hostDoc = ui.ActiveUIDocument?.Document;
        if (hostDoc == null || string.IsNullOrEmpty(row.SpaceId))
            return;

        var space = hostDoc.GetElement(row.SpaceId) as Space;
        if (space == null)
        {
            _log.Warn(Loc.Get("Heat_SpaceNotFoundForWrite") + row.SpaceId + ").");
            return;
        }

        using (var tx = new Transaction(hostDoc, Loc.Get("Tx_Explication")))
        {
            tx.Start();
            if (!string.IsNullOrEmpty(row.DecisionKey) && row.DecisionKey != SpacePreparationAdapter.DecisionKey(hostDoc, space))
                throw new InvalidOperationException("Документ или фаза пространства изменились.");
            switch (field)
            {
                case nameof(RoomExplicationRow.Temperature):
                    WriteDoubleParam(space, _profile.Mapping.TemperatureParam, row.Temperature);
                    break;
                case nameof(RoomExplicationRow.Ventilation):
                    WriteDoubleParam(space, _profile.Mapping.VentilationParam, row.Ventilation);
                    break;
                case nameof(RoomExplicationRow.IsCorner):
                    WriteBoolParam(space, _profile.Mapping.CornerParam, row.IsCorner);
                    break;
            }
            tx.Commit();
        }
    }

    internal static List<ProblemItem> CheckBoundaryLinks(Document hostDoc, ArSource ar)
    {
        var problems = new List<ProblemItem>();
        foreach (var link in ArSource.LinksOf(hostDoc))
        {
            var type = hostDoc.GetElement(link.GetTypeId());
            var roomBounding = type?.get_Parameter(BuiltInParameter.WALL_ATTR_ROOM_BOUNDING);
            var enabled = roomBounding?.StorageType == StorageType.Integer && roomBounding.AsInteger() == 1;
            string message = null;
            if (enabled && link.GetLinkDocument() == null)
                message = "Не загружена связь с включёнными границами помещений: " + link.Name + ". Загрузите её перед расчётом.";
            else if (ar?.Link?.Id == link.Id && !enabled)
                message = "Для выбранной связи АР выключены границы помещений: " + link.Name + ". Проверьте параметр типа связи.";
            if (message != null)
                problems.Add(new ProblemItem { Kind = ProblemKind.Unclassified, ElementId = link.UniqueId, Message = message });
        }
        return problems;
    }

    internal static List<ProblemItem> CheckSpaceWarnings(Document hostDoc)
    {
        var problems = new List<ProblemItem>();
        var seen = new HashSet<(string ZoneId, bool Duplicate)>();
        foreach (var warning in hostDoc.GetWarnings())
        {
            var definition = warning.GetFailureDefinitionId();
            var duplicate = definition == BuiltInFailures.RoomFailures.RoomsInSameRegionSpaces
                || definition == BuiltInFailures.RoomFailures.RoomsInSameRegion;
            var overlap = definition == BuiltInFailures.RoomFailures.RoomsOverlapInHeight;
            if (!duplicate && !overlap) continue;
            foreach (var id in warning.GetFailingElements().Concat(warning.GetAdditionalElements()).Distinct())
            {
                if (!(hostDoc.GetElement(id) is Space space) || !seen.Add((space.UniqueId, duplicate))) continue;
                problems.Add(new ProblemItem
                {
                    Kind = ProblemKind.Unclassified,
                    ZoneId = space.UniqueId,
                    ElementId = space.UniqueId,
                    RoomNumber = space.Number,
                    Message = duplicate ? "Revit: несколько пространств в одной области. Проверьте границы и дублирование."
                        : "Revit: перекрываются объёмы пространств. Проверьте верхний предел и смещение.",
                });
            }
        }
        return problems;
    }

    internal static List<Room> CollectRooms(Document doc) => SpatialCollector.Rooms(doc);

    internal static List<string> AllLinkedModelPaths(Document hostDoc)
    {
        var paths = new List<string>();
        foreach (var link in ArSource.LinksOf(hostDoc))
        {
            try
            {
                var path = link.GetLinkDocument()?.PathName;
                if (!string.IsNullOrEmpty(path))
                    paths.Add(path);
            }
            catch
            {
                // Незагруженная связь остаётся вне снимка и не заменяется другой моделью.
            }
        }

        return paths;
    }

    internal sealed class RoomSpacePair
    {
        public Room Room;
        public Space Space;
        public SpaceRoomPair Binding;
    }

    /// <summary>Общий безопасный алгоритм сопоставления для подготовки и существующего анализатора.</summary>
    internal static List<RoomSpacePair> PairRoomsSpaces(
        ArSource ar, Document hostDoc, List<Room> rooms, List<Space> spaces, out List<Room> unpairedRooms,
        IEnumerable<SpaceBindingRecord> bindings = null)
    {
        var plan = BuildPlanCore(ar, hostDoc, rooms, spaces, bindings, false);
        var result = PairsFromPlan(ar, hostDoc, plan);
        var matched = new HashSet<string>(result.Select(pair => pair.Room.UniqueId));
        unpairedRooms = rooms.Where(room => !matched.Contains(room.UniqueId)).ToList();
        return result;
    }

    private SpacePreparationPlan BuildPlan(ArSource ar, Document hostDoc, List<Room> rooms, List<Space> spaces, bool includeCreate)
    {
        return BuildPlanCore(ar, hostDoc, rooms, spaces, _profile.SpaceBindings, includeCreate, _profile.LevelMappings);
    }

    private static SpacePreparationPlan BuildPlanCore(
        ArSource ar,
        Document hostDoc,
        List<Room> rooms,
        List<Space> spaces,
        IEnumerable<SpaceBindingRecord> bindings,
        bool includeCreate, IReadOnlyDictionary<string, SpatialLevelMapping> mappings = null)
    {
        var roomSnapshots = SpacePreparationAdapter.Rooms(ar, hostDoc, rooms, mappings);
        var spaceSnapshots = SpacePreparationAdapter.Spaces(hostDoc, spaces);
        return SpatialPreparationPlanner.Build(roomSnapshots, spaceSnapshots, bindings, includeCreate);
    }

    private static List<RoomSpacePair> PairsFromPlan(ArSource ar, Document hostDoc, SpacePreparationPlan plan)
    {
        var rooms = plan.Rooms.ToDictionary(room => room.Key);
        var spaces = plan.Spaces.ToDictionary(space => space.Key);
        var result = new List<RoomSpacePair>();
        foreach (var match in plan.Matches)
        {
            var roomSnapshot = rooms[match.RoomKey];
            var spaceSnapshot = spaces[match.SpaceKey];
            if (!(ar.Doc.GetElement(roomSnapshot.UniqueId) is Room room) || !(hostDoc.GetElement(spaceSnapshot.UniqueId) is Space space))
                continue;
            result.Add(new RoomSpacePair
            {
                Room = room,
                Space = space,
                Binding = new SpaceRoomPair
                {
                    RoomId = room.UniqueId,
                    SpaceId = space.UniqueId,
                    RoomNumber = room.Number ?? "",
                    RoomName = room.Name ?? "",
                    SpaceNumber = space.Number ?? "",
                    SpaceName = space.Name ?? "",
                },
            });
        }

        return result;
    }

    private void StoreBindings(IEnumerable<SpaceBindingRecord> current)
    {
        var previous = _profile.SpaceBindings ?? new List<SpaceBindingRecord>();
        var merged = new List<SpaceBindingRecord>();
        foreach (var binding in current)
        {
            var old = previous.FirstOrDefault(item => item.RoomKey == binding.RoomKey && item.SpaceKey == binding.SpaceKey);
            if (old != null && old.IsManual)
            {
                binding.ConfirmedAtUtc = old.ConfirmedAtUtc;
                binding.ConfirmedBy = old.ConfirmedBy;
            }
            merged.Add(binding);
        }
        merged.AddRange(previous.Where(binding => binding.IsManual
            && !merged.Any(item => item.RoomKey == binding.RoomKey && item.SpaceKey == binding.SpaceKey)));
        _profile.SpaceBindings = merged.GroupBy(binding => binding.RoomKey + "|" + binding.SpaceKey).Select(group => group.First()).ToList();
    }

    private static string DiagnosticStatus(SpacePreparationPlan plan, string roomKey, string spaceKey, string fallbackKey)
    {
        var diagnostic = plan.Diagnostics.FirstOrDefault(item =>
            (roomKey != null && item.RoomKey == roomKey) || (spaceKey != null && item.SpaceKey == spaceKey));
        return Loc.Get(diagnostic == null ? fallbackKey : "SpacePrepare_Diagnostic_" + diagnostic.Code);
    }

    /// <summary>План этажа сохранён для отдельной диагностической команды NewSpaces2.</summary>
    internal static ViewPlan FindPlanView(Document doc, Level level)
    {
        foreach (var view in new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>())
        {
            if (view.IsTemplate)
                continue;
            if (view.GenLevel != null && view.GenLevel.Id == level.Id)
                return view;
        }

        return null;
    }

    private bool DetectCorner(Document arDoc, Room room, List<Room> allRooms)
    {
        try
        {
            var roomPoint = (room.Location as LocationPoint)?.Point;
            if (roomPoint == null)
                return false;

            var options = new SpatialElementBoundaryOptions
            {
                SpatialElementBoundaryLocation = SpatialElementBoundaryLocation.Center,
            };
            var boundary = room.GetBoundarySegments(options);
            if (boundary == null)
                return false;

            var normals = new List<(double X, double Y)>();
            foreach (var loop in boundary)
            {
                foreach (var segment in loop)
                {
                    var element = GetSegmentHost(arDoc, segment, out _);
                    if (!(element is Wall))
                        continue;

                    var mid = segment.GetCurve().Evaluate(0.5, true);
                    var outward = new XYZ(mid.X - roomPoint.X, mid.Y - roomPoint.Y, 0.0);
                    var length = outward.GetLength();
                    if (length < 1e-6)
                        continue;

                    outward = outward / length;
                    var outsidePoint = mid + outward * 1.0;
                    if (!IsInsideAnyRoom(allRooms, room, outsidePoint))
                        normals.Add((outward.X, outward.Y));
                }
            }

            return CornerRoomDetector.IsCorner(normals);
        }
        catch (Exception ex)
        {
            _log.Warn(Loc.Get("Heat_CornerDetectRoom") + (room.Number ?? "?") + ": " + ex.Message);
            return false;
        }
    }

    private static Element GetSegmentHost(Document doc, BoundarySegment segment, out bool isLinked)
    {
        var host = BoundaryElements.Resolve(doc, segment);
        isLinked = host.IsLinked;
        return host.Element;
    }

    private static bool IsInsideAnyRoom(List<Room> rooms, Room current, XYZ point)
    {
        foreach (var other in rooms)
        {
            if (other.Id == current.Id || other.LevelId != current.LevelId)
                continue;

            var box = other.get_BoundingBox(null);
            if (box == null || !Contains(box, point))
                continue;

            try
            {
                if (other.IsPointInRoom(point))
                    return true;
            }
            catch
            {
                // Незамкнутый контур не является доказательством смежности.
            }
        }

        return false;
    }

    private static bool Contains(BoundingBoxXYZ box, XYZ point)
    {
        return point.X >= box.Min.X && point.X <= box.Max.X
            && point.Y >= box.Min.Y && point.Y <= box.Max.Y
            && point.Z >= box.Min.Z - 1.0 && point.Z <= box.Max.Z + 1.0;
    }

    private double? ReadDouble(Space space, string parameterName)
    {
        var parameter = space.LookupParameter(parameterName);
        if (parameter == null)
            return null;
        var expected = parameterName == _profile.Mapping.VentilationParam ? SpecTypeId.AirFlow : SpecTypeId.HvacTemperature;
        return ParamValue.TryReadDouble(parameter, expected, out var value) ? value : (double?)null;
    }

    private void WriteDoubleParam(Space space, string parameterName, double? value)
    {
        var parameter = space.LookupParameter(parameterName);
        if (parameter == null)
        {
            _log.Warn(Loc.Get("Common_ParameterOpenQuote") + parameterName + Loc.Get("Heat_NotFoundAtSpaceSuffix"));
            return;
        }

        var expected = parameterName == _profile.Mapping.VentilationParam ? SpecTypeId.AirFlow : SpecTypeId.HvacTemperature;
        if (!ParamValue.IsCompatibleQuantity(parameter, expected))
            throw new InvalidOperationException("Неверная размерность параметра: " + parameterName);
        if (value.HasValue)
        {
            ParamValue.WriteDouble(parameter, value.Value);
            var readBack = parameter.StorageType == StorageType.Integer
                ? parameter.AsInteger().ToString()
                : parameter.StorageType == StorageType.String
                    ? parameter.AsString()
                    : ParamValue.TryReadDouble(parameter, out var displayValue) ? displayValue.ToString("0.###") : "—";
            NPlugin.Core.Log.Info("HeatLoss: запись «" + parameterName + "» = " + value.Value + Loc.Get("Heat_ToParamPrefix") + readBack
                                  + Loc.Get("Heat_SpaceNumPrefix") + (space.Number ?? "?") + ")");
        }
    }

    private void WriteBoolParam(Space space, string parameterName, bool value)
    {
        var parameter = space.LookupParameter(parameterName);
        if (parameter == null)
        {
            _log.Warn(Loc.Get("Common_ParameterOpenQuote") + parameterName + Loc.Get("Heat_NotFoundAtSpaceSuffix"));
            return;
        }

        ParamValue.WriteBool(parameter, value);
    }

    private static string LevelName(Document doc, ElementId levelId)
    {
        return doc.GetElement(levelId) is Level level ? level.Name : "";
    }
}
