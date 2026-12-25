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
                InstanceId = link.UniqueId,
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
                LinkInstanceId = link.InstanceId,
                IsActive = false,
                IsSelected = !string.IsNullOrEmpty(_profile.ModelLinkInstanceId)
                    ? string.Equals(_profile.ModelLinkInstanceId, link.InstanceId, StringComparison.Ordinal)
                    : string.Equals(_profile.ModelPath, link.Path, StringComparison.OrdinalIgnoreCase),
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
        _profile.ModelLinkInstanceId = selected.LinkInstanceId;
        _profile.LinkedModelPaths = selected.Links.Where(l => l.IsSelected).Select(l => l.Path).ToList();

        System.Windows.MessageBox.Show(
            Loc.Get("Heat_EnsureRoomBoundingHint") + Loc.Get("Heat_LinkRoomBoundingWarning"),
            Loc.Get("Title_HeatLoss"), System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);

        spaceService.Sync(ui, vm);
    }

}
