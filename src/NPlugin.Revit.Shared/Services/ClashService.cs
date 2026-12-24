using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using ClosedXML.Excel;
using NPlugin.Core;
using NPlugin.Core.Coordination;
using NPlugin.Infrastructure;
using NPlugin.UI.ViewModels;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Services;

public class ClashService
{
    private const string ClashViewName = "NPlugin_Пересечение";
    private readonly RevitActionRunner _runner;

    public ClashService(RevitActionRunner runner)
    {
        _runner = runner;
    }

    public void Attach(ClashViewModel vm)
    {
        vm.SetCategories(GetPresetCategories());
        vm.RunRequested += settings => _runner.Run(ui => Run(ui, settings, vm));
        vm.SelectRequested += row => _runner.Run(ui => Select(ui, row));
        vm.ShowViewRequested += row => _runner.Run(ui => ShowView(ui, row, false));
        vm.IsolateRequested += row => _runner.Run(ui => ShowView(ui, row, true));
        vm.AutoCheckRequested += row => _runner.Run(ui => AutoCheck(ui, row));
        vm.ExportResponsesRequested += rows => ExportResponses(vm, rows);
        vm.ExportTopologyRequested += rows => ExportTopology(vm, rows);
        vm.ExportExcelRequested += rows => ExportExcel(vm, rows);
    }

    private void ExportTopology(ClashViewModel vm, IEnumerable<ClashRow> rows)
    {
        var list = (rows ?? Enumerable.Empty<ClashRow>()).ToList();
        if (list.Count == 0) return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "JSON (*.json)|*.json",
            FileName = list[0].RunId + ".topology.json",
            InitialDirectory = Path.GetDirectoryName(list[0].SourcePath) ?? "",
        };
        if (dialog.ShowDialog() != true) return;
        _runner.Run(ui =>
        {
            try
            {
                RevitTopologySidecarWriter.Write(ui.ActiveUIDocument.Document, list, dialog.FileName);
                vm.Status = "Read-only sidecar сохранён: " + dialog.FileName;
            }
            catch (Exception ex) { vm.Status = "Ошибка sidecar: " + ex.Message; }
        });
    }

    private static void ExportResponses(ClashViewModel vm, IEnumerable<ClashRow> rows)
    {
        var list = (rows ?? Enumerable.Empty<ClashRow>()).ToList();
        if (list.Count == 0) return;
        if (list.Select(row => row.ProjectId + "|" + row.RunId).Distinct(StringComparer.Ordinal).Count() != 1)
        {
            vm.Status = "В один пакет можно включить ответы только одного объекта и RunId.";
            return;
        }
        var first = list[0];
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "JSON (*.json)|*.json",
            FileName = (string.IsNullOrWhiteSpace(first.RunId) ? "clash-responses" : first.RunId) + ".responses.json",
            InitialDirectory = Path.GetDirectoryName(first.SourcePath) ?? "",
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var package = new EngineerResponsePackage
            {
                ProjectId = first.ProjectId,
                SourceRevision = first.SourceRevision ?? "",
                Responses = list.Select(row => new EngineerResponse
                {
                    ProjectId = row.ProjectId ?? "",
                    RunId = row.RunId ?? "",
                    TestId = string.IsNullOrWhiteSpace(row.TestId) ? row.TestName : row.TestId,
                    ResultId = string.IsNullOrWhiteSpace(row.ResultGuid) ? row.ClashName : row.ResultGuid,
                    ResponseId = row.ResponseId,
                    SourceRevision = row.SourceRevision ?? "",
                    OriginalStatus = NativeClashStatusInfo.Parse(row.ClashStatus).ToString(),
                    ProposedStatus = row.ProposedStatus,
                    Reason = row.Decision,
                    Comment = row.ResponseComment ?? "",
                    Author = row.Author,
                    CreatedAt = row.ResponseCreatedAt == default ? DateTime.UtcNow : row.ResponseCreatedAt,
                    Method = row.ResponseMethod,
                    Point = row.PointXFeet.HasValue ? new ClashPointMeters
                    {
                        X = row.PointXFeet.Value * 0.3048,
                        Y = row.PointYFeet.Value * 0.3048,
                        Z = row.PointZFeet.Value * 0.3048,
                    } : null,
                }).ToList(),
            };
            EngineerResponseService.SavePackage(dialog.FileName, package);
            vm.Status = "Ответы сохранены: " + dialog.FileName;
        }
        catch (Exception ex) { vm.Status = "Ошибка экспорта ответов: " + ex.Message; }
    }

    private static IEnumerable<CategoryItem> GetPresetCategories()
    {
        return new[]
        {
            new CategoryItem { Id = (int)BuiltInCategory.OST_DuctCurves, Name = Loc.Get("Category_Ducts") },
            new CategoryItem { Id = (int)BuiltInCategory.OST_PipeCurves, Name = Loc.Get("Category_Pipes") },
            new CategoryItem { Id = (int)BuiltInCategory.OST_CableTray, Name = Loc.Get("Category_CableTrays") },
            new CategoryItem { Id = (int)BuiltInCategory.OST_Conduit, Name = Loc.Get("Category_Conduits") },
            new CategoryItem { Id = (int)BuiltInCategory.OST_StructuralFraming, Name = Loc.Get("Category_StructuralFraming") },
            new CategoryItem { Id = (int)BuiltInCategory.OST_StructuralColumns, Name = Loc.Get("Category_StructuralColumns") },
            new CategoryItem { Id = (int)BuiltInCategory.OST_Floors, Name = Loc.Get("Category_Floors") },
            new CategoryItem { Id = (int)BuiltInCategory.OST_Walls, Name = Loc.Get("Category_Walls") },
            new CategoryItem { Id = (int)BuiltInCategory.OST_Ceilings, Name = Loc.Get("Category_Ceilings") }
        };
    }

    private static void Run(UIApplication ui, ClashSettings settings, ClashViewModel vm)
    {
        var doc = ui.ActiveUIDocument?.Document;
        if (doc == null)
        {
            vm.Status = Loc.Get("Status_NoDocument");
            return;
        }

        var categoryA = (BuiltInCategory)settings.LeftCategoryId;
        var categoryB = (BuiltInCategory)settings.RightCategoryId;
        var elementsA = Collect(doc, categoryA);
        var elementsB = Collect(doc, categoryB);
        if (elementsA.Count == 0 || elementsB.Count == 0)
        {
            vm.Status = Loc.Get("Clash_NoElementsInCategories");
            return;
        }

        vm.Busy = true;
        try
        {
            var rows = new List<ClashRow>();
            var done = 0;
            foreach (var elementA in elementsA)
            {
                done++;
                if (done % 5 == 0)
                {
                    vm.ReportProgress(done, elementsA.Count, Loc.Format("Clash_CheckProgress", done, elementsA.Count));
                    if (vm.CancelRequested)
                        break;
                }

                ElementIntersectsElementFilter filter;
                try
                {
                    filter = new ElementIntersectsElementFilter(elementA);
                }
                catch
                {
                    continue;
                }

                foreach (var elementB in elementsB)
                {
                    if (elementA.Id == elementB.Id)
                        continue;
                    if (!MepUtils.BoundingBoxesIntersect(elementA, elementB))
                        continue;

                    try
                    {
                        if (!filter.PassesFilter(elementB))
                            continue;
                    }
                    catch
                    {
                        continue;
                    }

                    rows.Add(new ClashRow
                    {
                        TestName = Loc.Get("Clash_TabRevit"),
                        ClashName = Loc.Get("Clash_SectionBoxPrefix") + (rows.Count + 1),
                        ClashStatus = "new",
                        AId = Ids.GetValue(elementA.Id),
                        BId = Ids.GetValue(elementB.Id),
                        AName = MepUtils.ElementName(elementA),
                        BName = MepUtils.ElementName(elementB),
                        ASystem = MepUtils.SystemName(elementA),
                        BSystem = MepUtils.SystemName(elementB),
                        AModel = doc.Title,
                        BModel = doc.Title,
                        Level = MepUtils.LevelName(doc, elementA)
                    });
                }
            }

            vm.SetClashes(rows);
            if (vm.CancelRequested)
                vm.Status = Loc.Format("Clash_CancelledCount", rows.Count);
        }
        finally
        {
            vm.Busy = false;
        }
    }

    private static List<Element> Collect(Document doc, BuiltInCategory category)
    {
        return new FilteredElementCollector(doc)
            .OfCategory(category)
            .WhereElementIsNotElementType()
            .Where(e => e.get_BoundingBox(null) != null)
            .ToList();
    }

    private static void Select(UIApplication ui, ClashRow row)
    {
        if (row == null)
            return;
        var uidoc = ui.ActiveUIDocument;
        if (uidoc == null)
            return;

        try
        {
            var resolved = ResolveRow(uidoc.Document, row);
            var ids = SelectionIds(resolved);
            if (ids.Count == 0)
                throw new InvalidOperationException(UnresolvedMessage(row));
            uidoc.Selection.SetElementIds(ids);
            uidoc.ShowElements(ids);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(Loc.Get("Error_CannotSelectElements") + ex.Message,
                Loc.Get("Tx_Clash"), System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
        }
    }

    private static void ShowView(UIApplication ui, ClashRow row, bool isolate)
    {
        if (row == null)
            return;
        var uidoc = ui.ActiveUIDocument;
        var doc = uidoc?.Document;
        if (doc == null)
            return;

        try
        {
            var resolved = ResolveRow(doc, row);
            var ids = SelectionIds(resolved);
            if (ids.Count == 0)
                throw new InvalidOperationException(UnresolvedMessage(row));

            var familyType = ViewUtils.Get3dViewFamilyType(doc);
            if (familyType == null)
                throw new InvalidOperationException(Loc.Get("Systems3d_No3dViewType"));

            View3D view;
            using (var tx = new Transaction(doc, Loc.Get("Tx_ClashSectionBox")))
            {
                tx.Start();
                view = new FilteredElementCollector(doc)
                    .OfClass(typeof(View3D)).Cast<View3D>()
                    .FirstOrDefault(v => !v.IsTemplate && v.Name == ClashViewName);
                if (view == null)
                {
                    view = View3D.CreateIsometric(doc, familyType.Id);
                    view.Name = ClashViewName;
                }

                var box = UnionHostBoundingBox(resolved) ?? PointBoundingBox(row);
                if (box == null)
                    throw new InvalidOperationException(Loc.Get("Clash_CannotGetGeometry"));
                view.SetSectionBox(box);
                tx.Commit();
            }

            uidoc.ActiveView = view;
            if (view.IsTemporaryHideIsolateActive())
                view.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);
            if (isolate)
                view.IsolateElementsTemporary(ids);
            uidoc.Selection.SetElementIds(ids);
            if (resolved.All(r => r.Link == null))
                uidoc.ShowElements(ids);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(Loc.Get("Clash_CannotBuildView") + ex.Message,
                Loc.Get("Tx_Clash"), System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
        }
    }

    private static void AutoCheck(UIApplication ui, ClashRow row)
    {
        if (row == null) return;
        try
        {
            if (!string.Equals(row.Kind, "Hard", StringComparison.OrdinalIgnoreCase))
            {
                NeedsRecheck(row, "Метод Clearance, Conservative или Duplicates нельзя воспроизвести предварительной проверкой Revit.");
                return;
            }
            var doc = ui.ActiveUIDocument?.Document;
            if (doc == null)
            {
                NeedsRecheck(row, "Нет активного документа Revit.");
                return;
            }
            var left = ResolveGeometry(doc, row.AId, row.AUniqueId, row.AModel, row.ALinkInstanceId, Transform.Identity,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase)).ToList();
            var right = ResolveGeometry(doc, row.BId, row.BUniqueId, row.BModel, row.BLinkInstanceId, Transform.Identity,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase)).ToList();
            if (left.Count != 1 || right.Count != 1 || left[0].DataUnavailable || right[0].DataUnavailable ||
                left[0].Element == null || right[0].Element == null)
            {
                NeedsRecheck(row, "Элемент удалён, связь выгружена или сопоставление неоднозначно.");
                return;
            }
            if (left[0].Element.Id == right[0].Element.Id && left[0].Element.Document.Title == right[0].Element.Document.Title)
            {
                NeedsRecheck(row, "Обе стороны указывают на один элемент; самосравнение не доказывает исправление.");
                return;
            }
            var boxA = GeometryBoundingBox(left[0]);
            var boxB = GeometryBoundingBox(right[0]);
            if (boxA == null || boxB == null)
            {
                NeedsRecheck(row, "Габариты или геометрия недоступны.");
                return;
            }
            var intersects = BoxesIntersect(boxA, boxB) && SolidsIntersect(left[0], right[0]);
            row.ResponseMethod = "automatic";
            row.ResponseCreatedAt = DateTime.UtcNow;
            if (intersects)
            {
                row.AutoCheckResult = "Предварительно: пересечение сохраняется. Решение «Отработано» не предлагается.";
                row.ProposedStatus = "Active";
                row.Decision = EngineerDecisionReason.NeedsClarification;
            }
            else
            {
                row.AutoCheckResult = "Предварительно: пересечение не обнаружено. Предложено «Отработано»; окончательно подтверждает повторный сопоставимый тест Manage.";
                row.ProposedStatus = "Resolved";
                row.Decision = EngineerDecisionReason.WorkCompleted;
                if (string.IsNullOrWhiteSpace(row.ResponseComment)) row.ResponseComment = "Предварительная геометрическая проверка Revit: пересечение не обнаружено.";
            }
        }
        catch (Exception ex)
        {
            NeedsRecheck(row, "Проверка геометрии недоступна: " + ex.Message);
        }
    }

    private static void NeedsRecheck(ClashRow row, string reason)
    {
        row.AutoCheckResult = "Требуется перепроверка. " + reason;
        row.ProposedStatus = "Reviewed";
        row.Decision = EngineerDecisionReason.NeedsClarification;
        row.ResponseMethod = "automatic";
    }

    internal class ResolvedElement
    {
        public Element Element;
        public RevitLinkInstance Link;
        public Transform HostTransform = Transform.Identity;
        public bool DataUnavailable;
    }

    internal static IEnumerable<ResolvedElement> ResolveGeometry(Document host, long id, string uniqueId, string modelName,
        string linkInstanceId, Transform transform, ISet<string> visited)
    {
        var hostMatch = ModelNamesEqual(modelName, host.Title) || ModelNamesEqual(modelName, host.PathName);
        if (hostMatch || string.IsNullOrWhiteSpace(modelName))
        {
            Element element = null;
            if (!string.IsNullOrWhiteSpace(uniqueId)) element = host.GetElement(uniqueId);
            if (element == null && id > 0) element = host.GetElement(Ids.Of(id));
            if (element != null) yield return new ResolvedElement { Element = element, HostTransform = transform };
            if (hostMatch) yield break;
        }

        var links = new FilteredElementCollector(host).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>().ToList();
        foreach (var link in links)
        {
            if (!string.IsNullOrWhiteSpace(linkInstanceId) && Ids.GetValue(link.Id).ToString() != linkInstanceId) continue;
            var linkedDoc = link.GetLinkDocument();
            var typeName = (host.GetElement(link.GetTypeId()) as RevitLinkType)?.Name;
            var match = ModelNamesEqual(modelName, linkedDoc?.Title) || ModelNamesEqual(modelName, linkedDoc?.PathName) ||
                        ModelNamesEqual(modelName, typeName) || ModelNamesEqual(modelName, link.Name);
            var nextTransform = transform.Multiply(link.GetTotalTransform());
            if (match)
            {
                if (linkedDoc == null)
                {
                    yield return new ResolvedElement { Link = link, HostTransform = nextTransform, DataUnavailable = true };
                    continue;
                }
                Element element = null;
                if (!string.IsNullOrWhiteSpace(uniqueId)) element = linkedDoc.GetElement(uniqueId);
                if (element == null && id > 0) element = linkedDoc.GetElement(Ids.Of(id));
                if (element != null) yield return new ResolvedElement { Element = element, Link = link, HostTransform = nextTransform };
                else yield return new ResolvedElement { Link = link, HostTransform = nextTransform, DataUnavailable = true };
                continue;
            }
            if (linkedDoc == null || !string.IsNullOrWhiteSpace(linkInstanceId)) continue;
            var key = host.Title + ":" + Ids.GetValue(link.Id) + ":" + linkedDoc.Title;
            if (!visited.Add(key)) continue;
            foreach (var nested in ResolveGeometry(linkedDoc, id, uniqueId, modelName, "", nextTransform, visited)) yield return nested;
        }
    }

    private static BoundingBoxXYZ GeometryBoundingBox(ResolvedElement item)
    {
        var box = item.Element?.get_BoundingBox(null);
        if (box == null) return null;
        var transform = item.HostTransform ?? Transform.Identity;
        var points = new List<XYZ>();
        foreach (var z in new[] { box.Min.Z, box.Max.Z })
            foreach (var y in new[] { box.Min.Y, box.Max.Y })
                foreach (var x in new[] { box.Min.X, box.Max.X }) points.Add(transform.OfPoint(new XYZ(x, y, z)));
        return new BoundingBoxXYZ
        {
            Transform = Transform.Identity,
            Min = new XYZ(points.Min(point => point.X), points.Min(point => point.Y), points.Min(point => point.Z)),
            Max = new XYZ(points.Max(point => point.X), points.Max(point => point.Y), points.Max(point => point.Z)),
        };
    }

    private static bool BoxesIntersect(BoundingBoxXYZ a, BoundingBoxXYZ b)
    {
        return a.Min.X <= b.Max.X && a.Max.X >= b.Min.X && a.Min.Y <= b.Max.Y && a.Max.Y >= b.Min.Y && a.Min.Z <= b.Max.Z && a.Max.Z >= b.Min.Z;
    }

    private static bool SolidsIntersect(ResolvedElement left, ResolvedElement right)
    {
        var solidsA = GeometrySolids(left);
        var solidsB = GeometrySolids(right);
        if (solidsA.Count == 0 || solidsB.Count == 0) throw new InvalidOperationException("Твёрдотельная геометрия недоступна.");
        foreach (var solidA in solidsA)
            foreach (var solidB in solidsB)
            {
                var intersection = BooleanOperationsUtils.ExecuteBooleanOperation(solidA, solidB, BooleanOperationsType.Intersect);
                if (intersection != null && intersection.Volume > 1e-9) return true;
            }
        return false;
    }

    private static List<Solid> GeometrySolids(ResolvedElement item)
    {
        var options = new Options { ComputeReferences = false, IncludeNonVisibleObjects = true, DetailLevel = ViewDetailLevel.Fine };
        var geometry = item.Element.get_Geometry(options);
        var result = new List<Solid>();
        CollectSolids(geometry, item.HostTransform ?? Transform.Identity, result);
        return result;
    }

    private static void CollectSolids(GeometryElement geometry, Transform transform, ICollection<Solid> result)
    {
        if (geometry == null) return;
        foreach (var obj in geometry)
        {
            if (obj is Solid solid && solid.Volume > 1e-9)
            {
                result.Add(transform.IsIdentity ? solid : SolidUtils.CreateTransformed(solid, transform));
            }
            else if (obj is GeometryInstance instance)
            {
                // GetInstanceGeometry already applies the instance transform in its owning model.
                CollectSolids(instance.GetInstanceGeometry(), transform, result);
            }
            else if (obj is GeometryElement nested)
            {
                CollectSolids(nested, transform, result);
            }
        }
    }

    private static List<ResolvedElement> ResolveRow(Document doc, ClashRow row)
    {
        var left = ResolveGeometry(doc, row.AId, row.AUniqueId, row.AModel, row.ALinkInstanceId, Transform.Identity,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)).ToList();
        var right = ResolveGeometry(doc, row.BId, row.BUniqueId, row.BModel, row.BLinkInstanceId, Transform.Identity,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)).ToList();
        if (left.Count != 1 || right.Count != 1 || left[0].DataUnavailable || right[0].DataUnavailable ||
            left[0].Element == null || right[0].Element == null)
            throw new InvalidOperationException("Элементы не найдены однозначно по ModelId, UniqueId и экземпляру связи. Проверьте загрузку связей и актуальность XML.");
        return left.Concat(right).ToList();
    }

    private static IEnumerable<ResolvedElement> Resolve(Document host, long id, string modelName)
    {
        if (id <= 0)
            yield break;

        var hostMatch = ModelNamesEqual(modelName, host.Title) || ModelNamesEqual(modelName, host.PathName);
        if (hostMatch || string.IsNullOrWhiteSpace(modelName))
        {
            var element = host.GetElement(Ids.Of(id));
            if (element != null)
            {
                yield return new ResolvedElement { Element = element };
                yield break;
            }
        }

        var links = new FilteredElementCollector(host)
            .OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>().ToList();
        var matched = false;
        foreach (var link in links)
        {
            var linkedDoc = link.GetLinkDocument();
            var typeName = (host.GetElement(link.GetTypeId()) as RevitLinkType)?.Name;
            if (!ModelNamesEqual(modelName, linkedDoc?.Title)
                && !ModelNamesEqual(modelName, linkedDoc?.PathName)
                && !ModelNamesEqual(modelName, typeName)
                && !ModelNamesEqual(modelName, link.Name))
                continue;

            matched = true;
            var linkedElement = linkedDoc?.GetElement(Ids.Of(id));
            yield return new ResolvedElement { Element = linkedElement ?? link, Link = link };
        }

        if (matched || hostMatch)
            yield break;

        var hostElement = host.GetElement(Ids.Of(id));
        if (hostElement != null)
        {
            yield return new ResolvedElement { Element = hostElement };
            yield break;
        }

        foreach (var link in links)
        {
            var linkedElement = link.GetLinkDocument()?.GetElement(Ids.Of(id));
            if (linkedElement != null)
                yield return new ResolvedElement { Element = linkedElement, Link = link };
        }
    }

    private static string NormalizeModelName(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "";
        var text = value.Trim().Replace('\\', '/');
        var instanceSuffix = text.IndexOf(" : ", StringComparison.Ordinal);
        if (instanceSuffix > 0)
            text = text.Substring(0, instanceSuffix);
        text = text.Split('/').Last();
        foreach (var extension in new[] { ".nwc", ".rvt", ".nwd", ".nwf", ".ifc" })
            if (text.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                return text.Substring(0, text.Length - extension.Length).Trim();
        return text.Trim();
    }

    private static bool ModelNamesEqual(string left, string right)
    {
        var a = NormalizeModelName(left);
        var b = NormalizeModelName(right);
        return a.Length > 0 && b.Length > 0 && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private static List<ElementId> SelectionIds(IEnumerable<ResolvedElement> resolved)
    {
        var seen = new HashSet<long>();
        var result = new List<ElementId>();
        foreach (var item in resolved)
        {
            var element = item.Link ?? item.Element;
            if (element == null || !seen.Add(Ids.GetValue(element.Id)))
                continue;
            result.Add(element.Id);
        }
        return result;
    }

    private static BoundingBoxXYZ UnionHostBoundingBox(IEnumerable<ResolvedElement> elements)
    {
        BoundingBoxXYZ result = null;
        foreach (var item in elements)
        {
            var box = HostBoundingBox(item);
            if (box == null)
                continue;
            if (result == null)
            {
                result = new BoundingBoxXYZ { Min = box.Min, Max = box.Max, Transform = Transform.Identity };
            }
            else
            {
                result.Min = new XYZ(Math.Min(result.Min.X, box.Min.X), Math.Min(result.Min.Y, box.Min.Y), Math.Min(result.Min.Z, box.Min.Z));
                result.Max = new XYZ(Math.Max(result.Max.X, box.Max.X), Math.Max(result.Max.Y, box.Max.Y), Math.Max(result.Max.Z, box.Max.Z));
            }
        }

        if (result != null)
        {
            result.Min = new XYZ(result.Min.X - 2, result.Min.Y - 2, result.Min.Z - 2);
            result.Max = new XYZ(result.Max.X + 2, result.Max.Y + 2, result.Max.Z + 2);
        }
        return result;
    }

    private static BoundingBoxXYZ HostBoundingBox(ResolvedElement item)
    {
        var box = item.Element?.get_BoundingBox(null);
        if (box == null && item.Link != null)
            box = item.Link.get_BoundingBox(null);
        if (box == null)
            return null;
        var transform = item.HostTransform ?? Transform.Identity;
        if (transform.IsIdentity) return new BoundingBoxXYZ { Min = box.Min, Max = box.Max, Transform = Transform.Identity };
        var points = new List<XYZ>();
        foreach (var z in new[] { box.Min.Z, box.Max.Z })
            foreach (var y in new[] { box.Min.Y, box.Max.Y })
                foreach (var x in new[] { box.Min.X, box.Max.X })
                    points.Add(transform.OfPoint(new XYZ(x, y, z)));
        return new BoundingBoxXYZ
        {
            Transform = Transform.Identity,
            Min = new XYZ(points.Min(p => p.X), points.Min(p => p.Y), points.Min(p => p.Z)),
            Max = new XYZ(points.Max(p => p.X), points.Max(p => p.Y), points.Max(p => p.Z))
        };
    }

    private static BoundingBoxXYZ PointBoundingBox(ClashRow row)
    {
        if (!row.PointXFeet.HasValue || !row.PointYFeet.HasValue || !row.PointZFeet.HasValue)
            return null;
        var point = new XYZ(row.PointXFeet.Value, row.PointYFeet.Value, row.PointZFeet.Value);
        return new BoundingBoxXYZ
        {
            Transform = Transform.Identity,
            Min = new XYZ(point.X - 5, point.Y - 5, point.Z - 5),
            Max = new XYZ(point.X + 5, point.Y + 5, point.Z + 5)
        };
    }

    private static string UnresolvedMessage(ClashRow row)
    {
        return Loc.Format("Clash_ElementsNotFound", row.AId, row.AModel, row.BId, row.BModel) +
               Loc.Get("Export_OpenLinksHint");
    }

    private static void ExportExcel(ClashViewModel vm, IEnumerable<ClashRow> rows)
    {
        var list = rows?.ToList();
        if (list == null || list.Count == 0)
            return;

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "Excel (*.xlsx)|*.xlsx",
            FileName = "Clashes_" + DateTime.Now.ToString("yyyy-MM-dd") + ".xlsx",
            Title = Loc.Get("Common_SaveReport")
        };
        if (dialog.ShowDialog() != true)
            return;

        try
        {
            using var workbook = new XLWorkbook();
            var worksheet = workbook.Worksheets.Add(Loc.Get("Common_Clashes"));
            var headers = new[]
            {
                Loc.Get("Clash_Test"), Loc.Get("Clash_Conflict"), Loc.Get("Common_Status"), Loc.Get("Common_Group"), Loc.Get("Common_Description"),
                "ID A", Loc.Get("Clash_ElementA"), Loc.Get("Clash_ModelA"), Loc.Get("Aero_SystemA"),
                "ID B", Loc.Get("Clash_ElementB"), Loc.Get("Clash_ModelB"), Loc.Get("Aero_SystemB"), Loc.Get("Common_LevelSingular")
            };
            for (var i = 0; i < headers.Length; i++)
                worksheet.Cell(1, i + 1).Value = headers[i];
            worksheet.Row(1).Style.Font.Bold = true;

            for (var i = 0; i < list.Count; i++)
            {
                var row = list[i];
                var cells = new[]
                {
                    row.TestName, row.ClashName, row.ClashStatus, row.GroupName, row.Description,
                    row.AId.ToString(), row.AName, row.AModel, row.ASystem,
                    row.BId.ToString(), row.BName, row.BModel, row.BSystem, row.Level
                };
                for (var j = 0; j < cells.Length; j++)
                    worksheet.Cell(i + 2, j + 1).Value = cells[j] ?? "";
            }

            worksheet.Columns().AdjustToContents();
            workbook.SaveAs(dialog.FileName);
            vm.Status = Loc.Get("Common_ReportSaved") + dialog.FileName;
        }
        catch (Exception ex)
        {
            vm.Status = Loc.Get("Error_ExcelExport") + ex.Message;
        }
    }
}
