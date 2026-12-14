using System;
using System.Collections.ObjectModel;
using System.Windows.Input;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.ViewModels;

/// <summary>Строка дерева инженерных систем аэродинамики.</summary>
public class AeroSystemRow : ViewModelBase
{
    public string Name { get; set; }
    public object Element { get; set; }
    public bool IsType { get; set; }

    private bool _isSelected = true;
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    private double _temperature = 20.0;
    public double Temperature
    {
        get => _temperature;
        set => SetProperty(ref _temperature, value);
    }
}

public class AeroAddParamsViewModel : ViewModelBase
{
    public ObservableCollection<AeroSystemRow> Systems { get; set; } = new ObservableCollection<AeroSystemRow>();

    private bool _writedownParameters = true;
    public bool WritedownParameters
    {
        get => _writedownParameters;
        set => SetProperty(ref _writedownParameters, value);
    }

    private bool _insideTerminals = true;
    public bool InsideTerminals
    {
        get => _insideTerminals;
        set => SetProperty(ref _insideTerminals, value);
    }

    private bool _outsideTerminals = true;
    public bool OutsideTerminals
    {
        get => _outsideTerminals;
        set => SetProperty(ref _outsideTerminals, value);
    }

    private bool _outsideDucts = true;
    public bool OutsideDucts
    {
        get => _outsideDucts;
        set => SetProperty(ref _outsideDucts, value);
    }

    private bool _selectAll = true;
    public bool SelectAll
    {
        get => _selectAll;
        set
        {
            if (SetProperty(ref _selectAll, value))
                foreach (var row in Systems)
                    row.IsSelected = value;
        }
    }

    public ICommand OkCommand { get; }
    public ICommand CancelCommand { get; }

    public event Action CloseRequested;

    public AeroAddParamsViewModel()
    {
        OkCommand = new RelayCommand(_ => CloseRequested?.Invoke(), _ => true);
        CancelCommand = new RelayCommand(_ => CloseRequested?.Invoke());
    }
}

public class AeroCalculateViewModel : ViewModelBase
{
    public ObservableCollection<AeroSystemRow> Systems { get; set; } = new ObservableCollection<AeroSystemRow>();

    private string _reportPath = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
    public string ReportPath
    {
        get => _reportPath;
        set => SetProperty(ref _reportPath, value);
    }

    private bool _selectAll = true;
    public bool SelectAll
    {
        get => _selectAll;
        set
        {
            if (SetProperty(ref _selectAll, value))
                foreach (var row in Systems)
                    row.IsSelected = value;
        }
    }

    private bool _textReport = true;
    public bool TextReport
    {
        get => _textReport;
        set => SetProperty(ref _textReport, value);
    }

    private bool _writeToRevit = true;
    public bool WriteToRevit
    {
        get => _writeToRevit;
        set => SetProperty(ref _writeToRevit, value);
    }

    private bool _excelResult = true;
    public bool ExcelResult
    {
        get => _excelResult;
        set
        {
            if (SetProperty(ref _excelResult, value) && !value)
                DetailExcel = false;
        }
    }

    private bool _detailExcel = true;
    public bool DetailExcel
    {
        get => _detailExcel;
        set => SetProperty(ref _detailExcel, value);
    }

    private bool _formulaResult = true;
    public bool FormulaResult
    {
        get => _formulaResult;
        set
        {
            if (SetProperty(ref _formulaResult, value))
                DetailExcel = true;
        }
    }

    private bool _idInCell = true;
    public bool IdInCell
    {
        get => _idInCell;
        set => SetProperty(ref _idInCell, value);
    }

    private bool _idByPath = true;
    public bool IdByPath
    {
        get => _idByPath;
        set => SetProperty(ref _idByPath, value);
    }

    private double _outsideTemperature = -32.0;
    public double OutsideTemperature
    {
        get => _outsideTemperature;
        set => SetProperty(ref _outsideTemperature, value);
    }

    private double _windSpeed = 4.0;
    public double WindSpeed
    {
        get => _windSpeed;
        set => SetProperty(ref _windSpeed, value);
    }

    public ICommand OkCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand BrowseCommand { get; }

    public event Action CloseRequested;

    public AeroCalculateViewModel()
    {
        OkCommand = new RelayCommand(_ => CloseRequested?.Invoke());
        CancelCommand = new RelayCommand(_ => CloseRequested?.Invoke());
        BrowseCommand = new RelayCommand(_ =>
        {
            var dialog = new System.Windows.Forms.FolderBrowserDialog();
            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                ReportPath = dialog.SelectedPath;
        });
    }
}
