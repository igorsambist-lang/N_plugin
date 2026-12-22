using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using NPlugin.Core;
using NPlugin.UI.Infrastructure;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.UI.ViewModels;

/// <summary>Строка листа в списке выбора.</summary>
public class SheetRow : ViewModelBase
{
    public long Id { get; set; }
    public string Number { get; set; }
    public string Name { get; set; }
    public string Revision { get; set; }
    public string Size { get; set; }

    private bool _checked = true;
    public bool Checked
    {
        get => _checked;
        set => SetProperty(ref _checked, value);
    }
}

/// <summary>Выходной формат (PDF, DWG и т.д.).</summary>
public class FormatOption : ViewModelBase
{
    public string Name { get; }
    public string Title { get; }
    public bool CombineSupported { get; }

    private bool _selected;
    public bool Selected
    {
        get => _selected;
        set => SetProperty(ref _selected, value);
    }

    public FormatOption(string name, string title, bool combineSupported, bool selected = false)
    {
        Name = name;
        Title = title;
        CombineSupported = combineSupported;
        _selected = selected;
    }
}

/// <summary>Строка отчёта о печати/экспорте.</summary>
public class ReportRow : ViewModelBase
{
    public string Sheet { get; set; }
    public string Format { get; set; }
    public string Status { get; set; }
    public string Path { get; set; }
}

/// <summary>Элемент списка с идентификатором (формат бумаги и т.п.).</summary>
public class NamedItem
{
    public string Id { get; set; }
    public string Name { get; set; }

    public override string ToString() => Name;
}

/// <summary>
/// Настройки пакетной печати. Plain-модель без типов Revit — сериализуется в JSON
/// и передаётся в сервис печати.
/// </summary>
public class BatchPrintSettings
{
    public string OutputDir { get; set; }
    public string SubfolderTemplate { get; set; } = "";
    public bool GroupByFormat { get; set; }
    public string FileTemplate { get; set; } = "{Номер}-{Имя}";
    public bool OpenAfter { get; set; } = true;

    /// <summary>Выбранные форматы (PDF, DWG, DXF, DGN, DWF, IFC, NWC, IMG).</summary>
    public List<string> Formats { get; set; } = new List<string> { "PDF" };

    /// <summary>Объединить листы в один файл (для форматов с CombineSupported).</summary>
    public bool Combine { get; set; }

    // PDF
    public string PdfPaperFormat { get; set; } = "auto";
    public string PdfOrientation { get; set; } = "Auto";
    public string PdfPlacement { get; set; } = "Center";
    public string PdfZoomType { get; set; } = "FitToPage";
    public int PdfZoom { get; set; } = 100;
    public string PdfColorDepth { get; set; } = "Color";
    public string PdfRasterQuality { get; set; } = "High";
    public bool PdfHideScopeBoxes { get; set; }
    public bool PdfHideCropBoundaries { get; set; }
    public bool PdfHideUnreferencedViewTags { get; set; }
    public bool PdfViewLinksInBlue { get; set; }
    public bool PdfMaskCoincidentLines { get; set; }

    // Изображения
    public string ImgType { get; set; } = "PNG";
    public int ImgDpi { get; set; } = 300;

    // Наборы настроек CAD-экспорта
    public string DwgSetup { get; set; }
    public string DxfSetup { get; set; }
    public string DgnSetup { get; set; }

    // Физический принтер
    public bool PrintEnabled { get; set; }
    public string PrinterName { get; set; }
    public string PrintPaperSize { get; set; } = "auto";
    public string PrintOrientation { get; set; } = "Auto";
    public int PrintCopies { get; set; } = 1;
    public bool PrintCollate { get; set; } = true;
    public bool PrintToFile { get; set; }
    public string PrintFileTemplate { get; set; } = "{Номер}-{Имя}";
}

public class BatchPrintViewModel : ViewModelBase
{
    private static string SettingsPath => Path.Combine(Paths.BaseDir, "batch-print-settings.json");

    public ObservableCollection<SheetRow> Sheets { get; } = new ObservableCollection<SheetRow>();
    public ObservableCollection<FormatOption> Formats { get; } = new ObservableCollection<FormatOption>
    {
        new FormatOption("PDF", "PDF", true, true),
        new FormatOption("DWG", "DWG", false),
        new FormatOption("DXF", "DXF", false),
        new FormatOption("DGN", "DGN", false),
        new FormatOption("DWF", "DWF", true),
        new FormatOption("IFC", "IFC", false),
        new FormatOption("NWC", "NWC", false),
        new FormatOption("IMG", Loc.Get("Print_FormatImage"), false)
    };

    public ObservableCollection<ReportRow> Report { get; } = new ObservableCollection<ReportRow>();
    public ObservableCollection<string> Printers { get; } = new ObservableCollection<string>();
    public ObservableCollection<NamedItem> PdfPaperSizes { get; } = new ObservableCollection<NamedItem>();
    public ObservableCollection<string> PrintPaperSizes { get; } = new ObservableCollection<string>();
    public ObservableCollection<string> DwgSetups { get; } = new ObservableCollection<string>();
    public ObservableCollection<string> DxfSetups { get; } = new ObservableCollection<string>();
    public ObservableCollection<string> DgnSetups { get; } = new ObservableCollection<string>();
    public ObservableCollection<string> SheetSets { get; } = new ObservableCollection<string>();
    public ObservableCollection<string> SheetParameters { get; } = new ObservableCollection<string>();

    private string _status = Loc.Get("Print_RefreshSheetsHint");
    public string Status
    {
        get => _status;
        set => SetProperty(ref _status, value);
    }

    private bool _busy;
    public bool Busy
    {
        get => _busy;
        set => SetProperty(ref _busy, value);
    }

    private int _progress;
    public int Progress
    {
        get => _progress;
        set => SetProperty(ref _progress, value);
    }

    private string _outputDir;
    public string OutputDir
    {
        get => _outputDir;
        set => SetProperty(ref _outputDir, value);
    }

    private string _subfolderTemplate;
    public string SubfolderTemplate
    {
        get => _subfolderTemplate;
        set => SetProperty(ref _subfolderTemplate, value);
    }

    private string _fileTemplate = "{Номер}-{Имя}";
    public string FileTemplate
    {
        get => _fileTemplate;
        set => SetProperty(ref _fileTemplate, value);
    }

    private bool _combine;
    public bool Combine
    {
        get => _combine;
        set => SetProperty(ref _combine, value);
    }

    private bool _openAfter = true;
    public bool OpenAfter
    {
        get => _openAfter;
        set => SetProperty(ref _openAfter, value);
    }

    private bool _environmentLoaded;
    public bool EnvironmentLoaded
    {
        get => _environmentLoaded;
        set => SetProperty(ref _environmentLoaded, value);
    }

    // PDF
    private string _pdfPaperFormat = "auto";
    public string PdfPaperFormat
    {
        get => _pdfPaperFormat;
        set => SetProperty(ref _pdfPaperFormat, value);
    }

    private string _pdfOrientation = "Auto";
    public string PdfOrientation
    {
        get => _pdfOrientation;
        set => SetProperty(ref _pdfOrientation, value);
    }

    private string _pdfPlacement = "Center";
    public string PdfPlacement
    {
        get => _pdfPlacement;
        set => SetProperty(ref _pdfPlacement, value);
    }

    private string _pdfZoomType = "FitToPage";
    public string PdfZoomType
    {
        get => _pdfZoomType;
        set => SetProperty(ref _pdfZoomType, value);
    }

    private int _pdfZoom = 100;
    public int PdfZoom
    {
        get => _pdfZoom;
        set => SetProperty(ref _pdfZoom, value);
    }

    private string _pdfColorDepth = "Color";
    public string PdfColorDepth
    {
        get => _pdfColorDepth;
        set => SetProperty(ref _pdfColorDepth, value);
    }

    private string _pdfRasterQuality = "High";
    public string PdfRasterQuality
    {
        get => _pdfRasterQuality;
        set => SetProperty(ref _pdfRasterQuality, value);
    }

    private bool _pdfHideScopeBoxes;
    public bool PdfHideScopeBoxes
    {
        get => _pdfHideScopeBoxes;
        set => SetProperty(ref _pdfHideScopeBoxes, value);
    }

    private bool _pdfHideCropBoundaries;
    public bool PdfHideCropBoundaries
    {
        get => _pdfHideCropBoundaries;
        set => SetProperty(ref _pdfHideCropBoundaries, value);
    }

    private bool _pdfHideUnreferencedViewTags;
    public bool PdfHideUnreferencedViewTags
    {
        get => _pdfHideUnreferencedViewTags;
        set => SetProperty(ref _pdfHideUnreferencedViewTags, value);
    }

    private bool _pdfViewLinksInBlue = true;
    public bool PdfViewLinksInBlue
    {
        get => _pdfViewLinksInBlue;
        set => SetProperty(ref _pdfViewLinksInBlue, value);
    }

    private bool _pdfMaskCoincidentLines;
    public bool PdfMaskCoincidentLines
    {
        get => _pdfMaskCoincidentLines;
        set => SetProperty(ref _pdfMaskCoincidentLines, value);
    }

    // Изображения
    private string _imgType = "PNG";
    public string ImgType
    {
        get => _imgType;
        set => SetProperty(ref _imgType, value);
    }

    private int _imgDpi = 300;
    public int ImgDpi
    {
        get => _imgDpi;
        set => SetProperty(ref _imgDpi, value);
    }

    // Наборы настроек CAD
    private string _dwgSetup;
    public string DwgSetup
    {
        get => _dwgSetup;
        set => SetProperty(ref _dwgSetup, value);
    }

    private string _dxfSetup;
    public string DxfSetup
    {
        get => _dxfSetup;
        set => SetProperty(ref _dxfSetup, value);
    }

    private string _dgnSetup;
    public string DgnSetup
    {
        get => _dgnSetup;
        set => SetProperty(ref _dgnSetup, value);
    }

    // Физический принтер
    private bool _printEnabled;
    public bool PrintEnabled
    {
        get => _printEnabled;
        set => SetProperty(ref _printEnabled, value);
    }

    private string _printerName;
    public string PrinterName
    {
        get => _printerName;
        set => SetProperty(ref _printerName, value);
    }

    private string _printPaperSize = "auto";
    public string PrintPaperSize
    {
        get => _printPaperSize;
        set => SetProperty(ref _printPaperSize, value);
    }

    private string _printOrientation = "Auto";
    public string PrintOrientation
    {
        get => _printOrientation;
        set => SetProperty(ref _printOrientation, value);
    }

    private int _printCopies = 1;
    public int PrintCopies
    {
        get => _printCopies;
        set => SetProperty(ref _printCopies, value);
    }

    private bool _printCollate = true;
    public bool PrintCollate
    {
        get => _printCollate;
        set => SetProperty(ref _printCollate, value);
    }

    private bool _printToFile;
    public bool PrintToFile
    {
        get => _printToFile;
        set => SetProperty(ref _printToFile, value);
    }

    private string _printFileTemplate = "{Номер}-{Имя}";
    public string PrintFileTemplate
    {
        get => _printFileTemplate;
        set => SetProperty(ref _printFileTemplate, value);
    }

    // Фильтр выбора листов
    private string _filterParameter;
    public string FilterParameter
    {
        get => _filterParameter;
        set => SetProperty(ref _filterParameter, value);
    }

    private string _filterValue;
    public string FilterValue
    {
        get => _filterValue;
        set => SetProperty(ref _filterValue, value);
    }

    private readonly List<SheetRow> _allSheets = new List<SheetRow>();
    private bool _groupByFormat;
    public bool GroupByFormat { get => _groupByFormat; set => SetProperty(ref _groupByFormat, value); }
    private string _selectedSheetSet;
    public string SelectedSheetSet
    {
        get => _selectedSheetSet;
        set { if (SetProperty(ref _selectedSheetSet, value)) ApplySheetSet(); }
    }

    public event Action RefreshRequested;
    public event Action<BatchPrintSettings> StartRequested;

    public RelayCommand RefreshCommand { get; }
    public RelayCommand SelectAllCommand { get; }
    public RelayCommand SelectNoneCommand { get; }
    public RelayCommand SelectInvertCommand { get; }
    public RelayCommand SelectByFilterCommand { get; }
    public RelayCommand ApplySheetSetCommand { get; }
    public RelayCommand ClearSheetSetCommand { get; }
    public RelayCommand StartCommand { get; }
    public RelayCommand CancelCommand { get; }
    public bool CancellationRequested { get; private set; }

    public BatchPrintViewModel()
    {
        RefreshCommand = new RelayCommand(_ => RefreshRequested?.Invoke(), _ => !Busy);
        SelectAllCommand = new RelayCommand(_ => SetAll(true));
        SelectNoneCommand = new RelayCommand(_ => SetAll(false));
        SelectInvertCommand = new RelayCommand(_ => Invert());
        SelectByFilterCommand = new RelayCommand(_ => SelectByFilter(), _ => !string.IsNullOrWhiteSpace(FilterParameter));
        ClearSheetSetCommand = new RelayCommand(_ => SelectedSheetSet = null, _ => !Busy && SelectedSheetSet != null);
        ApplySheetSetCommand = new RelayCommand(_ => ApplySheetSet(), _ => !string.IsNullOrWhiteSpace(SelectedSheetSet));
        StartCommand = new RelayCommand(_ => Start(), _ => CanStart());
        CancelCommand = new RelayCommand(_ => { CancellationRequested = true; Status = "Остановка после текущей операции…"; }, _ => Busy && !CancellationRequested);
        LoadSettings();
    }

    private bool CanStart()
    {
        if (Busy || !Sheets.Any(sheet => sheet.Checked)) return false;
        if (PrintEnabled && string.IsNullOrWhiteSpace(PrinterName)) return false;
        var fileExport = Formats.Any(f => f.Selected) || (PrintEnabled && PrintToFile);
        return (PrintEnabled || fileExport) && (!fileExport || !string.IsNullOrWhiteSpace(OutputDir));
    }

    private void Start()
    {
        CancellationRequested = false;
        var settings = CaptureSettings();
        SaveSettings(settings);
        Progress = 0;
        Report.Clear();
        StartRequested?.Invoke(settings);
    }

    private void SetAll(bool value)
    {
        foreach (var row in Sheets)
            row.Checked = value;
    }

    private void Invert()
    {
        foreach (var row in Sheets)
            row.Checked = !row.Checked;
    }

    private void SelectByFilter()
    {
        if (FilterParameter == null)
            return;

        // значение параметра хранится в служебном словаре, заполняемом сервисом
        foreach (var row in Sheets)
        {
            var key = FilterParameter + "|" + row.Id;
            string value;
            lock (_paramValuesGate)
            {
                _paramValues.TryGetValue(key, out value);
            }

            var match = value != null
                ? value.IndexOf(FilterValue ?? "", StringComparison.OrdinalIgnoreCase) >= 0
                : string.IsNullOrEmpty(FilterValue);
            row.Checked = match;
        }

        Status = Loc.Format("Print_FilteredSheetsStatus", FilterParameter, FilterValue ?? "");
    }

    private void ApplySheetSet()
    {
        Sheets.Clear();
        foreach (var row in _allSheets)
            if (string.IsNullOrEmpty(SelectedSheetSet) || _paramValues.ContainsKey("$set$" + SelectedSheetSet + "|" + row.Id))
                Sheets.Add(row);
        Status = Loc.Format("Print_SheetsCountHint", Sheets.Count);
    }
    private readonly object _paramValuesGate = new object();
    private readonly Dictionary<string, string> _paramValues = new Dictionary<string, string>();

    /// <summary>Сервис передаёт значения параметров листов для фильтрации (ключ: имя параметра|id листа).</summary>
    public void SetParamValues(IEnumerable<KeyValuePair<string, string>> values)
    {
        lock (_paramValuesGate)
        {
            _paramValues.Clear();
            foreach (var kv in values)
                _paramValues[kv.Key] = kv.Value;
        }
    }

    public void SetSheets(IEnumerable<SheetRow> sheets)
    {
        var previous = _allSheets.ToDictionary(sheet => sheet.Id, sheet => sheet.Checked);
        var incoming = sheets.ToList();
        _allSheets.Clear();
        foreach (var sheet in incoming)
        {
            if (previous.TryGetValue(sheet.Id, out var selected)) sheet.Checked = selected;
            _allSheets.Add(sheet);
        }
        ApplySheetSet();
    }

    public void ClearSheets()
    {
        _allSheets.Clear();
        Sheets.Clear();
        SelectedSheetSet = null;
    }
    public void ReportProgress(int done, int total, string status)
    {
        Progress = total > 0 ? done * 100 / total : 0;
        Status = status;
    }

    public void AddReportRow(string sheet, string format, string status, string path)
    {
        Report.Add(new ReportRow { Sheet = sheet, Format = format, Status = status, Path = path });
    }

    public BatchPrintSettings CaptureSettings()
    {
        return new BatchPrintSettings
        {
            OutputDir = OutputDir,
            SubfolderTemplate = SubfolderTemplate,
            GroupByFormat = GroupByFormat,
            FileTemplate = FileTemplate,
            OpenAfter = OpenAfter,
            Formats = Formats.Where(f => f.Selected).Select(f => f.Name).ToList(),
            Combine = Combine,
            PdfPaperFormat = PdfPaperFormat,
            PdfOrientation = PdfOrientation,
            PdfPlacement = PdfPlacement,
            PdfZoomType = PdfZoomType,
            PdfZoom = PdfZoom,
            PdfColorDepth = PdfColorDepth,
            PdfRasterQuality = PdfRasterQuality,
            PdfHideScopeBoxes = PdfHideScopeBoxes,
            PdfHideCropBoundaries = PdfHideCropBoundaries,
            PdfHideUnreferencedViewTags = PdfHideUnreferencedViewTags,
            PdfViewLinksInBlue = PdfViewLinksInBlue,
            PdfMaskCoincidentLines = PdfMaskCoincidentLines,
            ImgType = ImgType,
            ImgDpi = ImgDpi,
            DwgSetup = DwgSetup,
            DxfSetup = DxfSetup,
            DgnSetup = DgnSetup,
            PrintEnabled = PrintEnabled,
            PrinterName = PrinterName,
            PrintPaperSize = PrintPaperSize,
            PrintOrientation = PrintOrientation,
            PrintCopies = PrintCopies,
            PrintCollate = PrintCollate,
            PrintToFile = PrintToFile,
            PrintFileTemplate = PrintFileTemplate
        };
    }

    public void ApplySettings(BatchPrintSettings s)
    {
        OutputDir = s.OutputDir;
        SubfolderTemplate = s.SubfolderTemplate;
        GroupByFormat = s.GroupByFormat;
        FileTemplate = s.FileTemplate;
        OpenAfter = s.OpenAfter;
        Combine = s.Combine;
        PdfPaperFormat = s.PdfPaperFormat ?? "auto";
        PdfOrientation = s.PdfOrientation ?? "Auto";
        PdfPlacement = s.PdfPlacement ?? "Center";
        PdfZoomType = s.PdfZoomType ?? "FitToPage";
        PdfZoom = s.PdfZoom <= 0 ? 100 : s.PdfZoom;
        PdfColorDepth = s.PdfColorDepth ?? "Color";
        PdfRasterQuality = s.PdfRasterQuality ?? "High";
        PdfHideScopeBoxes = s.PdfHideScopeBoxes;
        PdfHideCropBoundaries = s.PdfHideCropBoundaries;
        PdfHideUnreferencedViewTags = s.PdfHideUnreferencedViewTags;
        PdfViewLinksInBlue = s.PdfViewLinksInBlue;
        PdfMaskCoincidentLines = s.PdfMaskCoincidentLines;
        ImgType = s.ImgType ?? "PNG";
        ImgDpi = s.ImgDpi <= 0 ? 300 : s.ImgDpi;
        DwgSetup = s.DwgSetup;
        DxfSetup = s.DxfSetup;
        DgnSetup = s.DgnSetup;
        PrintEnabled = s.PrintEnabled;
        PrinterName = s.PrinterName;
        PrintPaperSize = s.PrintPaperSize ?? "auto";
        PrintOrientation = s.PrintOrientation ?? "Auto";
        PrintCopies = s.PrintCopies <= 0 ? 1 : s.PrintCopies;
        PrintCollate = s.PrintCollate;
        PrintToFile = s.PrintToFile;
        PrintFileTemplate = s.PrintFileTemplate;

        foreach (var f in Formats)
            f.Selected = s.Formats != null && s.Formats.Contains(f.Name);
    }

    private void LoadSettings()
    {
        try
        {
            if (!File.Exists(SettingsPath))
                return;
            var json = File.ReadAllText(SettingsPath);
            var s = Json.Deserialize<BatchPrintSettings>(json);
            if (s != null)
                ApplySettings(s);
        }
        catch
        {
            // повреждённые настройки игнорируем
        }
    }

    private static void SaveSettings(BatchPrintSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Paths.BaseDir);
            File.WriteAllText(SettingsPath, Json.Serialize(settings));
        }
        catch
        {
            // не удалось сохранить — не критично
        }
    }
}
