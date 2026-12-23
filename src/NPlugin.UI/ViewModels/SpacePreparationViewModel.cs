using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.Core.HeatLoss.Rules;
using NPlugin.UI.Infrastructure;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.UI.ViewModels;

public sealed class SpacePreparationOperationRow : ViewModelBase
{
    public SpacePreparationOperationRow(SpacePreparationOperation operation)
    {
        Operation = operation;
    }

    public SpacePreparationOperation Operation { get; }
    private bool _isSelected = true;
    public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value); }
    public string Action => Operation.Kind == SpacePreparationOperationKind.CreateSpace
        ? Loc.Get("SpacePrepare_Create")
        : Loc.Get("SpacePrepare_Update");
    public string Room => Operation.RoomNumber + " «" + Operation.RoomName + "»";
    public string Space => Operation.Kind == SpacePreparationOperationKind.CreateSpace
        ? Loc.Get("SpacePrepare_NewSpace")
        : Operation.SpaceNumber + " «" + Operation.SpaceName + "»";
    public string Context => Operation.LevelName + " / " + Operation.PhaseName;
}

public sealed class SpacePreparationDiagnosticRow
{
    public SpacePreparationDiagnostic Diagnostic { get; set; }
    public string Code => Loc.Get("SpacePrepare_Diagnostic_" + Diagnostic.Code);
    public string Room => Diagnostic.RoomLabel ?? "";
    public string Space => Diagnostic.SpaceLabel ?? "";
    public string Level => Diagnostic.LevelName ?? "";
    public string Details => Diagnostic.Details ?? "";
}

public sealed class ManualSpaceBindingRow
{
    public SpaceBindingRecord Record { get; set; }
    public string RoomLabel { get; set; }
    public string SpaceLabel { get; set; }
}

/// <summary>Предпросмотр безопасной подготовки: операции применяются только после подтверждения.</summary>
public sealed class SpacePreparationViewModel : ViewModelBase
{
    public SpacePreparationViewModel(SpacePreparationPlan plan)
    {
        Operations = new ObservableCollection<SpacePreparationOperationRow>(plan.Operations.Select(operation => new SpacePreparationOperationRow(operation)));
        Diagnostics = new ObservableCollection<SpacePreparationDiagnosticRow>(plan.Diagnostics.Select(diagnostic => new SpacePreparationDiagnosticRow { Diagnostic = diagnostic }));
        RoomOptions = new ObservableCollection<SpatialElementSnapshot>(plan.Rooms.Where(room => room.IsPlaced));
        SpaceOptions = new ObservableCollection<SpatialElementSnapshot>(plan.Spaces.Where(space => space.IsPlaced));

        SelectAllCommand = new RelayCommand(_ => Select(true));
        SelectNoneCommand = new RelayCommand(_ => Select(false));
        LinkCommand = new RelayCommand(_ => Link(), _ => SelectedRoom != null && SelectedSpace != null);
        RemoveLinkCommand = new RelayCommand(parameter =>
        {
            if (parameter is ManualSpaceBindingRow row)
                ManualBindings.Remove(row);
        });
    }

    public ObservableCollection<SpacePreparationOperationRow> Operations { get; }
    public ObservableCollection<SpacePreparationDiagnosticRow> Diagnostics { get; }
    public ObservableCollection<SpatialElementSnapshot> RoomOptions { get; }
    public ObservableCollection<SpatialElementSnapshot> SpaceOptions { get; }
    public ObservableCollection<ManualSpaceBindingRow> ManualBindings { get; } = new ObservableCollection<ManualSpaceBindingRow>();

    private SpatialElementSnapshot _selectedRoom;
    public SpatialElementSnapshot SelectedRoom { get => _selectedRoom; set => SetProperty(ref _selectedRoom, value); }
    private SpatialElementSnapshot _selectedSpace;
    public SpatialElementSnapshot SelectedSpace { get => _selectedSpace; set => SetProperty(ref _selectedSpace, value); }

    private string _validationStatus = "";
    public string ValidationStatus { get => _validationStatus; private set => SetProperty(ref _validationStatus, value); }

    public RelayCommand SelectAllCommand { get; }
    public RelayCommand SelectNoneCommand { get; }
    public RelayCommand LinkCommand { get; }
    public RelayCommand RemoveLinkCommand { get; }

    public string Summary => string.Format(Loc.Get("SpacePrepare_Summary"), Operations.Count, Diagnostics.Count);

    public List<SpacePreparationOperation> SelectedOperations()
    {
        return Operations.Where(row => row.IsSelected).Select(row => row.Operation).ToList();
    }

    public List<SpaceBindingRecord> NewManualBindings()
    {
        return ManualBindings.Select(row => row.Record).ToList();
    }

    private void Select(bool selected)
    {
        foreach (var row in Operations)
            row.IsSelected = selected;
    }

    private void Link()
    {
        var error = SpatialPreparationPlanner.ValidateManualBinding(SelectedRoom, SelectedSpace);
        if (error.HasValue)
        {
            ValidationStatus = Loc.Get("SpacePrepare_Diagnostic_" + error.Value);
            return;
        }
        if (ManualBindings.Any(row => row.Record.RoomKey == SelectedRoom.Key && row.Record.SpaceKey == SelectedSpace.Key))
        {
            ValidationStatus = Loc.Get("SpacePrepare_LinkExists");
            return;
        }

        SpatialElementFingerprint.Refresh(SelectedRoom);
        SpatialElementFingerprint.Refresh(SelectedSpace);
        var record = new SpaceBindingRecord
        {
            RoomKey = SelectedRoom.Key,
            SpaceKey = SelectedSpace.Key,
            RoomId = SelectedRoom.UniqueId,
            SpaceId = SelectedSpace.UniqueId,
            LinkInstanceId = SelectedRoom.LinkInstanceId,
            PhaseId = SelectedRoom.PhaseId,
            IsManual = true,
            RoomGeometryHash = SelectedRoom.GeometryHash,
            SpaceGeometryHash = SelectedSpace.GeometryHash,
            ConfirmedBy = Environment.UserName,
            ConfirmedAtUtc = DateTime.UtcNow.ToString("O"),
        };
        ManualBindings.Add(new ManualSpaceBindingRow
        {
            Record = record,
            RoomLabel = SelectedRoom.DisplayName,
            SpaceLabel = SelectedSpace.DisplayName,
        });
        ValidationStatus = "";
    }
}
