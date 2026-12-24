using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using NPlugin.UI.Infrastructure;
using NPlugin.UI.ViewModels;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.UI.Views.HeatLoss;

public partial class ExplicationView : NPluginUserControl
{
    public ExplicationView()
    {
        InitializeComponent();
    }

    private void ApplyDecisionToSelection(object sender, RoutedEventArgs e)
    {
        if (!(DataContext is ExplicationViewModel vm)) return;
        var rows = ExplicationGrid.SelectedCells.Select(cell => cell.Item).OfType<RoomExplicationRow>().Distinct().ToList();
        if (!(BatchDecision.SelectedValue is NPlugin.Core.HeatLoss.Domain.HeatLossZoneDecisionKind decision) || rows.Count == 0)
        {
            vm.SetStatusNote("Выделите строки и выберите режим зоны.");
            return;
        }
        if (decision != NPlugin.Core.HeatLoss.Domain.HeatLossZoneDecisionKind.Automatic && string.IsNullOrWhiteSpace(BatchReason.Text))
        {
            vm.SetStatusNote("Укажите основание решения.");
            return;
        }
        foreach (var row in rows)
        {
            row.ZoneDecision = decision;
            row.DecisionReason = BatchReason.Text;
        }
        vm.SetStatusNote("Обновлено строк: " + rows.Count);
    }

    /// <summary>Ctrl+V — вставка из буфера (TSV) начиная с текущей ячейки; редактируемые колонки — температуры, вентиляция, угловое.</summary>
    private void GridPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.V || (Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control)
            return;

        e.Handled = true;
        if (!(sender is DataGrid grid) || !(grid.DataContext is ExplicationViewModel vm))
            return;

        var text = Clipboard.GetText();
        if (string.IsNullOrWhiteSpace(text))
            return;

        if (grid.SelectedCells.Count == 0)
            return;
        var cell = grid.SelectedCells[0];

        var rows = vm.RoomsView.Cast<RoomExplicationRow>().ToList();
        var startRow = cell.Item as RoomExplicationRow;
        var startIndex = rows.IndexOf(startRow);
        if (startIndex < 0)
            return;

        var columns = grid.Columns.OrderBy(c => c.DisplayIndex).ToList();
        var startColumn = cell.Column;
        var startColumnIndex = columns.IndexOf(startColumn);
        if (startColumnIndex < 0)
            startColumnIndex = 0;

        var lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        var pasted = 0;
        for (var r = 0; r < lines.Length; r++)
        {
            var targetIndex = startIndex + r;
            if (targetIndex >= rows.Count)
                break;

            var values = lines[r].Split('\t');
            for (var c = 0; c < values.Length; c++)
            {
                var columnIndex = startColumnIndex + c;
                if (columnIndex >= columns.Count)
                    break;

                var propertyName = ColumnPropertyName(columns[columnIndex]);
                if (propertyName == null)
                    continue; // колонка только для чтения — пропускаем

                if (TrySetValue(rows[targetIndex], propertyName, values[c]))
                    pasted++;
            }
        }

        vm.SetStatusNote(Loc.Get("Explication_PastedValues") + pasted + Loc.Get("Heat_CopyPasteHint"));
    }

    private static string ColumnPropertyName(DataGridColumn column)
    {
        if (!(column is DataGridTextColumn textColumn) || !(textColumn.Binding is Binding binding))
            return null;

        var path = binding.Path?.Path;
        switch (path)
        {
            case nameof(RoomExplicationRow.Temperature):
            case nameof(RoomExplicationRow.Ventilation):
                return path;
            default:
                return null;
        }
    }

    private static bool TrySetValue(RoomExplicationRow row, string propertyName, string raw)
    {
        raw = raw.Trim();
        if (raw.Length == 0)
            return false;

        if (!double.TryParse(raw.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            return false;

        switch (propertyName)
        {
            case nameof(RoomExplicationRow.Temperature):
                row.Temperature = value;
                return true;
            case nameof(RoomExplicationRow.Ventilation):
                row.Ventilation = value;
                return true;
            default:
                return false;
        }
    }
}
