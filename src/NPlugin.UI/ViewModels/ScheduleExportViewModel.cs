using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Microsoft.Win32;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.ViewModels;

public sealed class ScheduleExportSettings
{
    public List<long> ScheduleIds { get; set; } = new List<long>();
    public string OutputPath { get; set; } = "";
    public string Mode { get; set; } = "SingleNew";
}

public class ScheduleExportViewModel : ViewModelBase
{
    private string _outputPath = "";
    private string _mode = "SingleNew";
    private string _status = "";

    public ObservableCollection<SelectableViewItem> Schedules { get; } = new ObservableCollection<SelectableViewItem>();
    public Dictionary<string, string> Modes { get; } = new Dictionary<string, string>
    {
        ["SingleNew"] = "Новый единый файл",
        ["SeparateNew"] = "Отдельный файл для каждой таблицы",
        ["ExistingReplace"] = "Существующий файл — заменить листы",
        ["ExistingAppend"] = "Существующий файл — добавить листы"
    };
    public string OutputPath { get => _outputPath; set => SetProperty(ref _outputPath, value); }
    public string Mode { get => _mode; set => SetProperty(ref _mode, value); }
    public string Status { get => _status; set => SetProperty(ref _status, value); }
    public RelayCommand BrowseCommand { get; }
    public RelayCommand ExportCommand { get; }
    public event Action<ScheduleExportSettings> ExportRequested;

    public ScheduleExportViewModel()
    {
        BrowseCommand = new RelayCommand(_ => Browse());
        ExportCommand = new RelayCommand(_ => ExportRequested?.Invoke(new ScheduleExportSettings
        {
            ScheduleIds = Schedules.Where(s => s.IsSelected).Select(s => s.Id).ToList(),
            OutputPath = OutputPath,
            Mode = Mode
        }), _ => Schedules.Any(s => s.IsSelected) && !string.IsNullOrWhiteSpace(OutputPath));
    }

    public void SetSchedules(IEnumerable<SelectableViewItem> schedules)
    {
        Schedules.Clear();
        foreach (var schedule in schedules) Schedules.Add(schedule);
    }

    private void Browse()
    {
        if (Mode == "SeparateNew")
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog())
            {
                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    OutputPath = dialog.SelectedPath;
            }
            return;
        }
        var save = new SaveFileDialog { Filter = "Excel (*.xlsx)|*.xlsx", FileName = "NPlugin_Tables.xlsx" };
        if (save.ShowDialog() == true)
            OutputPath = save.FileName;
    }
}
