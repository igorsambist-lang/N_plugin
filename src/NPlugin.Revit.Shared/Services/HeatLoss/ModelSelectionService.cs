using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using NPlugin.Core.HeatLoss.Settings;
using NPlugin.Infrastructure;
using NPlugin.UI.ViewModels;
using NPlugin.UI.Views.HeatLoss;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Services;

/// <summary>
/// Выбор модели АР и связанных моделей (ТЗ п. 3.1): список открытых документов и связей,
/// сохранение выбора, проверка/автовключение «Границ помещения» (Room Bounding) у связей.
/// </summary>
public class ModelSelectionService
{
    private readonly HeatLossProfile _profile;
    private readonly SessionLog _log;

    public ModelSelectionService(HeatLossProfile profile, SessionLog log)
    {
        _profile = profile;
        _log = log;
    }

    public void Run(UIApplication ui, ExplicationViewModel vm, SpaceService spaceService)
    {
        var hostDoc = ui.ActiveUIDocument?.Document;
        if (hostDoc == null)
        {
            System.Windows.MessageBox.Show(Loc.Get("Status_NoDocument"), Loc.Get("Title_HeatLoss"));
            return;
        }

        // Связи хоста — источники ограждающих конструкций (границы пространств читаются через хост).
        var hostLinks = new List<LinkedModelOption>();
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

            if (linkDoc == null)
                continue; // связь не загружена

            hostLinks.Add(new LinkedModelOption
            {
                Name = link.Name,
                Path = linkDoc.PathName,
                RoomBounding = null, // API Revit не отдаёт флаг Room Bounding у связей
                IsSelected = _profile.LinkedModelPaths.Count == 0
                             || _profile.LinkedModelPaths.Contains(linkDoc.PathName, StringComparer.OrdinalIgnoreCase),
            });
        }

        // Кандидаты в модель АР: активный документ и его связи (ТЗ п. 3.1.3 — анализ из связанной модели АР).
        var documents = new List<ArDocumentOption>();
        documents.Add(new ArDocumentOption
        {
            Title = hostDoc.Title,
            Path = hostDoc.PathName,
            IsActive = true,
            IsSelected = string.IsNullOrEmpty(_profile.ModelPath)
                         || string.Equals(_profile.ModelPath, hostDoc.PathName, StringComparison.OrdinalIgnoreCase),
        });
        foreach (var link in hostLinks)
        {
            documents.Add(new ArDocumentOption
            {
                Title = link.Name + Loc.Get("Common_LinkSuffix"),
                Path = link.Path,
                IsActive = false,
                IsSelected = string.Equals(_profile.ModelPath, link.Path, StringComparison.OrdinalIgnoreCase),
            });
        }

        foreach (var option in documents)
        {
            foreach (var link in hostLinks)
                option.Links.Add(link);
        }

        var dialog = new ModelSelectionWindow(new ModelSelectionViewModel(documents));
        if (dialog.ShowDialog() != true)
            return;

        var selected = documents.FirstOrDefault(d => d.IsSelected);
        if (selected == null)
            return;

        _profile.ModelPath = selected.Path;
        _profile.LinkedModelPaths = selected.Links.Where(l => l.IsSelected).Select(l => l.Path).ToList();

        var isActiveDoc = string.Equals(selected.Path, hostDoc.PathName, StringComparison.OrdinalIgnoreCase);
        if (isActiveDoc)
        {
            EnsureRoomBounding(hostDoc, selected.Links.Count);
        }
        else
        {
            System.Windows.MessageBox.Show(
                Loc.Get("Heat_ArLinkOpenQuote") + selected.Title + Loc.Get("Heat_ReadOnlySuffix")
                + Loc.Get("Heat_EnsureRoomBoundingHint")
                + Loc.Get("Heat_LinkRoomBoundingWarning"),
                Loc.Get("Title_HeatLoss"), System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
        }

        spaceService.Sync(ui, vm);
    }

    /// <summary>
    /// Проверка/включение «Границ помещения» (ТЗ п. 3.1.2): у типов стен модели АР — автоматически;
    /// флаг Room Bounding у RVT-связей недоступен в публичном API Revit 2022–2026 — пользователь
    /// информируется о ручной проверке («Управление связями»).
    /// </summary>
    private void EnsureRoomBounding(Document doc, int linkCount)
    {
        var enabled = 0;
        using (var tx = new Transaction(doc, Loc.Get("Tx_RoomBounding")))
        {
            tx.Start();
            foreach (var wallType in new FilteredElementCollector(doc).OfClass(typeof(WallType)).Cast<WallType>())
            {
                var parameter = wallType.get_Parameter(BuiltInParameter.WALL_ATTR_ROOM_BOUNDING);
                if (parameter == null || parameter.AsInteger() != 0)
                    continue;

                try
                {
                    parameter.Set(1);
                    enabled++;
                }
                catch (Exception ex)
                {
                    _log.Warn(Loc.Get("Heat_CannotEnableRoomBounding") + wallType.Name + "»: " + ex.Message);
                }
            }

            tx.Commit();
        }

        if (linkCount > 0)
        {
            System.Windows.MessageBox.Show(
                Loc.Get("Heat_LinkRoomBoundingApiNote")
                + (enabled > 0 ? Loc.Get("Heat_WallTypesRoomBoundingEnabled") + enabled + "." : ""),
                Loc.Get("Title_HeatLoss"), System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
        }
    }
}
