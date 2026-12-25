using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Settings;
using NPlugin.Infrastructure;
using NPlugin.UI.ViewModels;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Services;

/// <summary>
/// Вкладка «Конструкции» (ТЗ п. 3.5): автоанализ фактически используемых типов семейств,
/// ручное управление перечнем, утверждение режима, предпросмотр сбора (логика B).
/// </summary>
public class ConstructionService
{
    private readonly HeatLossProfile _profile;
    private readonly SessionLog _log;
    private string _lastPreviewSignature = "";

    public ConstructionService(HeatLossProfile profile, SessionLog log)
    {
        _profile = profile;
        _log = log;
    }

    /// <summary>Утверждение режима = выбор режима (ТЗ п. 3.5.5); далее — предпросмотр сбора.</summary>
    public void Approve(UIApplication ui, ConstructionsViewModel vm)
    {
        _profile.ConstructionsMode = vm.Mode;
        Preview(ui, vm);
    }

    /// <summary>Автоанализ: фактически используемые типы семейств по категориям (модель АР и выбранные связи).</summary>
    public void AutoAnalyze(UIApplication ui, ConstructionsViewModel vm)
    {
        vm.SetBusy(true);
        try
        {
            var assigned = RefreshTypes(ui);
            if (assigned == null)
            {
                System.Windows.MessageBox.Show(Loc.Get("Heat_ArModelNotFoundOpen"), Loc.Get("Title_HeatLoss"));
                return;
            }

            vm.ReplaceTypes(assigned);
            _log.Warn(Loc.Get("Heat_AutoAnalysisFound") + assigned.Count + Loc.Get("Heat_CodesAssignedSuffix") + assigned.Count + ".");
        }
        finally
        {
            vm.SetBusy(false);
        }
    }

    /// <summary>Пересборка перечня типов автоанализом без UI (самотест, синхронизация профиля).
    /// null — модель АР не найдена.</summary>
    public List<ConstructionTypeDef> RefreshTypes(UIApplication ui)
    {
        var hostDoc = ui.ActiveUIDocument?.Document;
        var ar = hostDoc == null ? null : ArSource.Resolve(ui, _profile.ModelPath, hostDoc, _profile.ModelLinkInstanceId);
        if (ar?.Doc == null)
            return null;

        var linkedPaths = _profile.LinkedModelPaths.Count > 0
            ? _profile.LinkedModelPaths
            : SpaceService.AllLinkedModelPaths(hostDoc);
        var used = CollectUsedTypes(hostDoc, ar, linkedPaths)
            .OrderBy(u => u.Kind)
            .ThenBy(u => u.FamilyType, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return ConstructionTypeAutoAssign.AutoAssign(_profile.ConstructionTypes, used);
    }

    /// <summary>Предпросмотр сбора: число сегментов по утверждённым типам и список неутверждённых (хостовые пространства).</summary>
    public void Preview(UIApplication ui, ConstructionsViewModel vm)
    {
        var hostDoc = ui.ActiveUIDocument?.Document;
        if (hostDoc == null)
            return;

        var signature = string.Join(";", _profile.ConstructionTypes.Select(t => t.Code + t.Approved + t.FamilyType + t.CategoryId))
                        + "|" + _profile.Dimensions;
        if (signature == _lastPreviewSignature && !string.IsNullOrEmpty(vm.PreviewText))
            return; // вкладка активирована повторно без изменений перечня

        vm.SetBusy(true);
        try
        {
            var result = new ConstructionCollector(_profile, _log).Collect(hostDoc);
            vm.SetPreview(result.Segments.Count, result.Unapproved);
            _lastPreviewSignature = signature;
        }
        finally
        {
            vm.SetBusy(false);
        }
    }

    private IEnumerable<UsedTypeInfo> CollectUsedTypes(Document hostDoc, ArSource ar, List<string> linkedPaths)
    {
        var docs = new List<Document> { ar.Doc };
        foreach (var link in ArSource.LinksOf(hostDoc))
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

            if (linkDoc != null && linkedPaths.Contains(linkDoc.PathName, StringComparer.OrdinalIgnoreCase))
                docs.Add(linkDoc);
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var doc in docs)
        {
            foreach (var used in CollectUsedTypes(doc))
            {
                if (seen.Add(used.Kind + "|" + used.FamilyType))
                    yield return used;
            }
        }
    }

    private static IEnumerable<UsedTypeInfo> CollectUsedTypes(Document doc)
    {
        var wallTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var wall in new FilteredElementCollector(doc).OfClass(typeof(Wall)).Cast<Wall>())
        {
            var type = doc.GetElement(wall.GetTypeId()) as WallType;
            if (type != null && wallTypes.Add(type.Name))
                yield return new UsedTypeInfo { FamilyType = type.Name, Kind = ConstructionKind.Wall, CategoryId = (int)BuiltInCategory.OST_Walls };
        }

        var floorTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var floor in new FilteredElementCollector(doc).OfClass(typeof(Floor)).Cast<Floor>())
        {
            var type = doc.GetElement(floor.GetTypeId()) as FloorType;
            if (type != null && floorTypes.Add(type.Name))
                yield return new UsedTypeInfo { FamilyType = type.Name, Kind = ConstructionKind.Floor, CategoryId = (int)BuiltInCategory.OST_Floors };
        }

        var roofTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var roof in new FilteredElementCollector(doc).OfClass(typeof(RoofBase)).Cast<RoofBase>())
        {
            var type = doc.GetElement(roof.GetTypeId()) as RoofType;
            if (type != null && roofTypes.Add(type.Name))
                yield return new UsedTypeInfo { FamilyType = type.Name, Kind = ConstructionKind.Roof, CategoryId = (int)BuiltInCategory.OST_Roofs };
        }

        var symbolNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var instance in new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>())
        {
            var categoryId = instance.Category?.Id;
            if (categoryId == null)
                continue;

            var symbol = doc.GetElement(instance.GetTypeId()) as FamilySymbol;
            if (symbol == null)
                continue;

            ConstructionKind? kind = null;
            if (categoryId == new ElementId((int)BuiltInCategory.OST_Windows))
            {
                // Витражное остекление (семейства «…Витраж…») — наружная стена по эталону, а не окно.
                kind = instance.Host is RoofBase
                    ? ConstructionKind.Skylight
                    : (symbol.Name.IndexOf("витраж", StringComparison.OrdinalIgnoreCase) >= 0
                        ? ConstructionKind.Wall
                        : ConstructionKind.Window);
            }
            else if (categoryId == new ElementId((int)BuiltInCategory.OST_CurtainWallPanels))
                kind = ConstructionKind.Wall; // витраж — наружная стена (по эталону), панели — её сегменты
            else if (categoryId == new ElementId((int)BuiltInCategory.OST_Doors))
                kind = ConstructionKind.Door;

            if (!kind.HasValue || !symbolNames.Add(kind.Value + "|" + symbol.Name))
                continue;

            yield return new UsedTypeInfo
            {
                FamilyType = symbol.Name,
                Kind = kind.Value,
                CategoryId = CategoryIdOf(instance),
            };
        }
    }

    private static int CategoryIdOf(Element element)
    {
#if REVIT2026
        return element.Category == null ? 0 : (int)element.Category.Id.Value;
#else
        return element.Category == null ? 0 : element.Category.Id.IntegerValue;
#endif
    }
}
