using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NPlugin.Core.Exporting;
using NPlugin.UI.ViewModels;

namespace NPlugin.UI.Services;

public static class FutureModelExportImporter
{
    public static ModelExportSettings Read(string path) => Convert(FutureExportTemplateReader.Read(path));

    public static ModelExportSettings Convert(FutureExportFile file)
    {
        if (file?.ExportDatas == null) throw new InvalidDataException("Файл Future не содержит ExportDatas.");
        return new ModelExportSettings
        {
            Projects = file.ExportDatas.Select(ConvertProject).ToList(),
        };
    }

    private static ModelExportProjectSettings ConvertProject(FutureExportProject source)
    {
        var formats = Formats(source);
        var models = (source.Models ?? new List<FutureExportModel>()).Select(model => ConvertModel(model, formats)).ToList();
        var outputDirectory = models.Select(model => model.NwcOutputDir).FirstOrDefault(path => !string.IsNullOrWhiteSpace(path))
            ?? models.Select(model => model.IfcOutputDir).FirstOrDefault(path => !string.IsNullOrWhiteSpace(path))
            ?? models.Select(model => DirectoryName(model.RvtOutputFile)).FirstOrDefault(path => !string.IsNullOrWhiteSpace(path))
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "NPlugin", "Exports");
        var exportOptions = ConvertNwcOptions(source.ExportNwcOptions);
        var ifc = source.ExportIfcOptions ?? new FutureIfcOptions();
        exportOptions.IfcFileVersion = IfcVersion(ifc.IFCVer);
        exportOptions.IfcExportBaseQuantities = ifc.ExportBaseQuantities;
        exportOptions.IfcSpaceBoundaryLevel = ifc.SpaceBoundaries;
        exportOptions.IfcWallAndColumnSplitting = ifc.SplitWallsAndColumns;
        return new ModelExportProjectSettings
        {
            Id = string.IsNullOrWhiteSpace(source.JobId) ? Guid.NewGuid().ToString("N") : source.JobId,
            Name = source.Name,
            RevitVersion = source.Version > 0 ? source.Version.ToString() : "",
            OutputDir = outputDirectory,
            ExportOptions = exportOptions,
            IsScheduled = source.TimeSettings?.DelayExport == true,
            ScheduledAt = source.TimeSettings?.DelayExport == true ? source.TimeSettings.ExportDate : DateTime.MinValue,
            Models = models,
        };
    }

    private static ModelExportModelSettings ConvertModel(FutureExportModel source, IList<string> formats)
    {
        var allViews = source.Views ?? new List<FutureExportView>();
        var exportedViews = allViews.Where(view => view.Export).ToList();
        var primary = formats.FirstOrDefault() ?? ModelExportFormats.RvtDetached;
        return new ModelExportModelSettings
        {
            Path = source.Path ?? "",
            IsExport = source.IsExport && formats.Count > 0 && (formats.Contains(ModelExportFormats.Nwc) || formats.Contains(ModelExportFormats.Ifc) ? exportedViews.Count > 0 : true),
            IsExpanded = source.IsExpanded,
            Format = primary,
            Formats = formats.ToList(),
            OutputName = Path.GetFileNameWithoutExtension(source.Path),
            NwcOutputDir = source.SaveNwcFolder ?? "",
            IfcOutputDir = source.SaveIfcFolder ?? "",
            RvtOutputFile = source.SaveRvtFile ?? "",
            Views = allViews.Select(view => new ModelExportViewSettings
            {
                IsExport = view.Export,
                ViewName = view.ViewName ?? "",
                OutputName = formats.Contains(ModelExportFormats.Nwc) && !string.IsNullOrWhiteSpace(view.NwcFileName)
                    ? view.NwcFileName
                    : !string.IsNullOrWhiteSpace(view.IfcFileName) ? view.IfcFileName : Path.GetFileNameWithoutExtension(source.Path),
            }).ToList(),
        };
    }

    private static ExportOptionsSettings ConvertNwcOptions(FutureNwcOptions source)
    {
        source = source ?? new FutureNwcOptions();
        return new ExportOptionsSettings
        {
            NwcConvertElementProperties = source.ConvertElementProperties,
            NwcParametersAll = source.Parameters == 2,
            NwcExportElementIds = source.ExportElementIds,
            NwcExportLinks = source.ExportLinks,
            NwcExportParts = source.ExportParts,
            NwcExportRoomGeometry = source.ExportRoomGeometry,
            NwcExportRoomAsAttribute = source.ExportRoomAsAttribute,
            NwcSharedCoordinates = source.Coordinates == 1,
            NwcDivideFileIntoLevels = source.DivideFileIntoLevels,
            NwcFindMissingMaterials = source.FindMissingMaterials,
            NwcExportUrls = source.ExportUrls,
            NwcConvertLinkedCadFormats = source.ConvertLinkedCADFormats,
            NwcConvertLights = source.ConvertLights,
            NwcFacetingFactor = source.FacetingFactor,
            IfcFileVersion = "Default",
        };
    }

    private static List<string> Formats(FutureExportProject source)
    {
        var formats = new List<string>();
        if (source.ToRvt) formats.Add(source.AsCM ? ModelExportFormats.RvtCentral : ModelExportFormats.RvtDetached);
        if (source.ToNwc) formats.Add(ModelExportFormats.Nwc);
        if (source.ToIfc) formats.Add(ModelExportFormats.Ifc);
        return formats;
    }

    private static string IfcVersion(int value)
    {
        switch (value)
        {
            case 8: return "IFCBCA";
            case 9: return "IFC2x2";
            case 10: return "IFC2x3";
            case 17: return "IFCCOBIE";
            case 21: return "IFC2x3CV2";
            case 23: return "IFC4";
            case 24: return "IFC2x3FM";
            case 25: return "IFC4RV";
            case 26: return "IFC4DTV";
            case 27: return "IFC2x3BFM";
            case 29: return "IFC4x3";
            case 30: return "IFCSG";
            default: return "Default";
        }
    }

    private static string DirectoryName(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var normalized = path.Replace('/', '\\');
        var index = normalized.LastIndexOf('\\');
        return index > 0 ? normalized.Substring(0, index) : "";
    }
}
