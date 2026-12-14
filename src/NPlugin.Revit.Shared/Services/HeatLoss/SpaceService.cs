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

/// <summary>
/// Пространства и экспликация (ТЗ п. 3.2, 3.4): помещения читаются из модели АР (открытой или
/// связанной, с учётом «Границ помещения»), пространства размещаются в хост-модели (NewSpaces2,
/// активная фаза, выбор уровней; для связанной АР — повторная попытка NewSpaces2 в хосте и ручное
/// создание для оставшихся помещений). Однократная привязка номера/имени, проверка несоответствий,
/// чтение/запись ADSK-параметров, автоопределение угловых помещений.
/// </summary>
public class SpaceService
{
    private readonly HeatLossProfile _profile;
    private readonly SessionLog _log;
    private readonly RevitActionRunner _runner;

    /// <summary>Допуск совпадения точек вставки помещения и пространства (около 3 мм).</summary>
    private const double PairTolerance = 0.01;

    // Состояние многоэтапного размещения (3 этапа: создание, перенос номеров/имён, оптимизация).
    private ArSource _placeAr;
    private Document _placeHost;
    private ExplicationViewModel _placeVm;
    private Queue<Level> _placeLevels;
    private int _placeLevelsTotal;
    private int _placeLevelsDone;
    private readonly List<ElementId> _placeIds = new List<ElementId>();

    public SpaceService(HeatLossProfile profile, SessionLog log, RevitActionRunner runner)
    {
        _profile = profile;
        _log = log;
        _runner = runner;
    }

    public static ArSource ResolveArSource(UIApplication ui, HeatLossProfile profile, Document hostDoc)
    {
        var ar = ArSource.Resolve(ui, profile.ModelPath, hostDoc);
        if (ar?.Doc == null)
            return null;
        return ar;
    }

    /// <summary>Синхронизация экспликации с моделью (проверка при каждом открытии вкладки, ТЗ п. 3.2.5).</summary>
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
            // Автоопределение АР: в активном документе нет помещений, а у связи есть — берём связь (ТЗ п. 3.1.3).
            string autoNote = null;
            if (SpatialCollector.Rooms(ar.Doc).Count == 0)
            {
                var auto = ArSource.FindFirstWithRooms(hostDoc);
                if (auto != null)
                {
                    ar = auto;
                    _profile.ModelPath = auto.Doc.PathName;
                    autoNote = Loc.Get("Heat_ArAutoDetected") + (auto.Link.Name ?? auto.Doc.Title) + "»";
                    if (_profile.LinkedModelPaths.Count == 0)
                        _profile.LinkedModelPaths = AllLinkedModelPaths(hostDoc);
                }
            }

            var rooms = CollectRooms(ar.Doc);
            var spaces = SpatialCollector.Spaces(hostDoc);
            var pairs = PairRoomsSpaces(ar, hostDoc, rooms, spaces, out var unpairedRooms);
            var pairsBySpace = pairs.ToDictionary(p => p.Space.UniqueId);

            // Автоперенос номера и имени из помещения в пространство (аналог штатного переноса Revit).
            TransferNames(hostDoc, ar.Doc, pairs);

            // Разрешаем оставшиеся несоответствия диалогом (после переноса их обычно нет).
            ApplyMismatches(hostDoc, ar.Doc, pairs, vm);

            // Таблица — по ВСЕМ пространствам модели; привязанные к помещениям получают угловость,
            // непривязанные помечаются (номер/имя — собственные пространства).
            var result = new List<RoomExplication>(spaces.Count);
            var unpairedSpaces = 0;
            foreach (var space in spaces)
            {
                pairsBySpace.TryGetValue(space.UniqueId, out var pair);
                if (pair == null)
                    unpairedSpaces++;

                result.Add(new RoomExplication
                {
                    SpaceId = space.UniqueId,
                    Number = space.Number ?? "",
                    Name = NameNormalizer.StripDuplicateNumber(space.Name, space.Number),
                    LevelName = LevelName(hostDoc, space.LevelId),
                    Temperature = ReadDouble(space, _profile.Mapping.TemperatureParam),
                    Ventilation = ReadDouble(space, _profile.Mapping.VentilationParam) ?? 0.0,
                    IsCorner = pair != null && DetectCorner(ar.Doc, pair.Room, rooms),
                });
            }

            var status = Loc.Get("Common_SpacesCountPrefix") + result.Count
                         + (ar.IsLinked ? Loc.Get("Heat_ArLinkPrefix") + (ar.Link.Name ?? ar.Doc.Title) + "»)" : "")
                         + Loc.Get("Heat_BoundToRoomsSuffix") + pairs.Count;
            if (autoNote != null)
                status = autoNote + ".\n" + status;
            if (unpairedSpaces > 0)
                status += Loc.Get("Heat_WithoutRoomSuffix") + unpairedSpaces;
            if (unpairedRooms.Count > 0)
            {
                var numbers = unpairedRooms.Select(r => r.Number ?? "?").Take(10);
                status += Loc.Get("Heat_RoomsWithoutSpaceSuffix") + unpairedRooms.Count + " (№ " + string.Join(", ", numbers)
                          + (unpairedRooms.Count > 10 ? "…" : "") + ")";
            }

            vm.ApplySync(new ExplicationSyncResult
            {
                Rooms = result,
                HasSpaces = spaces.Count > 0,
                ModelLabel = ar.Doc.Title,
                Status = status,
                ProblemsCount = unpairedSpaces,
                RoomsWithoutSpaces = unpairedRooms.Count,
            });
        }
        finally
        {
            vm.SetBusy(false);
        }
    }

    /// <summary>
    /// Размещение пространств (кнопка 1): только создание (NewSpaces2 по уровням, планы этажей),
    /// с прогрессом. Перенос имён/номеров и очистка — отдельной кнопкой (аналог «Именование пространств»).
    /// </summary>
    public void PlaceSpaces(UIApplication ui, ExplicationViewModel vm)
    {
        var hostDoc = ui.ActiveUIDocument?.Document;
        var ar = hostDoc == null ? null : ResolveArSource(ui, _profile, hostDoc);
        if (ar == null)
        {
            System.Windows.MessageBox.Show(Loc.Get("Heat_ArModelNotFoundOpen"), Loc.Get("Title_HeatLoss"));
            return;
        }

        var levels = new FilteredElementCollector(hostDoc).OfClass(typeof(Level)).Cast<Level>()
            .OrderBy(l => l.Elevation)
            .GroupBy(l => l.Name, StringComparer.OrdinalIgnoreCase) // одинаковые имена (в т.ч. из разных источников) — одной строкой
            .Select(g => g.First())
            .Select(l => new LevelOption { Name = l.Name, IsSelected = true })
            .ToList();
        if (levels.Count == 0)
        {
            System.Windows.MessageBox.Show(Loc.Get("Common_NoLevels"), Loc.Get("Title_HeatLoss"));
            return;
        }

        var levelVm = new LevelSelectionViewModel(levels);
        if (new LevelSelectionWindow(levelVm).ShowDialog() != true)
            return;

        var chosenNames = new HashSet<string>(levels.Where(l => l.IsSelected).Select(l => l.Name), StringComparer.OrdinalIgnoreCase);
        var chosenHostLevels = new FilteredElementCollector(hostDoc).OfClass(typeof(Level)).Cast<Level>()
            .Where(l => chosenNames.Contains(l.Name))
            .OrderBy(l => l.Elevation)
            .ToList();
        if (hostDoc.Phases.Cast<Phase>().LastOrDefault() == null)
        {
            System.Windows.MessageBox.Show(Loc.Get("Common_NoPhases"), Loc.Get("Title_HeatLoss"));
            return;
        }

        _placeAr = ar;
        _placeHost = hostDoc;
        _placeVm = vm;
        _placeLevels = new Queue<Level>(chosenHostLevels);
        _placeLevelsTotal = chosenHostLevels.Count;
        _placeLevelsDone = 0;
        _placeIds.Clear();

        vm.SetBusy(true);
        vm.ReportPlacementProgress(1, 0, Loc.Get("Heat_CreatingSpacesZero") + _placeLevelsTotal + Loc.Get("Common_LevelsSuffix"));
        _runner.Run(ProcessPlacementChunk);
    }

    private void ProcessPlacementChunk(UIApplication ui)
    {
        var vm = _placeVm;
        var hostDoc = _placeHost;
        var ar = _placeAr;

        // Этап 1 — создание: один уровень за вызов (между вызовами UI рисует прогресс),
        // во время неделимого NewSpaces2 — «пульс» активности.
        while (_placeLevels.Count > 0)
        {
            var level = _placeLevels.Peek();
            vm.ReportPlacementProgress(1, _placeLevelsDone * 100 / Math.Max(1, _placeLevelsTotal),
                Loc.Get("Heat_CreatingSpacesLevel") + level.Name + "»…");
            vm.SetStage1Busy(true);

            _placeLevels.Dequeue();
            _placeLevelsDone++;
            var planView = FindPlanView(hostDoc, level);
            if (planView == null)
            {
                vm.SetStage1Busy(false);
                _log.Warn(Loc.Get("Heat_NoFloorPlanForLevel") + level.Name + Loc.Get("Heat_LevelSkipped"));
            }
            else
            {
                NPlugin.Core.Log.Info("PLACEMENT: уровень «" + level.Name + Loc.Get("Heat_ViewOpenQuote") + planView.Name + "»");
                using (var tx = new Transaction(hostDoc, Loc.Get("Tx_SpacesPrefix") + level.Name))
                {
                    tx.Start();
                    try
                    {
                        // В хосте с привязанной АР NewSpaces2 создаёт пространства по помещениям (в т.ч. из связи с включёнными «Границами помещения»).
                        _placeIds.AddRange(hostDoc.Create.NewSpaces2(level, hostDoc.Phases.Cast<Phase>().Last(), planView));
                        tx.Commit();
                    }
                    catch (Exception ex)
                    {
                        try { tx.RollBack(); } catch { }
                        _log.Warn(Loc.Get("Heat_NewSpacesFailed") + level.Name + "»: " + ex.Message);
                    }
                }

                vm.SetStage1Busy(false);
            }

            vm.ReportPlacementProgress(1, _placeLevelsDone * 100 / Math.Max(1, _placeLevelsTotal),
                Loc.Get("Heat_CreatingSpacesOpenQuote") + level.Name + Loc.Get("Heat_DoneOpenParen") + _placeLevelsDone + Loc.Get("Common_Of") + _placeLevelsTotal + ")");

            if (_placeLevels.Count > 0)
            {
                _runner.Run(ProcessPlacementChunk); // следующий уровень — UI подышит
                return;
            }
        }

        vm.ReportPlacementProgress(1, 100, Loc.Get("Heat_PlacementDoneSuffix") + _placeIds.Count);
        NPlugin.Core.Log.Info("PLACEMENT DONE: создано " + _placeIds.Count);

        vm.EndPlacementProgress();
        vm.SetBusy(false);
        Sync(ui, vm);
    }

    // Состояние отдельного потока переноса имён/номеров с автоочисткой.
    private SpaceTransferMode _transferMode;
    private HashSet<string> _transferLevels; // null — все уровни
    private List<RoomSpacePair> _transferPairs = new List<RoomSpacePair>();
    private Queue<Space> _deleteQueue = new Queue<Space>();
    private int _transferIndex;
    private bool _transferDeletePhase;

    /// <summary>
    /// Перенос имён и номеров (кнопка 2, аналог системного «Именование пространств»):
    /// диалог (имена и номера / только имена / только номера; все или выбранные уровни),
    /// затем перенос по парам и АВТОУДАЛЕНИЕ: пространств без соответствующего помещения
    /// (без спасения по совпадению имени+номера) и пространств с избыточной площадью.
    /// </summary>
    public void TransferSpaces(UIApplication ui, ExplicationViewModel vm)
    {
        var hostDoc = ui.ActiveUIDocument?.Document;
        var ar = hostDoc == null ? null : ResolveArSource(ui, _profile, hostDoc);
        if (ar != null && SpatialCollector.Rooms(ar.Doc).Count == 0)
        {
            var auto = ArSource.FindFirstWithRooms(hostDoc);
            if (auto != null)
            {
                ar = auto;
                _profile.ModelPath = auto.Doc.PathName;
                if (_profile.LinkedModelPaths.Count == 0)
                    _profile.LinkedModelPaths = AllLinkedModelPaths(hostDoc);
            }
        }

        if (ar == null || SpatialCollector.Rooms(ar.Doc).Count == 0)
        {
            System.Windows.MessageBox.Show(Loc.Get("Heat_NoRoomsFound"), Loc.Get("Title_HeatLoss"));
            return;
        }

        var levels = new FilteredElementCollector(hostDoc).OfClass(typeof(Level)).Cast<Level>()
            .OrderBy(l => l.Elevation)
            .GroupBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .Select(l => new LevelOption { Name = l.Name, IsSelected = true })
            .ToList();
        var tvm = new SpaceTransferViewModel(levels);
        if (new SpaceTransferWindow(tvm).ShowDialog() != true)
            return;

        var rooms = CollectRooms(ar.Doc);
        var spaces = SpatialCollector.Spaces(hostDoc);
        var pairs = PairRoomsSpaces(ar, hostDoc, rooms, spaces, out _);

        // «Спасение» непривязанных пространств по совпадению имени и номера — иначе они пойдут на удаление.
        var usedSpaceIds = new HashSet<string>(pairs.Select(p => p.Space.UniqueId), StringComparer.OrdinalIgnoreCase);
        var unpairedSpaces = spaces.Where(s => !usedSpaceIds.Contains(s.UniqueId)).ToList();
        var rescued = 0;
        var roomsByNameNumber = rooms
            .GroupBy(r => (r.Number ?? "") + "|" + (r.Name ?? ""), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var deleteCandidates = new List<Space>();
        foreach (var space in unpairedSpaces)
        {
            var key = (space.Number ?? "") + "|" + (space.Name ?? "");
            if (!string.IsNullOrWhiteSpace(space.Number) && roomsByNameNumber.TryGetValue(key, out var matched))
            {
                pairs.Add(new RoomSpacePair
                {
                    Room = matched,
                    Space = space,
                    Binding = new SpaceRoomPair
                    {
                        RoomId = matched.UniqueId,
                        SpaceId = space.UniqueId,
                        RoomNumber = matched.Number ?? "",
                        RoomName = matched.Name ?? "",
                        SpaceNumber = space.Number ?? "",
                        SpaceName = space.Name ?? "",
                    },
                });
                rescued++;
            }
            else
            {
                deleteCandidates.Add(space);
            }
        }

        // Избыточная площадь: пространство заметно больше своего помещения.
        foreach (var pair in pairs)
        {
            try
            {
                var roomArea = pair.Room.Area;
                var spaceArea = pair.Space.Area;
                if (roomArea > 0.1 && spaceArea > roomArea * 1.5 + 10.0)
                    deleteCandidates.Add(pair.Space);
            }
            catch
            {
                // площадь недоступна — пропускаем проверку
            }
        }

        _transferMode = tvm.Mode;
        _transferLevels = tvm.UseAllLevels ? null : tvm.SelectedLevelNames();
        _transferPairs = pairs;
        _deleteQueue = new Queue<Space>(deleteCandidates);
        _transferIndex = 0;
        _transferDeletePhase = false;
        _placeVm = vm;
        _placeHost = hostDoc;

        vm.SetBusy(true);
        vm.ReportPlacementProgress(2, 0, Loc.Get("Heat_TransferProgressZero") + pairs.Count + (rescued > 0 ? Loc.Get("Heat_RescuedByNameSuffix") + rescued : ""));
        if (deleteCandidates.Count > 0)
            vm.ReportPlacementProgress(3, 0, Loc.Get("Heat_ToDeleteSuffix") + deleteCandidates.Count);
        _runner.Run(ProcessTransferChunk);
    }

    private void ProcessTransferChunk(UIApplication ui)
    {
        var vm = _placeVm;
        var hostDoc = _placeHost;
        if (vm == null || hostDoc == null)
            return;

        // Этап 2 — перенос: порция пар за вызов, транзакция на порцию.
        if (!_transferDeletePhase)
        {
            var processed = 0;
            using (var tx = new Transaction(hostDoc, Loc.Get("Tx_TransferNamesNumbers")))
            {
                tx.Start();
                while (_transferIndex < _transferPairs.Count && processed < 100)
                {
                    var pair = _transferPairs[_transferIndex++];
                    if (!InTransferLevels(hostDoc, pair.Space))
                    {
                        processed++;
                        continue;
                    }

                    try
                    {
                        if (_transferMode != SpaceTransferMode.NamesOnly)
                            pair.Space.Number = pair.Room.Number;
                        if (_transferMode != SpaceTransferMode.NumbersOnly)
                            pair.Space.Name = pair.Room.Name;
                    }
                    catch (Exception ex)
                    {
                        _log.Warn(Loc.Get("Heat_TransferRoom") + (pair.Room.Number ?? "?") + ": " + ex.Message);
                    }

                    processed++;
                }

                tx.Commit();
            }

            var done = _transferIndex;
            vm.ReportPlacementProgress(2, done * 100 / Math.Max(1, _transferPairs.Count),
                Loc.Get("Heat_TransferProgress") + done + Loc.Get("Common_Of") + _transferPairs.Count);
            if (_transferIndex < _transferPairs.Count)
            {
                _runner.Run(ProcessTransferChunk);
                return;
            }

            _transferDeletePhase = true;
            vm.ReportPlacementProgress(3, 0, Loc.Get("Heat_DeleteExtraProgressZero") + _deleteQueue.Count);
            _runner.Run(ProcessTransferChunk);
            return;
        }

        // Этап 3 — автоудаление: порция за вызов.
        var deleted = 0;
        var totalDeletes = Math.Max(1, _deleteQueue.Count);
        using (var tx = new Transaction(hostDoc, Loc.Get("Tx_DeleteExtraSpaces")))
        {
            tx.Start();
            var batch = 0;
            while (_deleteQueue.Count > 0 && batch < 100)
            {
                var space = _deleteQueue.Dequeue();
                if (!InTransferLevels(hostDoc, space))
                {
                    batch++;
                    continue;
                }

                try
                {
                    hostDoc.Delete(space.Id);
                    deleted++;
                }
                catch (Exception ex)
                {
                    _log.Warn(Loc.Get("Heat_DeletingSpacePrefix") + ex.Message);
                }

                batch++;
            }

            tx.Commit();
        }

        var doneDeletes = totalDeletes - _deleteQueue.Count;
        vm.ReportPlacementProgress(3, doneDeletes * 100 / totalDeletes, Loc.Get("Heat_DeleteExtraProgress") + doneDeletes + Loc.Get("Common_Of") + totalDeletes);
        if (_deleteQueue.Count > 0)
        {
            _runner.Run(ProcessTransferChunk);
            return;
        }

        NPlugin.Core.Log.Info("TRANSFER DONE: перенос по " + _transferPairs.Count + Loc.Get("Heat_ParamsDeletedSuffix") + deleted);
        vm.EndPlacementProgress();
        vm.SetBusy(false);
        Sync(ui, vm);
    }

    private bool InTransferLevels(Document hostDoc, Space space)
    {
        if (_transferLevels == null)
            return true;
        return _transferLevels.Contains(LevelName(hostDoc, space.LevelId));
    }

    /// <summary>Запись отредактированных значений в параметры пространства (ТЗ п. 3.4.3). Пространства всегда в хосте.</summary>
    public void WriteBack(UIApplication ui, RoomExplicationRow row)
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
            WriteDoubleParam(space, _profile.Mapping.TemperatureParam, row.Temperature);
            WriteDoubleParam(space, _profile.Mapping.VentilationParam, row.Ventilation);
            WriteBoolParam(space, _profile.Mapping.CornerParam, row.IsCorner);
            tx.Commit();
        }
    }

    internal static List<Room> CollectRooms(Document doc)
    {
        return SpatialCollector.Rooms(doc)
            .Where(r => r.Location is LocationPoint)
            .ToList();
    }

    /// <summary>Пути всех загруженных связей хоста (конструкции из КР/ИМ).</summary>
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
                // связь не загружена — пропускаем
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

    /// <summary>
    /// Паринг «помещение ↔ пространство»: точка пространства (в координатах АР) внутри планового
    /// контура помещения (ray casting, не зависит от высотных датумов), среди помещений уровня с
    /// тем же именем. Запасной — ближайшее помещение в плане (до 3 м) того же уровня.
    /// </summary>
    internal static List<RoomSpacePair> PairRoomsSpaces(
        ArSource ar, Document hostDoc, List<Room> rooms, List<Space> spaces, out List<Room> unpairedRooms)
    {
        var result = new List<RoomSpacePair>();
        var usedRooms = new HashSet<ElementId>();

        // Кэш: точки помещений в координатах хоста (запасной критерий).
        var roomPoints = new List<RoomPoint>();
        foreach (var room in rooms)
        {
            var point = (room.Location as LocationPoint)?.Point;
            if (point != null)
                roomPoints.Add(new RoomPoint { Room = room, HostPoint = ar.ToHost.OfPoint(point) });
        }

        // Кэш: внешний контур помещения в плане (XY, координаты АР).
        var roomPolygons = new Dictionary<ElementId, List<(double X, double Y)>>();
        List<(double X, double Y)> PolygonOf(Room room)
        {
            if (!roomPolygons.TryGetValue(room.Id, out var polygon))
            {
                polygon = SpatialQuery.OuterPolygon(room);
                roomPolygons[room.Id] = polygon;
            }

            return polygon;
        }

        // Кандидаты по отметке уровня: отметка уровня помещения (АР) → в координаты хоста (датум-независимо).
        var roomLevelHostElev = new Dictionary<ElementId, double>();
        foreach (var room in rooms)
        {
            if (roomLevelHostElev.ContainsKey(room.LevelId))
                continue;
            var elev = (ar.Doc.GetElement(room.LevelId) as Level)?.Elevation ?? 0.0;
            roomLevelHostElev[room.LevelId] = ar.ToHost.OfPoint(new XYZ(0.0, 0.0, elev)).Z;
        }

        foreach (var space in spaces)
        {
            var spacePoint = (space.Location as LocationPoint)?.Point;
            if (spacePoint == null)
                continue;

            var spaceAr = ar.ToAr.OfPoint(spacePoint);
            var spaceElev = (hostDoc.GetElement(space.LevelId) as Level)?.Elevation ?? 0.0;
            var candidates = rooms
                .Where(r => Math.Abs(roomLevelHostElev[r.LevelId] - spaceElev) < 3.3) // ~1 м
                .ToList();
            if (candidates.Count == 0)
                candidates = rooms; // отметки не совпали — перебор всех

            Room best = null;

            // 1) Контейнмент в плане.
            foreach (var room in candidates)
            {
                if (usedRooms.Contains(room.Id))
                    continue;
                var polygon = PolygonOf(room);
                if (polygon.Count >= 3 && SpatialQuery.PointInPolygonXY(polygon, spaceAr.X, spaceAr.Y))
                {
                    best = room;
                    break;
                }
            }

            // 2) Запасной: ближайшее в плане (до 3 м).
            if (best == null)
            {
                RoomPoint nearest = null;
                var nearestPlanar = 9.84; // 3 м
                foreach (var roomPoint in roomPoints)
                {
                    if (usedRooms.Contains(roomPoint.Room.Id))
                        continue;
                    if (candidates != rooms && !candidates.Contains(roomPoint.Room))
                        continue;

                    var dx = roomPoint.HostPoint.X - spacePoint.X;
                    var dy = roomPoint.HostPoint.Y - spacePoint.Y;
                    var planar = Math.Sqrt(dx * dx + dy * dy);
                    if (planar < nearestPlanar)
                    {
                        nearest = roomPoint;
                        nearestPlanar = planar;
                    }
                }

                if (nearest != null)
                    best = nearest.Room;
            }

            // 3) По номеру на том же уровне (имена ОВиК могут отличаться: «Санузел 3 3» ↔ «Санузел 3»).
            if (best == null && !string.IsNullOrWhiteSpace(space.Number))
            {
                foreach (var room in candidates)
                {
                    if (usedRooms.Contains(room.Id))
                        continue;
                    if (string.Equals(room.Number, space.Number, StringComparison.OrdinalIgnoreCase))
                    {
                        best = room;
                        break;
                    }
                }
            }

            if (best != null)
            {
                usedRooms.Add(best.Id);
                result.Add(new RoomSpacePair
                {
                    Room = best,
                    Space = space,
                    Binding = new SpaceRoomPair
                    {
                        RoomId = best.UniqueId,
                        SpaceId = space.UniqueId,
                        RoomNumber = best.Number ?? "",
                        RoomName = best.Name ?? "",
                        SpaceNumber = space.Number ?? "",
                        SpaceName = space.Name ?? "",
                    },
                });
            }
        }

        unpairedRooms = rooms.Where(r => !usedRooms.Contains(r.Id)).ToList();
        return result;
    }

    private sealed class RoomPoint
    {
        public Room Room;
        public XYZ HostPoint;
    }

    /// <summary>План этажа для уровня (не шаблон) — единственный безопасный вид для NewSpaces2.</summary>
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


    /// <summary>Автоперенос номера и имени помещения в привязанные пространства (транзакция; ошибки — в журнал).</summary>
    private void TransferNames(Document hostDoc, Document arDoc, List<RoomSpacePair> pairs)
    {
        var toTransfer = pairs
            .Where(p => p.Space.Number != p.Room.Number || p.Space.Name != p.Room.Name)
            .ToList();
        if (toTransfer.Count == 0)
            return;

        var transferred = 0;
        using (var tx = new Transaction(hostDoc, Loc.Get("Tx_TransferNumbersNames")))
        {
            tx.Start();
            foreach (var pair in toTransfer)
            {
                try
                {
                    pair.Space.Number = pair.Room.Number;
                    pair.Space.Name = pair.Room.Name;
                    pair.Binding.SpaceNumber = pair.Room.Number ?? "";
                    pair.Binding.SpaceName = pair.Room.Name ?? "";
                    transferred++;
                }
                catch (Exception ex)
                {
                    _log.Warn(Loc.Get("Heat_TransferNumberNameRoom") + (pair.Room.Number ?? "?") + ": " + ex.Message);
                }
            }

            tx.Commit();
        }

        NPlugin.Core.Log.Info("HeatLoss: перенесено номеров/имён из помещений: " + transferred);
    }

    private void ApplyMismatches(Document hostDoc, Document arDoc, List<RoomSpacePair> pairs, ExplicationViewModel vm)
    {
        var mismatches = SpaceBindingRules.FindMismatches(pairs.Select(p => p.Binding));
        if (mismatches.Count == 0)
            return; // диалог открывается только при наличии несоответствий (ТЗ п. 3.2.5)

        foreach (var mismatch in mismatches)
            _log.Mismatches.Add("№" + mismatch.RoomNumber + " «" + mismatch.RoomName + Loc.Get("Heat_SpaceNumSuffix")
                                + mismatch.SpaceNumber + " «" + mismatch.SpaceName + "»");

        var rows = mismatches.Select(m => new MismatchRow
        {
            SpaceId = m.SpaceId,
            RoomNumber = m.RoomNumber,
            RoomName = m.RoomName,
            SpaceNumber = m.SpaceNumber,
            SpaceName = m.SpaceName,
            IsSelected = true,
        }).ToList();

        var vmDialog = new MismatchViewModel(rows);
        new MismatchWindow(vmDialog).ShowDialog();

        IEnumerable<SpaceRoomPair> toUpdate;
        switch (vmDialog.Result)
        {
            case MismatchResolution.UpdateAll:
                toUpdate = mismatches;
                break;
            case MismatchResolution.UpdateSelected:
                var selectedIds = new HashSet<string>(rows.Where(r => r.IsSelected).Select(r => r.SpaceId));
                toUpdate = mismatches.Where(m => selectedIds.Contains(m.SpaceId));
                break;
            default:
                return; // «Оставить как есть» — ко всем, без изменений
        }

        using (var tx = new Transaction(hostDoc, Loc.Get("Tx_UpdateMismatches")))
        {
            tx.Start();
            foreach (var mismatch in toUpdate)
            {
                var space = hostDoc.GetElement(mismatch.SpaceId) as Space;
                var room = arDoc.GetElement(mismatch.RoomId) as Room;
                if (space == null || room == null)
                    continue;

                try
                {
                    space.Number = room.Number;
                    space.Name = room.Name;
                }
                catch (Exception ex)
                {
                    _log.Warn(Loc.Get("Heat_CannotUpdateSpace") + mismatch.SpaceNumber + ": " + ex.Message);
                }
            }

            tx.Commit();
        }
    }

    /// <summary>
    /// Угловое помещение: ≥ 2 наружные стены на разных сторонах (ТЗ п. 3.4.4). Наружность — по точке снаружи
    /// границы: ни одно помещение модели АР её не содержит. Координаты — в пространстве документа АР.
    /// </summary>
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
                    var outsidePoint = mid + outward * 1.0; // ~0.3 м за границей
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
                // незамкнутые помещения — пропускаем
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
        return ParamValue.TryReadDouble(parameter, out var value) ? value : (double?)null;
    }

    private void WriteDoubleParam(Space space, string parameterName, double? value)
    {
        var parameter = space.LookupParameter(parameterName);
        if (parameter == null)
        {
            _log.Warn(Loc.Get("Common_ParameterOpenQuote") + parameterName + Loc.Get("Heat_NotFoundAtSpaceSuffix"));
            return;
        }

        if (value.HasValue)
        {
            ParamValue.WriteDouble(parameter, value.Value);
            // Верификация записи (диагностика: значение реально осталось в параметре).
            var readBack = parameter.StorageType == StorageType.Integer
                ? parameter.AsInteger().ToString()
                : parameter.AsDouble().ToString("0.#");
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
