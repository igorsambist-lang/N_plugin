using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using ClosedXML.Excel;
using NPlugin.Core;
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
        vm.ExportExcelRequested += rows => ExportExcel(vm, rows);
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

    private class ResolvedElement
    {
        public Element Element;
        public RevitLinkInstance Link;
    }

    private static List<ResolvedElement> ResolveRow(Document doc, ClashRow row)
    {
        var result = new List<ResolvedElement>();
        result.AddRange(Resolve(doc, row.AId, row.AModel));
        result.AddRange(Resolve(doc, row.BId, row.BModel));
        return result;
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
        if (item.Link == null || item.Element == item.Link)
            return new BoundingBoxXYZ { Min = box.Min, Max = box.Max, Transform = Transform.Identity };

        var transform = item.Link.GetTotalTransform();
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
