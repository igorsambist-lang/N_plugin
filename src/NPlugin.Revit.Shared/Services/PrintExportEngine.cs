using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;
using NPlugin.Core;
using NPlugin.UI.ViewModels;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Services;

/// <summary>
/// Низкоуровневый движок пакетной печати: построение имён по шаблону,
/// экспорт листов в файлы разных форматов и печать на физический принтер.
/// Аналог функционала DiRoots ProSheets.
/// </summary>
public static class PrintExportEngine
{
    private const double MmPerFoot = 304.8;

    // ---------- Имена файлов и папок ----------

    private static readonly Regex TokenRegex = new Regex(@"\{([^{}]+)\}", RegexOptions.Compiled);

    /// <summary>Собирает значения токенов шаблона для листа.</summary>
    public static Dictionary<string, string> BuildValues(Document doc, ViewSheet sheet)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [Loc.Get("Common_Model")] = Path.GetFileNameWithoutExtension(doc.PathName) ?? "model",
            [Loc.Get("Common_Date")] = DateTime.Now.ToString("yyyy-MM-dd"),
            [Loc.Get("Common_Time")] = DateTime.Now.ToString("HH-mm"),
            [Loc.Get("Common_Number")] = sheet.SheetNumber ?? "",
            [Loc.Get("Common_Name")] = sheet.Name ?? "",
            [Loc.Get("Common_Size")] = DetectSheetSize(doc, sheet)
        };

        var rev = GetCurrentRevision(doc, sheet);
        if (rev != null)
            values[Loc.Get("Common_Revision")] = rev.RevisionNumber ?? "";

        return values;
    }

    /// <summary>Общие значения для объединённого файла (без привязки к листу).</summary>
    public static Dictionary<string, string> BuildCommonValues(Document doc)
    {
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [Loc.Get("Common_Model")] = Path.GetFileNameWithoutExtension(doc.PathName) ?? "model",
            [Loc.Get("Common_Date")] = DateTime.Now.ToString("yyyy-MM-dd"),
            [Loc.Get("Common_Time")] = DateTime.Now.ToString("HH-mm")
        };
    }

    /// <summary>Рендерит шаблон с токенами {Токен}; неизвестные токены заменяются значением параметра листа.</summary>
    public static string RenderName(string template, IDictionary<string, string> values, ViewSheet sheet)
    {
        if (string.IsNullOrWhiteSpace(template))
            template = "{Имя}";

        var result = TokenRegex.Replace(template, m =>
        {
            var token = CanonicalToken(m.Groups[1].Value);
            if (values != null && values.TryGetValue(token, out var v))
                return v ?? "";

            var paramValue = GetParameterValue(sheet, token);
            return paramValue ?? "";
        });

        return FileNameTemplate.Sanitize(result);
    }

    private static string CanonicalToken(string token)
    {
        switch (token)
        {
            case "Модель": case "Model": case "Modelo": case "Modèle": case "النموذج":
                return Loc.Get("Common_Model");
            case "Дата": case "Date": case "Fecha":
                return Loc.Get("Common_Date");
            case "Время": case "Time": case "Hora": case "Heure": case "الوقت":
                return Loc.Get("Common_Time");
            case "Номер": case "Number": case "Número": case "Numéro": case "الرقم":
                return Loc.Get("Common_Number");
            case "Имя": case "Name": case "Nombre": case "Nom": case "الاسم":
                return Loc.Get("Common_Name");
            case "Размер": case "Size": case "Tamaño": case "Taille": case "المقاس":
                return Loc.Get("Common_Size");
            case "Ревизия": case "Revision": case "Revisión": case "Révision": case "المراجعة":
                return Loc.Get("Common_Revision");
            default: return token;
        }
    }

    private static string GetParameterValue(ViewSheet sheet, string paramName)
    {
        if (sheet == null)
            return null;

        try
        {
            var p = sheet.LookupParameter(paramName);
            if (p == null || !p.HasValue)
                return null;

            switch (p.StorageType)
            {
                case StorageType.String:
                    return p.AsString() ?? "";
                case StorageType.Integer:
                    return p.AsInteger().ToString();
                case StorageType.Double:
                    return p.AsValueString() ?? p.AsDouble().ToString("0.##");
                case StorageType.ElementId:
                    return p.AsValueString() ?? "";
                default:
                    return null;
            }
        }
        catch
        {
            return null;
        }
    }

    // ---------- Данные листа ----------

    /// <summary>Текущая ревизия листа.</summary>
    public static Revision GetCurrentRevision(Document doc, ViewSheet sheet)
    {
        try
        {
            var id = sheet.GetCurrentRevision();
            return id != null && id != ElementId.InvalidElementId ? doc.GetElement(id) as Revision : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Размер основной надписи листа в мм (например «841×594») или пустая строка.</summary>
    public static string DetectSheetSize(Document doc, ViewSheet sheet)
    {
        var dims = DetectSheetSizeMm(doc, sheet);
        return dims.HasValue ? string.Format("{0}×{1}", (int)dims.Value.W, (int)dims.Value.H) : "";
    }

    public static string DetectSheetSize(IEnumerable<FamilyInstance> titleblocks)
    {
        var dimensions = titleblocks.Select(ReadTitleblockSize).Where(size => size.HasValue)
            .Select(size => size.Value).OrderByDescending(size => size.W * size.H).FirstOrDefault();
        return dimensions.W > 0 && dimensions.H > 0 ? $"{dimensions.W:0}×{dimensions.H:0}" : "";
    }

    private static (double W, double H)? ReadTitleblockSize(FamilyInstance tb)
    {
        var width = tb.get_Parameter(BuiltInParameter.SHEET_WIDTH) ?? tb.Symbol?.get_Parameter(BuiltInParameter.SHEET_WIDTH);
        var height = tb.get_Parameter(BuiltInParameter.SHEET_HEIGHT) ?? tb.Symbol?.get_Parameter(BuiltInParameter.SHEET_HEIGHT);
        return width != null && height != null && width.AsDouble() > 0 && height.AsDouble() > 0
            ? (Math.Round(width.AsDouble() * MmPerFoot), Math.Round(height.AsDouble() * MmPerFoot)) : ((double W, double H)?)null;
    }
    private static (double W, double H)? DetectSheetSizeMm(Document doc, ViewSheet sheet)
    {
        try
        {
            var tb = new FilteredElementCollector(doc, sheet.Id)
                .OfCategory(BuiltInCategory.OST_TitleBlocks)
                .OfClass(typeof(FamilyInstance))
                .FirstElement() as FamilyInstance;
            if (tb == null)
                return null;

            return ReadTitleblockSize(tb);
        }
        catch
        {
            return null;
        }
    }

    // Известные форматы бумаги, мм (для определения по основной надписи)
    private static readonly (string Token, int W, int H)[] PaperSizesMm =
    {
        ("ISO_A0", 841, 1189), ("ISO_A1", 594, 841), ("ISO_A2", 420, 594), ("ISO_A3", 297, 420),
        ("ISO_A4", 210, 297), ("ISO_B1", 707, 1000), ("ISO_B2", 500, 707), ("ISO_B3", 353, 500),
        ("ISO_B4", 250, 353), ("ANSI_A", 216, 279), ("ANSI_B", 279, 432), ("ANSI_C", 432, 559),
        ("ANSI_D", 559, 864), ("ANSI_E", 864, 1118)
    };

    /// <summary>Определяет формат бумаги (например «ISO_A1») по размерам основной надписи.</summary>
    public static string DetectPaperFormat(Document doc, ViewSheet sheet)
    {
        var dims = DetectSheetSizeMm(doc, sheet);
        if (!dims.HasValue)
            return null;

        foreach (var p in PaperSizesMm)
        {
            if ((Math.Abs(dims.Value.W - p.W) <= 5 && Math.Abs(dims.Value.H - p.H) <= 5) ||
                (Math.Abs(dims.Value.W - p.H) <= 5 && Math.Abs(dims.Value.H - p.W) <= 5))
                return p.Token;
        }

        return null;
    }

    private static bool TryParseEnum<TEnum>(string name, out TEnum value) where TEnum : struct
    {
        return Enum.TryParse(name, true, out value);
    }

    // ---------- Экспорт ----------

    /// <summary>Экспортирует лист в выбранный формат. Возвращает полный путь созданного файла.</summary>
    public static string ExportSheet(Document doc, ViewSheet sheet, string format, BatchPrintSettings s,
        string targetPath)
        => NPlugin.Core.Export.ExportFilePublisher.Publish(targetPath, staged => ExportSheetCore(doc, sheet, format, s, staged));

    private static string ExportSheetCore(Document doc, ViewSheet sheet, string format, BatchPrintSettings s,
        string targetPath)
    {
        switch (format)
        {
            case "PDF":
                ExportPdfSingle(doc, sheet, s, targetPath);
                return targetPath + ".pdf";
            case "DWG":
                ExportDwg(doc, sheet, s.DwgSetup, targetPath);
                return targetPath + ".dwg";
            case "DXF":
                ExportDxf(doc, sheet, s.DxfSetup, targetPath);
                return targetPath + ".dxf";
            case "DGN":
                ExportDgn(doc, sheet, s.DgnSetup, targetPath);
                return targetPath + ".dgn";
            case "DWF":
                ExportDwf(doc, sheet, targetPath, new DWFExportOptions());
                return targetPath + ".dwf";
            case "IFC":
                var ifc = new IFCExportOptions
                {
                    FilterViewId = sheet.Id,
                    ExportBaseQuantities = true,
                    SpaceBoundaryLevel = 0
                };
                ExportWithRollback(doc, "IFC", () => doc.Export(Path.GetDirectoryName(targetPath), Path.GetFileName(targetPath), ifc));
                return targetPath + ".ifc";
            case "NWC":
                if (!OptionalFunctionalityUtils.IsNavisworksExporterAvailable())
                    throw new InvalidOperationException("Для этой версии Revit не установлен экспортер NWC.");
                var nwc = new NavisworksExportOptions
                {
                    ExportScope = NavisworksExportScope.View,
                    ViewId = sheet.Id,
                    ConvertElementProperties = true
                };
                doc.Export(Path.GetDirectoryName(targetPath), Path.GetFileName(targetPath), nwc);
                return targetPath + ".nwc";
            case "IMG":
                ExportImageSingle(doc, sheet, s, targetPath);
                return targetPath + "." + ImgExtension(s.ImgType);
            default:
                throw new InvalidOperationException(Loc.Get("Common_UnknownFormat") + format);
        }
    }

    /// <summary>Экспорт нескольких листов в один объединённый файл (PDF/DWF).</summary>
    public static string ExportCombined(Document doc, ViewSet views, string format, BatchPrintSettings s,
        string targetPath)
        => NPlugin.Core.Export.ExportFilePublisher.Publish(targetPath, staged => ExportCombinedCore(doc, views, format, s, staged));

    private static string ExportCombinedCore(Document doc, ViewSet views, string format, BatchPrintSettings s,
        string targetPath)
    {
        switch (format)
        {
            case "PDF":
                var pdf = BuildPdfOptions(s, null);
                pdf.Combine = true;
                pdf.FileName = Path.GetFileName(targetPath);
                if (!doc.Export(Path.GetDirectoryName(targetPath),
                    views.Cast<View>().OrderBy(v => (v as ViewSheet)?.SheetNumber ?? v.Name, StringComparer.OrdinalIgnoreCase).Select(v => v.Id).ToList(), pdf))
                    throw new InvalidOperationException(Loc.Get("Error_PdfNotCreated"));
                return targetPath + ".pdf";
            case "DWF":
                ExportDwfCombined(doc, views, targetPath);
                return targetPath + ".dwf";
            default:
                throw new InvalidOperationException(Loc.Get("Print_CombineNotSupported") + format);
        }
    }

    private static PDFExportOptions BuildPdfOptions(BatchPrintSettings s, string paperFormatOverride)
    {
        var o = new PDFExportOptions
        {
            PaperPlacement = s.PdfPlacement == "Margins" ? PaperPlacementType.Margins : PaperPlacementType.Center,
            ColorDepth = TryParseEnum(s.PdfColorDepth, out ColorDepthType cd) ? cd : ColorDepthType.Color,
            RasterQuality = TryParseEnum(s.PdfRasterQuality, out RasterQualityType rq) ? rq : RasterQualityType.High,
            ZoomType = s.PdfZoomType == "Zoom" ? ZoomType.Zoom : ZoomType.FitToPage,
            ZoomPercentage = s.PdfZoom > 0 ? s.PdfZoom : 100,
            HideScopeBoxes = s.PdfHideScopeBoxes,
            HideCropBoundaries = s.PdfHideCropBoundaries,
            HideUnreferencedViewTags = s.PdfHideUnreferencedViewTags,
            HideReferencePlane = false,
            ViewLinksInBlue = s.PdfViewLinksInBlue,
            MaskCoincidentLines = s.PdfMaskCoincidentLines
        };

        var formatName = paperFormatOverride ?? s.PdfPaperFormat;
        if (!string.IsNullOrWhiteSpace(formatName) && formatName != "auto" &&
            TryParseEnum<ExportPaperFormat>(formatName, out var fmt))
        {
            o.PaperFormat = fmt;
        }

        if (s.PdfOrientation == "Portrait")
            o.PaperOrientation = PageOrientationType.Portrait;
        else if (s.PdfOrientation == "Landscape")
            o.PaperOrientation = PageOrientationType.Landscape;

        return o;
    }

    private static void ExportPdfSingle(Document doc, ViewSheet sheet, BatchPrintSettings s, string targetPath)
    {
        var options = BuildPdfOptions(s, null);
        options.Combine = true;
        options.FileName = Path.GetFileName(targetPath);

        // Export to an isolated folder so an unsuccessful export cannot replace an existing report.
        var tmp = Path.Combine(Path.GetDirectoryName(targetPath), ".npl_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            if (!doc.Export(tmp, new List<ElementId> { sheet.Id }, options))
                throw new InvalidOperationException(Loc.Get("Error_PdfNotCreated"));
            var produced = Directory.GetFiles(tmp, "*.pdf").FirstOrDefault();
            if (produced == null)
                throw new InvalidOperationException(Loc.Get("Error_PdfNotCreated"));

            var final = targetPath + ".pdf";
            if (File.Exists(final))
                File.Delete(final);
            File.Move(produced, final);
        }
        finally
        {
            try { Directory.Delete(tmp, true); }
            catch { /* временная папка останется — не критично */ }
        }
    }

    private static void ExportDwg(Document doc, ViewSheet sheet, string setup, string targetPath)
    {
        var options = !string.IsNullOrWhiteSpace(setup)
            ? DWGExportOptions.GetPredefinedOptions(doc, setup)
            : new DWGExportOptions();
        if (!doc.Export(Path.GetDirectoryName(targetPath), Path.GetFileName(targetPath), new List<ElementId> { sheet.Id }, options))
            throw new IOException("Revit отклонил экспорт.");
    }

    private static void ExportDxf(Document doc, ViewSheet sheet, string setup, string targetPath)
    {
        var options = !string.IsNullOrWhiteSpace(setup)
            ? DXFExportOptions.GetPredefinedOptions(doc, setup)
            : new DXFExportOptions();
        if (!doc.Export(Path.GetDirectoryName(targetPath), Path.GetFileName(targetPath), new List<ElementId> { sheet.Id }, options))
            throw new IOException("Revit отклонил экспорт.");
    }

    private static void ExportDgn(Document doc, ViewSheet sheet, string setup, string targetPath)
    {
        var options = !string.IsNullOrWhiteSpace(setup)
            ? DGNExportOptions.GetPredefinedOptions(doc, setup)
            : new DGNExportOptions();
        if (string.IsNullOrWhiteSpace(options.SeedName))
        {
            var assemblyDirectory = Path.GetDirectoryName(typeof(Document).Assembly.Location);
            var unitName = doc.DisplayUnitSystem == DisplayUnit.METRIC ? "Metric" : "Imperial";
            var format = options.FileVersion.ToString().IndexOf("V7", StringComparison.OrdinalIgnoreCase) >= 0 ? "V7" : "V8";
            var seed = Path.Combine(assemblyDirectory, "ACADInterop", format + "-" + unitName + "-Seed2D.dgn");
            if (!File.Exists(seed)) throw new FileNotFoundException("Выберите настройку DGN с существующим файлом шаблона.", seed);
            options.SeedName = seed;
        }

        if (!doc.Export(Path.GetDirectoryName(targetPath), Path.GetFileName(targetPath), new List<ElementId> { sheet.Id }, options))
            throw new IOException("Revit отклонил экспорт.");
    }

    private static void ExportDwf(Document doc, ViewSheet sheet, string targetPath, DWFExportOptions options)
    {
        var viewSet = new ViewSet();
        viewSet.Insert(sheet);
        ExportWithRollback(doc, "DWF", () => doc.Export(Path.GetDirectoryName(targetPath), Path.GetFileName(targetPath), viewSet, options));
    }

    private static void ExportDwfCombined(Document doc, ViewSet views, string targetPath)
    {
        ExportWithRollback(doc, "DWF", () => doc.Export(Path.GetDirectoryName(targetPath), Path.GetFileName(targetPath), views, new DWFExportOptions()));
    }

    private static void ExportWithRollback(Document doc, string format, Func<bool> export)
    {
        using var transaction = new Transaction(doc, "N Plugin — экспорт " + format);
        transaction.Start();
        try
        {
            if (!export()) throw new IOException("Revit отклонил экспорт " + format + ".");
        }
        finally
        {
            if (transaction.RollBack() != TransactionStatus.RolledBack)
                throw new InvalidOperationException("Не удалось отменить временные изменения " + format + ".");
        }
    }

    private static void ExportImageSingle(Document doc, ViewSheet sheet, BatchPrintSettings s, string targetPath)
    {
        var fileType = ImgFileType(s.ImgType);
        var tmp = Path.Combine(Path.GetDirectoryName(targetPath), ".npl_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            var options = new ImageExportOptions
            {
                ExportRange = ExportRange.SetOfViews,
                ZoomType = ZoomFitType.FitToPage,
                ImageResolution = ImgResolution(s.ImgDpi),
                HLRandWFViewsFileType = fileType,
                ShadowViewsFileType = fileType,
                FilePath = Path.Combine(tmp, "img")
            };
            options.SetViewsAndSheets(new List<ElementId> { sheet.Id });

            doc.ExportImage(options);
            var ext = ImgExtension(s.ImgType);
            var produced = Directory.GetFiles(tmp, "*." + ext).FirstOrDefault();
            if (produced == null)
                throw new InvalidOperationException(Loc.Get("Error_ImageNotCreated"));

            var final = targetPath + "." + ext;
            if (File.Exists(final))
                File.Delete(final);
            File.Move(produced, final);
        }
        finally
        {
            try { Directory.Delete(tmp, true); }
            catch { /* не критично */ }
        }
    }

    private static ImageFileType ImgFileType(string type)
    {
        switch ((type ?? "").ToUpperInvariant())
        {
            case "JPG": return ImageFileType.JPEGMedium;
            case "TIF": case "TIFF": return ImageFileType.TIFF;
            case "BMP": return ImageFileType.BMP;
            default: return ImageFileType.PNG;
        }
    }

    private static ImageResolution ImgResolution(int dpi)
    {
        if (dpi >= 600) return ImageResolution.DPI_600;
        if (dpi >= 300) return ImageResolution.DPI_300;
        if (dpi >= 150) return ImageResolution.DPI_150;
        return ImageResolution.DPI_72;
    }

    private static string ImgExtension(string type)
    {
        switch ((type ?? "").ToUpperInvariant())
        {
            case "JPG": return "jpg";
            case "TIF": case "TIFF": return "tif";
            case "BMP": return "bmp";
            default: return "png";
        }
    }

    // ---------- Печать на физический принтер ----------

    /// <summary>Печатает лист на выбранном принтере через PrintManager.</summary>
    public static void PrintSheet(Document doc, ViewSheet sheet, BatchPrintSettings s,
        IDictionary<string, string> values)
    {
        var pm = doc.PrintManager;
        if (!string.IsNullOrWhiteSpace(s.PrinterName))
            pm.SelectNewPrintDriver(s.PrinterName);

        pm.PrintRange = PrintRange.Current;
        pm.CopyNumber = s.PrintCopies > 0 ? s.PrintCopies : 1;
        pm.Collate = s.PrintCollate;

        var setting = pm.PrintSetup.CurrentPrintSetting;
        var pp = setting.PrintParameters;

        if (s.PrintOrientation == "Portrait")
            pp.PageOrientation = PageOrientationType.Portrait;
        else if (s.PrintOrientation == "Landscape")
            pp.PageOrientation = PageOrientationType.Landscape;

        if (!string.IsNullOrWhiteSpace(s.PrintPaperSize) && s.PrintPaperSize != "auto")
        {
            var paper = FindPaperSize(pm, s.PrintPaperSize);
            if (paper != null)
                pp.PaperSize = paper;
        }
        else
        {
            var format = DetectPaperFormat(doc, sheet);
            if (format != null)
            {
                var token = FormatTokenShort(format);
                var paper = FindPaperSize(pm, token);
                if (paper != null)
                    pp.PaperSize = paper;
            }
        }

        pm.PrintSetup.CurrentPrintSetting = setting;

        pm.PrintToFile = s.PrintToFile;
        if (s.PrintToFile)
        {
            var dir = values != null && values.TryGetValue("$dir", out var d) ? d : null;
            var name = RenderName(s.PrintFileTemplate, values, sheet);
            var path = dir != null ? Path.Combine(dir, name + ".ps") : name + ".ps";
            for (var number = 2; File.Exists(path); number++)
                path = Path.Combine(dir ?? "", name + "_" + number + ".ps");
            pm.PrintToFileName = path;
        }

        if (!pm.SubmitPrint(sheet)) throw new IOException("Revit не принял задание печати.");
    }

    /// <summary>Короткий токен формата для поиска в списке бумаг принтера («ISO_A1» → «A1»).</summary>
    private static string FormatTokenShort(string format)
    {
        var idx = format.LastIndexOf('_');
        return idx >= 0 && idx < format.Length - 1 ? format.Substring(idx + 1) : format;
    }

    private static PaperSize FindPaperSize(PrintManager pm, string nameOrToken)
    {
        foreach (PaperSize p in pm.PaperSizes)
        {
            if (string.Equals(p.Name, nameOrToken, StringComparison.OrdinalIgnoreCase))
                return p;
        }

        foreach (PaperSize p in pm.PaperSizes)
        {
            if (p.Name != null && p.Name.IndexOf(nameOrToken, StringComparison.OrdinalIgnoreCase) >= 0)
                return p;
        }

        return null;
    }
}
