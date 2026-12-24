using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Settings;
using NPlugin.Infrastructure;
using NPlugin.Services;

namespace NPlugin.Application;

/// <summary>
/// Диагностический самотест (временный инструмент тестирования): по триггеру run.txt прогоняет
/// на активном документе пайплайн теплопотерь (только чтение; транзакции только с откатом) и
/// пишет отчёт result.txt. Если в хосте нет помещений — автоматически ищет связь с помещениями
/// и прогоняет анализ в режиме «АР — связь». Наблюдения — в heartbeat.txt и plugin.log.
/// </summary>
public static class SelfTestTrigger
{
    public static string Dir => Path.Combine(Path.GetTempPath(), "NPluginHeatLossSelfTest");
    private static string TriggerName => "run.txt";
    public static string ResultPath => Path.Combine(Dir, "result.txt");
    private static string HeartbeatPath => Path.Combine(Dir, "heartbeat.txt");
    private static string ProgressPath => Path.Combine(Dir, "progress.txt");

    private static void Progress(string step)
    {
        try
        {
            File.AppendAllText(ProgressPath, DateTime.Now.ToString("HH:mm:ss.fff") + " | " + step + Environment.NewLine, Encoding.UTF8);
        }
        catch
        {
            // progress не критичен
        }
    }

    private static bool _running;
    private static DateTime _lastHeartbeat = DateTime.MinValue;

    public static void Start(UIControlledApplication app)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            app.Idling += OnIdling;
            NPlugin.Core.Log.Info("SELFTEST: старт, папка триггера: " + Dir + ", temp: " + Path.GetTempPath());
        }
        catch (Exception ex)
        {
            NPlugin.Core.Log.Warn("SELFTEST: ошибка старта: " + ex.Message);
        }
    }

    private static void OnIdling(object sender, IdlingEventArgs e)
    {
        try
        {
            Heartbeat(sender);
            if (_running)
                return;

            var trigger = FindTrigger();
            if (trigger == null)
                return;

            var uiApp = ExtractUiApplication(sender);
            if (uiApp == null)
            {
                WriteResult("SELFTEST: не удалось получить UIApplication, sender = " + sender.GetType().FullName);
                return;
            }

            if (uiApp.ActiveUIDocument == null)
            {
                WriteResult("SELFTEST: ActiveUIDocument == null (модель не открыта?)");
                return;
            }

            // Точечный запуск: если в файле триггера указан текст, выполняет только сессия с таким документом.
            try
            {
                var target = File.ReadAllText(trigger).Trim();
                if (target.Length > 0)
                {
                    var path = uiApp.ActiveUIDocument.Document.PathName ?? "";
                    if (path.IndexOf(target, StringComparison.OrdinalIgnoreCase) < 0)
                        return; // чужая сессия — не трогаем триггер
                }
            }
            catch
            {
                // не удалось прочитать — выполняем без фильтра
            }

            _running = true;
            try
            {
                WriteResult("SELFTEST: старт прогона, модель: " + uiApp.ActiveUIDocument.Document.PathName);
                Run(uiApp);
            }
            catch (Exception ex)
            {
                WriteResult("SELFTEST ERROR: " + ex);
            }
            finally
            {
                _running = false;
                try
                {
                    File.Delete(trigger);
                }
                catch
                {
                    // триггер удалится при следующем запуске
                }
            }
        }
        catch (Exception ex)
        {
            NPlugin.Core.Log.Warn("SELFTEST: исключение в OnIdling: " + ex.Message);
        }
    }

    private static void Heartbeat(object sender)
    {
        if ((DateTime.Now - _lastHeartbeat).TotalSeconds < 2.0)
            return;
        _lastHeartbeat = DateTime.Now;

        try
        {
            var lines = File.Exists(HeartbeatPath) ? File.ReadAllLines(HeartbeatPath) : new string[0];
            var entry = string.Join(" | ",
                DateTime.Now.ToString("HH:mm:ss.fff"),
                "trigger=" + (FindTrigger() ?? "none"),
                "temp=" + Path.GetTempPath(),
                "sender=" + sender.GetType().Name,
                "running=" + _running);
            var tail = lines.Skip(Math.Max(0, lines.Length - 40)).ToList();
            tail.Add(entry);
            File.WriteAllLines(HeartbeatPath, tail.ToArray(), Encoding.UTF8);
        }
        catch
        {
            // heartbeat не критичен
        }
    }

    /// <summary>Триггер ищем и в папке temp, и рядом с профилем плагина (на случай иного TEMP у процесса Revit).</summary>
    private static string FindTrigger()
    {
        var candidates = new[]
        {
            Path.Combine(Dir, TriggerName),
            Path.Combine(NPlugin.Core.Paths.BaseDir, TriggerName),
        };
        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }

    /// <summary>Sender Idling — UIApplication; на случай обёртки ищем также в приватных полях/свойствах.</summary>
    private static UIApplication ExtractUiApplication(object sender)
    {
        if (sender is UIApplication direct)
            return direct;

        const System.Reflection.BindingFlags flags =
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance;
        foreach (var field in sender.GetType().GetFields(flags))
        {
            if (typeof(UIApplication).IsAssignableFrom(field.FieldType))
                return field.GetValue(sender) as UIApplication;
        }

        foreach (var property in sender.GetType().GetProperties(flags))
        {
            if (typeof(UIApplication).IsAssignableFrom(property.PropertyType))
                return property.GetValue(sender, null) as UIApplication;
        }

        return null;
    }

    private static void WriteResult(string text)
    {
        try
        {
            File.WriteAllText(ResultPath, text, new UTF8Encoding(true));
        }
        catch (Exception ex)
        {
            NPlugin.Core.Log.Warn("SELFTEST: не удалось записать result: " + ex.Message);
        }
    }

    public static void Run(UIApplication uiApp)
    {
        var doc = uiApp.ActiveUIDocument.Document;
        var sb = new StringBuilder();
        sb.AppendLine("N PLUGIN HEAT LOSS SELFTEST");
        sb.AppendLine("Время: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        sb.AppendLine("Сборка: " + typeof(SelfTestTrigger).Assembly.GetName().Version
                      + " (" + System.IO.File.GetLastWriteTime(typeof(SelfTestTrigger).Assembly.Location).ToString("yyyy-MM-dd HH:mm") + ")");
        sb.AppendLine("Revit: " + uiApp.Application.VersionNumber + " | Язык: " + uiApp.Application.Language);
        sb.AppendLine("Документ (хост): " + (string.IsNullOrEmpty(doc.PathName) ? doc.Title : doc.PathName));
        sb.AppendLine("Workshared: " + doc.IsWorkshared);
        sb.AppendLine(new string('-', 60));

        var rooms = SpatialCollector.Rooms(doc);
        var spaces = SpatialCollector.Spaces(doc);
        var levels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().ToList();
        sb.AppendLine("Помещений (Room) в хосте: " + rooms.Count);
        sb.AppendLine("Пространств (Space) в хосте: " + spaces.Count + "; с границами: " + CountBounded(spaces));
        sb.AppendLine("Уровней: " + levels.Count);
        sb.AppendLine("Фаз: " + string.Join(", ", doc.Phases.Cast<Phase>().Select(p => p.Name)));
        sb.AppendLine("Топотел: " + SpatialCollector.TopographyCount(doc));

        var angle = doc.ActiveProjectLocation.GetProjectPosition(XYZ.Zero)?.Angle ?? 0.0;
        sb.AppendLine("ProjectPosition.Angle (ист. север), град: " + (angle * 180.0 / Math.PI).ToString("0.####"));

        sb.AppendLine(new string('-', 60));
        sb.AppendLine("Связи хоста:");
        foreach (var link in ArSource.LinksOf(doc))
        {
            Document linkDoc;
            try
            {
                linkDoc = link.GetLinkDocument();
            }
            catch
            {
                linkDoc = null;
            }

            sb.AppendLine("  «" + link.Name + "» → " + (linkDoc == null ? "не загружена" : (linkDoc.PathName + "; помещений: " + SpatialCollector.Rooms(linkDoc).Count)));
        }

        var profile = ProfileStore.Load();
        try { File.Delete(ProgressPath); } catch { }
        Progress("старт прогона");
        AppendSpaceParametersDump(sb, doc);
        AppendPass(sb, uiApp, doc, profile, "ПРОХОД 1: АР = хост (профиль по умолчанию)");

        if (rooms.Count == 0)
        {
            var ar2 = ArSource.FindFirstWithRooms(doc);
            if (ar2 != null)
            {
                sb.AppendLine(new string('-', 60));
                profile.ModelPath = ar2.Doc.PathName;
                AppendPass(sb, uiApp, doc, profile,
                    "ПРОХОД 2: АР = связь «" + (ar2.Link.Name ?? ar2.Doc.Title) + "» (" + ar2.Doc.PathName + ")");
            }
            else
            {
                sb.AppendLine("ПРОХОД 2: связей с помещениями не найдено.");
            }
        }

        AppendNewSpaces2Probe(sb, uiApp, doc, levels);

        // Полный энд-ту-энд прогон: размещение пространств по помещениям связи + анализ, всё с откатом.
        AppendFullPlacementPass(sb, uiApp, doc, profile);

        sb.AppendLine("SELFTEST DONE");
        File.WriteAllText(ResultPath, sb.ToString(), new UTF8Encoding(true));
    }

    private static void AppendSpaceParametersDump(StringBuilder sb, Document hostDoc)
    {
        var space = SpatialCollector.Spaces(hostDoc).FirstOrDefault();
        if (space == null)
        {
            sb.AppendLine("Параметры пространства: пространств нет.");
            return;
        }

        sb.AppendLine("Параметры первого пространства (№" + (space.Number ?? "?") + "):");
        foreach (Parameter parameter in space.Parameters)
        {
            if (!parameter.HasValue && parameter.StorageType == StorageType.None)
                continue;
            var definition = parameter.Definition;
            if (definition == null)
                continue;
            sb.AppendLine("  «" + definition.Name + "» (" + parameter.StorageType + ")"
                          + (parameter.HasValue ? " = " + ParameterPreview(parameter) : ""));
        }
    }

    private static string ParameterPreview(Parameter parameter)
    {
        try
        {
            switch (parameter.StorageType)
            {
                case StorageType.String:
                    return parameter.AsString() ?? "";
                case StorageType.Double:
                    return parameter.AsDouble().ToString("0.###");
                case StorageType.Integer:
                    return parameter.AsInteger().ToString();
                case StorageType.ElementId:
                    return "element";
                default:
                    return "";
            }
        }
        catch
        {
            return "?";
        }
    }

    /// <summary>
    /// Полный прогон: транзакция — NewSpaces2 по всем уровням хоста, привязка номеров/имён,
    /// анализ всех помещений, затем откат (модель не изменяется). Пишет строки/проблемы/время.
    /// </summary>
    private static void AppendFullPlacementPass(StringBuilder sb, UIApplication uiApp, Document hostDoc, HeatLossProfile profile)
    {
        sb.AppendLine(new string('=', 60));
        sb.AppendLine("ПРОХОД 3: полный цикл (размещение + анализ + откат)");
        var ar = ArSource.Resolve(uiApp, profile.ModelPath, hostDoc);
        if (ar?.Doc == null)
        {
            sb.AppendLine("Модель АР не найдена.");
            return;
        }

        var phase = hostDoc.Phases.Cast<Phase>().LastOrDefault();
        var levels = new FilteredElementCollector(hostDoc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => l.Elevation).ToList();
        var sw = Stopwatch.StartNew();
        Progress("ПРОХОД 3: старт транзакции размещения");
        System.Collections.Generic.List<HeatLossAnalyzer.RoomResult> results = null;
        HeatLossAnalyzer.AnalysisContext ctx = null;
        AnalysisSnapshot snapshot = null;
        var placedCount = 0;
        var boundCount = 0;

        try
        {
            using (var tx = new Transaction(hostDoc, "N Plugin selftest full pass"))
            {
                tx.Start();
                Progress("ПРОХОД 3: старт транзакции размещения");

                // Если в модели уже есть пространства — размещение пропускаем (анализ существующих):
                // симуляция NewSpaces2 в одной длинной транзакции неоправданно медленна.
                var existing = SpatialCollector.Spaces(hostDoc);
                if (existing.Count == 0)
                {
                    var placedIds = new System.Collections.Generic.List<ElementId>();
                    foreach (var level in levels)
                    {
                        var planView = SpaceService.FindPlanView(hostDoc, level);
                        if (planView == null)
                        {
                            sb.AppendLine("Нет плана для уровня «" + level.Name + "» — пропущен.");
                            continue;
                        }

                        try
                        {
                            placedIds.AddRange(hostDoc.Create.NewSpaces2(level, phase, planView));
                            hostDoc.Regenerate();
                        }
                        catch (Exception ex)
                        {
                            sb.AppendLine("NewSpaces2 ошибка на «" + level.Name + "»: " + ex.Message);
                        }
                    }

                    Progress("ПРОХОД 3: размещено, привязка номеров");
                    var placed = placedIds.Select(id => hostDoc.GetElement(id)).OfType<Space>().ToList();
                    placedCount = placed.Count;
                    var roomsForBind = SpaceService.CollectRooms(ar.Doc);
                    var bindPairs = SpaceService.PairRoomsSpaces(ar, hostDoc, roomsForBind, placed, out _);
                    foreach (var pair in bindPairs)
                    {
                        try
                        {
                            pair.Space.Number = pair.Room.Number;
                            pair.Space.Name = pair.Room.Name;
                        }
                        catch
                        {
                            // дубликаты номеров — пропускаем
                        }
                    }
                }
                else
                {
                    sb.AppendLine("ПРОХОД 3: пространства уже есть (" + existing.Count + ") — размещение пропущено, анализ существующих.");
                }

                try
                {
                    // Одна регенерация вместо множества неявных пересчётов при чтении границ в той же транзакции.
                    hostDoc.Regenerate();
                }
                catch
                {
                    // регенерация недоступна — продолжаем как есть
                }

                var rooms = SpaceService.CollectRooms(ar.Doc);
                var currentSpaces = SpatialCollector.Spaces(hostDoc);
                var pairs = SpaceService.PairRoomsSpaces(ar, hostDoc, rooms, currentSpaces, out _);
                boundCount = pairs.Count;

                var log = new SessionLog();
                var analyzer = new HeatLossAnalyzer(profile, log);
                Progress("ПРОХОД 3: Prepare анализа");
                ctx = analyzer.Prepare(uiApp);
                if (ctx.Blocked)
                {
                    sb.AppendLine("PREPARE BLOCKED: " + ctx.BlockReason);
                    tx.RollBack();
                    return;
                }

                results = new System.Collections.Generic.List<HeatLossAnalyzer.RoomResult>();
                var slow = new StringBuilder();
                var roomIndex = 0;
                foreach (var room in ctx.Rooms.Where(r => ctx.RoomToSpace.ContainsKey(r.UniqueId)).ToList())
                {
                    if (++roomIndex % 50 == 0)
                        Progress("ПРОХОД 3: AnalyzeRoom " + roomIndex + "/" + ctx.RoomToSpace.Count);
                    var rsw = Stopwatch.StartNew();
                    try
                    {
                        results.Add(analyzer.AnalyzeRoom(ctx, room));
                    }
                    catch (Exception ex)
                    {
                        results.Add(new HeatLossAnalyzer.RoomResult());
                        slow.AppendLine("  ERROR №" + (room.Number ?? "?") + ": " + ex.Message);
                    }

                    rsw.Stop();
                    if (rsw.ElapsedMilliseconds > 300)
                        slow.AppendLine("  медленно: №" + (room.Number ?? "?") + " — " + rsw.ElapsedMilliseconds + " мс");
                }

                Progress("ПРОХОД 3: Finalize");
                snapshot = analyzer.Finalize(ctx, new AnalysisScope { Kind = AnalysisScopeKind.WholeModel, SpaceCount = results.Count }, results);
                if (slow.Length > 0)
                    sb.AppendLine("Аномалии по помещениям:" + Environment.NewLine + slow);
                tx.RollBack();
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine("ПРОХОД 3 ERROR: " + ex);
            return;
        }

        sw.Stop();
        sb.AppendLine("Размещено NewSpaces2: " + placedCount + "; привязано номеров: " + boundCount);
        sb.AppendLine("Пар room↔space после размещения: " + (ctx?.RoomToSpace.Count ?? 0) + " из " + (ctx?.Rooms.Count ?? 0));
        sb.AppendLine("Анализ: " + (results?.Count ?? 0) + " помещений за " + sw.ElapsedMilliseconds + " мс");
        if (snapshot == null)
            return;

        sb.AppendLine("СТРОКИ РЕЗУЛЬТАТОВ: " + snapshot.Rows.Count);
        foreach (var row in snapshot.Rows.Take(500))
        {
            sb.AppendLine(string.Format("  №{0} | {1} | пом. {2} «{3}» | {4} | {5} | ×{6} | A={7:0.###} B={8:0.###} F={9:0.###}",
                row.RowIndex, row.LevelName, row.RoomNumber, row.RoomName, row.TypeCode,
                row.Orientation?.ToRussian() ?? "-", row.Count, row.A, row.B, row.F));
        }

        sb.AppendLine("ПРОБЛЕМЫ: " + snapshot.Problems.Count);
        foreach (var p in snapshot.Problems.Take(200))
            sb.AppendLine("  [" + p.Kind + "] (пом. " + (p.RoomNumber ?? "-") + ") " + p.Message);
        sb.AppendLine("Неутверждённые типы: " + (snapshot.UnapprovedTypes.Count == 0
            ? "—"
            : string.Join("; ", snapshot.UnapprovedTypes.Select(u => u.Key + " (" + u.Value + ")"))));
    }

    private static void AppendBoundarySnapshot(StringBuilder sb, HeatLossAnalyzer.AnalysisContext ctx)
    {
        var fileName = "boundaries-" + DateTime.Now.ToString("yyyyMMdd-HHmmssfff") + ".json";
        var path = Path.Combine(Dir, fileName);
        File.WriteAllText(path, PhysicalBoundarySnapshotJson.Serialize(ctx.PhysicalBoundaries), new UTF8Encoding(true));
        sb.AppendLine("3D-ОБОЛОЧКА: физических участков=" + ctx.PhysicalBoundaries.Count
                      + "; полных=" + ctx.PhysicalBoundaries.Count(boundary => boundary.IsComplete)
                      + "; DTO=" + path);
        sb.AppendLine("ZoneA | ZoneB | Face | Environment | Gross | Union | Net | Filling | Diagnostic | Source | Link | Evidence");
        foreach (var boundary in ctx.PhysicalBoundaries.Take(1000))
        {
            sb.AppendLine(string.Join(" | ", new[]
            {
                boundary.ZoneAId,
                boundary.ZoneBId ?? "-",
                boundary.FaceKind.ToString(),
                boundary.Environment.ToString(),
                boundary.GrossAreaM2.ToString("0.######"),
                boundary.OpeningUnionAreaM2.ToString("0.######"),
                boundary.OpaqueNetAreaM2.ToString("0.######"),
                boundary.FillingAreaM2.ToString("0.######"),
                boundary.DiagnosticCode.ToString(),
                boundary.SourceElementId ?? "-",
                boundary.LinkInstanceId ?? "-",
                boundary.ClassificationEvidence ?? "",
            }));
            var balanceError = boundary.GrossAreaM2 - boundary.OpaqueNetAreaM2 - boundary.OpeningUnionAreaM2;
            if (Math.Abs(balanceError) > 0.0001)
                sb.AppendLine("  AREA MISMATCH: " + balanceError.ToString("0.######") + " м²; " + boundary.PhysicalBoundaryId);
        }
    }

    private static int CountBounded(System.Collections.Generic.List<Space> spaces)
    {
        var count = 0;
        foreach (var space in spaces)
        {
            try
            {
                if (space.GetBoundarySegments(new SpatialElementBoundaryOptions()) != null)
                    count++;
            }
            catch
            {
                // пропускаем
            }
        }

        return count;
    }

    private static void AppendPass(StringBuilder sb, UIApplication uiApp, Document hostDoc, HeatLossProfile profile, string title)
    {
        sb.AppendLine(new string('=', 60));
        sb.AppendLine(title);

        var log = new SessionLog();
        // Пересборка перечня типов по текущим правилам автоанализа (в памяти, профиль не сохраняется) —
        // иначе отчёт отражает устаревшие коды (например, витраж как окно).
        try
        {
            var refreshed = new ConstructionService(profile, log).RefreshTypes(uiApp);
            if (refreshed != null && refreshed.Count > 0)
            {
                profile.ConstructionTypes = refreshed;
                sb.AppendLine("Автоанализ типов (in-memory): назначено кодов " + refreshed.Count + ".");
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine("Автоанализ типов не выполнен: " + ex.Message);
        }

        var analyzer = new HeatLossAnalyzer(profile, log);
        var sw = Stopwatch.StartNew();
        Progress(title + ": Prepare");
        var ctx = analyzer.Prepare(uiApp);
        if (ctx.Blocked)
        {
            sb.AppendLine("PREPARE BLOCKED: " + ctx.BlockReason);
            return;
        }

        AppendBoundarySnapshot(sb, ctx);
        sb.AppendLine("Пар room↔space: " + ctx.RoomToSpace.Count + "; комнат без пространства: " + (ctx.Rooms.Count - ctx.RoomToSpace.Count));
        sb.AppendLine("Температур заполнено: " + ctx.Temperatures.Values.Count(t => t.HasValue) + " из " + ctx.Temperatures.Count);
        var tempValues = ctx.Temperatures.Values.Where(t => t.HasValue).Select(t => t.Value).ToList();
        if (tempValues.Count > 0)
            sb.AppendLine("  diag температуры: мин=" + tempValues.Min().ToString("0.#") + " макс=" + tempValues.Max().ToString("0.#"));
        sb.AppendLine("Уровень земли (хост), м: " + ctx.GroundLevelM.ToString("0.###"));
        sb.AppendLine("Неутверждённые типы: " + (ctx.Unapproved.Count == 0 ? "—" : string.Join("; ", ctx.Unapproved.Select(u => u.Key + " (" + u.Value + ")"))));

        // Диагностика паринга: ближайшее помещение в плане для первых пространств.
        var hostSpaces = SpatialCollector.Spaces(hostDoc);
        var roomPoints = ctx.Rooms
            .Select(r =>
            {
                try
                {
                    return ctx.Ar.ToHost.OfPoint((r.Location as LocationPoint).Point);
                }
                catch
                {
                    return null;
                }
            })
            .Where(p => p != null)
            .ToList();
        sb.AppendLine("  diag: помещений: " + ctx.Rooms.Count + "; точек помещений с LocationPoint: " + roomPoints.Count
                      + "; пространств: " + hostSpaces.Count
                      + "; проёмов в индексе: окон=" + ctx.WindowsIndexed + " дверей=" + ctx.DoorsIndexed
                      + "; эмитировано: окон=" + ctx.WindowsEmitted + " дверей=" + ctx.DoorsEmitted);
        var diagShown = 0;
        foreach (var space in hostSpaces)
        {
            if (diagShown >= 8)
                break;
            var sp = (space.Location as LocationPoint)?.Point ?? BoundaryCentroid(space);
            if (sp == null)
            {
                sb.AppendLine("  diag: пространство «" + (space.Number ?? "?") + "» — нет точки вставки и границ");
                diagShown++;
                continue;
            }

            var best = double.MaxValue;
            foreach (var p in roomPoints)
            {
                var d = Math.Sqrt((p.X - sp.X) * (p.X - sp.X) + (p.Y - sp.Y) * (p.Y - sp.Y));
                if (d < best)
                    best = d;
            }

            sb.AppendLine("  diag: пространство «" + (space.Number ?? "?") + "» — ближайшее помещение в плане: "
                          + best.ToString("0.000") + " футов (" + (best * 304.8).ToString("0") + " мм)");
            diagShown++;
        }

        sb.AppendLine("ADSK-параметры (по первым пространствам хоста):");
        var spaces = SpatialCollector.Spaces(hostDoc);
        foreach (var name in new[] { profile.Mapping.TemperatureParam, profile.Mapping.VentilationParam, profile.Mapping.CornerParam })
        {
            var found = spaces.Take(10).Select(s => s.LookupParameter(name)).FirstOrDefault(p => p != null);
            sb.AppendLine("  «" + name + "»: " + (found == null ? "НЕ НАЙДЕН" : "найден (" + found.StorageType + ")"));
        }

        var results = new System.Collections.Generic.List<HeatLossAnalyzer.RoomResult>();
        var slow = new StringBuilder();
        var done = 0;
        HeatLossAnalyzer.TraceRooms = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "1", "3.1201", "6" };
        foreach (var room in ctx.Rooms.Where(r => ctx.RoomToSpace.ContainsKey(r.UniqueId)).ToList())
        {
            if (++done % 50 == 0)
                Progress(title + ": AnalyzeRoom " + done + "/" + ctx.RoomToSpace.Count);
            var rsw = Stopwatch.StartNew();
            try
            {
                results.Add(analyzer.AnalyzeRoom(ctx, room));
            }
            catch (Exception ex)
            {
                results.Add(new HeatLossAnalyzer.RoomResult());
                slow.AppendLine("  ERROR комната №" + (room.Number ?? "?") + ": " + ex.Message);
            }

            rsw.Stop();
            if (rsw.ElapsedMilliseconds > 500)
                slow.AppendLine("  медленно: №" + (room.Number ?? "?") + " — " + rsw.ElapsedMilliseconds + " мс");
        }

        var snapshot = analyzer.Finalize(ctx, new AnalysisScope { Kind = AnalysisScopeKind.WholeModel, SpaceCount = results.Count }, results);
        sw.Stop();
        sb.AppendLine("Анализ: " + results.Count + " помещений за " + sw.ElapsedMilliseconds + " мс");
        foreach (var traced in results.Where(r => r.SegmentTrace.Count > 0))
        {
            var first = traced.Segments.FirstOrDefault();
            sb.AppendLine("  ТРАССИРОВКА пом. №" + (first?.RoomNumber ?? "?") + " «" + (first?.RoomName ?? "") + "» (классификация сегментов):");
            foreach (var line in traced.SegmentTrace)
                sb.AppendLine("    " + line);
        }
        HeatLossAnalyzer.TraceRooms = null;
        var classSummary = new Dictionary<string, int>();
        var orientedTotal = 0;
        foreach (var roomResult in results)
        {
            foreach (var kv in roomResult.ClassTally)
                classSummary[kv.Key] = classSummary.TryGetValue(kv.Key, out var v) ? v + kv.Value : kv.Value;
            orientedTotal += roomResult.OrientedCount;
        }

        sb.AppendLine("  diag классы: " + string.Join("; ", classSummary.Select(kv => kv.Key + "=" + kv.Value))
                      + "; с ориентацией: " + orientedTotal
                      + "; пропуски: kind=" + results.Sum(r => r.WrongKind)
                      + " нормаль=" + results.Sum(r => r.ZeroNormal)
                      + "; проёмы: включено=" + results.Sum(r => r.OpeningsIncluded)
                      + " отсеяно(внутренние)=" + results.Sum(r => r.OpeningsSkippedInterior));
        var openingSamples = results.SelectMany(r => r.OpeningSamples).Take(30).ToList();
        if (openingSamples.Count > 0)
            sb.AppendLine("  diag проёмы: " + string.Join(" | ", openingSamples));

        // Сводка по каждому помещению (без склейки одноимённых по секциям) — для сверки с эталоном.
        sb.AppendLine("  СВОДКА ПО ПОМЕЩЕНИЯМ (наружные F = ΣA×B по сегментам, м²):");
        foreach (var roomResult in results)
        {
            var byRoom = roomResult.Segments
                .GroupBy(s => (s.RoomNumber ?? "?") + "|" + (s.RoomName ?? ""))
                .Select(g => new
                {
                    Key = g.Key,
                    ExtWalls = g.Where(s => s.ClassName == "наружная" && !(s.TypeCode ?? "").StartsWith("ОК") && !(s.TypeCode ?? "").StartsWith("ДН")).Sum(s => s.A * s.B),
                    ExtWin = g.Where(s => s.ClassName == "наружная" && (s.TypeCode ?? "").StartsWith("ОК")).Sum(s => s.A * s.B),
                    ExtDoor = g.Where(s => s.ClassName == "наружная" && (s.TypeCode ?? "").StartsWith("ДН")).Sum(s => s.A * s.B),
                    Int = g.Where(s => s.ClassName != "наружная").Sum(s => s.A * s.B),
                });
            foreach (var row in byRoom)
                sb.AppendLine(string.Format("    {0,-30} наружн: стены={1,7:0.#} окна={2,6:0.#} двери={3,5:0.#} | внутр={4,7:0.#}",
                    row.Key.Replace("|", " «") + "»", row.ExtWalls, row.ExtWin, row.ExtDoor, row.Int));
        }
        if (slow.Length > 0)
            sb.AppendLine("Медленные/ошибки:" + Environment.NewLine + slow);

        sb.AppendLine("СТРОКИ РЕЗУЛЬТАТОВ: " + snapshot.Rows.Count);
        for (var i = 0; i < snapshot.Rows.Count; i++)
            snapshot.Rows[i].RowIndex = i + 1;
        var windows = snapshot.Rows.Where(r => (r.TypeCode ?? "").StartsWith("ОК")).ToList();
        var doors = snapshot.Rows.Where(r => (r.TypeCode ?? "").StartsWith("ДН")).ToList();
        sb.AppendLine("  diag состав: окон=" + windows.Sum(r => r.Count) + " (F=" + windows.Sum(r => r.F * r.Count).ToString("0.#") + " м²)"
                      + "; дверей=" + doors.Sum(r => r.Count)
                      + "; без ориентации наружных=" + snapshot.Rows.Count(r => r.ClassName == "наружная" && r.Orientation == null));
        foreach (var row in snapshot.Rows.Take(400))
        {
            sb.AppendLine(string.Format("  №{0} | {1} | пом. {2} «{3}» | {4} | {5} | {6} | ×{7} | A={8:0.###} B={9:0.###} F={10:0.###}",
                row.RowIndex, row.LevelName, row.RoomNumber, row.RoomName, row.TypeCode,
                row.ClassName ?? "-", row.Orientation?.ToRussian() ?? "-", row.Count, row.A, row.B, row.F));
        }

        sb.AppendLine("ПРОБЛЕМЫ: " + snapshot.Problems.Count);
        foreach (var p in snapshot.Problems.Take(200))
            sb.AppendLine("  [" + p.Kind + "] (пом. " + (p.RoomNumber ?? "-") + ") " + p.Message);
    }

    /// <summary>Центроид первой замкнутой петли границ пространства — запасная точка, если LocationPoint недоступен.</summary>
    private static XYZ BoundaryCentroid(Space space)
    {
        try
        {
            var boundary = space.GetBoundarySegments(new SpatialElementBoundaryOptions());
            if (boundary == null)
                return null;
            foreach (var loop in boundary)
            {
                double x = 0, y = 0, z = 0;
                var count = 0;
                foreach (var segment in loop)
                {
                    var end = segment.GetCurve().GetEndPoint(0);
                    x += end.X;
                    y += end.Y;
                    z += end.Z;
                    count++;
                }

                if (count >= 3)
                    return new XYZ(x / count, y / count, z / count);
            }
        }
        catch
        {
            // нет границ — остаёмся без точки
        }

        return null;
    }

    /// <summary>Проба NewSpaces2 в хосте с откатом: сколько пространств создалось бы (в т.ч. по помещениям связи).</summary>
    private static void AppendNewSpaces2Probe(StringBuilder sb, UIApplication uiApp, Document doc, System.Collections.Generic.List<Level> levels)
    {
        sb.AppendLine(new string('-', 60));
        var phase = doc.Phases.Cast<Phase>().LastOrDefault();
        var level = levels.FirstOrDefault();
        if (phase == null || level == null)
        {
            sb.AppendLine("NewSpaces2 probe: нет фазы/уровня.");
            return;
        }

        try
        {
            using (var tx = new Transaction(doc, "N Plugin selftest probe"))
            {
                tx.Start();
                var probeView = SpaceService.FindPlanView(doc, level);
                if (probeView == null) { sb.AppendLine("NewSpaces2 probe: нет плана для уровня «" + level.Name + "»."); return; }
                var ids = doc.Create.NewSpaces2(level, phase, probeView);
                sb.AppendLine("NewSpaces2 probe (уровень «" + level.Name + "», фаза «" + phase.Name + "», откат): создано " + ids.Count);
                tx.RollBack();
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine("NewSpaces2 probe ERROR: " + ex.Message);
        }
    }
}
