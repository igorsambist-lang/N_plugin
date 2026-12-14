using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using NPlugin.Core.HeatLoss.Settings;
using NPlugin.Infrastructure;
using NPlugin.UI.ViewModels;
using NPlugin.UI.Views.HeatLoss;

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
            System.Windows.MessageBox.Show("Нет активного документа.", "N Plugin — Теплопотери");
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
                Title = link.Name + " (связь)",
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
                "Модель АР — связь «" + selected.Title + "» (только чтение).\n"
                + "Убедитесь, что в файле АР у типов стен включены «Границы помещения» (Изменить тип → Границы помещения), "
                + "а у связи в «Управление связями» включён флаг «Границы помещения» — без него пространства не получат границы.",
                "N Plugin — Теплопотери", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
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
        using (var tx = new Transaction(doc, "N Plugin — границы помещения"))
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
                    _log.Warn("Не удалось включить «Границы помещения» у типа стен «" + wallType.Name + "»: " + ex.Message);
                }
            }

            tx.Commit();
        }

        if (linkCount > 0)
        {
            System.Windows.MessageBox.Show(
                "Флаг «Границы помещения» у RVT-связей недоступен через API Revit: проверьте его вручную в «Управление связями»."
                + (enabled > 0 ? "\nТипам стен модели АР границы помещения включены: " + enabled + "." : ""),
                "N Plugin — Теплопотери", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
        }
    }
}
