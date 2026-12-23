using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using NPlugin.UI.Infrastructure;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.UI.ViewModels;

/// <summary>Связанная модель в диалоге выбора (ТЗ п. 3.1.1).</summary>
public class LinkedModelOption : ViewModelBase
{
    public string Name { get; set; }
    public string Path { get; set; }
    public string InstanceId { get; set; }

    /// <summary>
    /// Включены ли «Границы помещения» у связи (Room Bounding). API Revit не позволяет ни проверить,
    /// ни включить этот флаг у RVT-связей (доступно только в UI «Управление связями») — null = неизвестно.
    /// </summary>
    public bool? RoomBounding { get; set; }

    private bool _isSelected = true;
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

/// <summary>Открытый документ Revit как кандидат в модель АР.</summary>
public class ArDocumentOption : ViewModelBase
{
    public string Title { get; set; }
    public string Path { get; set; }
    public string LinkInstanceId { get; set; }

    /// <summary>Активный документ (предлагается по умолчанию).</summary>
    public bool IsActive { get; set; }

    public ObservableCollection<LinkedModelOption> Links { get; } = new ObservableCollection<LinkedModelOption>();

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public string DisplayName => Title + (IsActive ? Loc.Get("Common_ActiveSuffix") : "");
}

/// <summary>Диалог «Выбор модели АР и связанных моделей» (ТЗ п. 3.1.1). Данные собирает сервис, диалог — только выбор.</summary>
public class ModelSelectionViewModel : ViewModelBase
{
    public ObservableCollection<ArDocumentOption> Documents { get; }

    /// <summary>Документы, выбранные связанные модели которых участвуют в анализе.</summary>
    public LinkedModelOption[] SelectedLinks => Documents
        .Where(d => d.IsSelected)
        .SelectMany(d => d.Links)
        .Where(l => l.IsSelected)
        .ToArray();

    private ArDocumentOption _selectedDocument;
    public ArDocumentOption SelectedDocument
    {
        get => _selectedDocument;
        set
        {
            if (SetProperty(ref _selectedDocument, value) && value != null)
            {
                foreach (var document in Documents)
                    document.IsSelected = document == value;
            }
        }
    }

    public ModelSelectionViewModel(IEnumerable<ArDocumentOption> documents)
    {
        Documents = new ObservableCollection<ArDocumentOption>(documents);
        SelectedDocument = Documents.FirstOrDefault(d => d.IsSelected) ?? Documents.FirstOrDefault(d => d.IsActive) ?? Documents.FirstOrDefault();
        if (SelectedDocument != null)
            SelectedDocument.IsSelected = true;
    }
}
