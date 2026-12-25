using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.Views.HeatLoss;

public sealed class SpatialLevelMappingRow : ViewModelBase
{
    public SpatialLevelMappingRow(string key, string name, double elevation, int count, IEnumerable<SpatialLevelOption> levels, string selectedLevelId = null)
    {
        Key = key;
        SourceName = name;
        SourceElevationM = elevation;
        RoomCount = count;
        Options = new[] { new SpatialLevelOption { Name = "Автоматически / без сопоставления" } }
            .Concat(levels.OrderBy(level => Math.Abs(level.ElevationM - elevation)).ThenBy(level => level.Name)).ToList();
        _selectedLevel = Options.FirstOrDefault(level => level.Id == selectedLevelId) ?? Options[0];
    }

    public string Key { get; }
    public string SourceName { get; }
    public double SourceElevationM { get; }
    public int RoomCount { get; }
    public IReadOnlyList<SpatialLevelOption> Options { get; }
    private SpatialLevelOption _selectedLevel;
    public SpatialLevelOption SelectedLevel
    {
        get => _selectedLevel;
        set { if (SetProperty(ref _selectedLevel, value)) OnPropertyChanged(nameof(OffsetText)); }
    }
    public string OffsetText => string.IsNullOrEmpty(SelectedLevel?.Id) ? "—" : (SourceElevationM - SelectedLevel.ElevationM).ToString("0.000");
}

public partial class SpatialLevelMappingWindow : NPluginWindow
{
    public SpatialLevelMappingWindow(IReadOnlyList<SpatialLevelMappingRow> rows)
    {
        DataContext = rows;
        InitializeComponent();
    }

    private void ConfirmClick(object sender, RoutedEventArgs e) => DialogResult = true;
}
