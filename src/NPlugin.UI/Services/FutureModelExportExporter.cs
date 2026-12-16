using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using NPlugin.Core.Exporting;
using NPlugin.UI.ViewModels;

namespace NPlugin.UI.Services;

public static class FutureModelExportExporter
{
    public static void Write(string path, ModelExportSettings settings)
    {
        var file = new FutureExportFile
        {
            ExportDatas = (settings?.Projects ?? throw new InvalidDataException("Нет объектов для экспорта.")).Select(ConvertProject).ToList(),
        };
        var json = JsonSerializer.Serialize(file, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, json);
    }

    private static FutureExportProject ConvertProject(ModelExportProjectSettings project)
    {
        var projectModels = project.Models ?? new System.Collections.Generic.List<ModelExportModelSettings>();
        var formats = projectModels.SelectMany(model => model.Formats ?? new System.Collections.Generic.List<string> { model.Format })
            .Where(format => !string.IsNullOrWhiteSpace(format)).ToList();
        return new FutureExportProject
        {
            Name = project.Name,
            JobId = project.Id,
            Version = int.TryParse(project.RevitVersion, out var version) ? version : 0,
            Models = projectModels.Select(model => new FutureExportModel
            {
                IsExport = model.IsExport,
                IsExpanded = model.IsExpanded,
                Path = model.Path,
                SaveRvtFile = model.RvtOutputFile ?? "",
                SaveNwcFolder = model.NwcOutputDir ?? "",
                SaveIfcFolder = model.IfcOutputDir ?? "",
                Views = (model.Views ?? new System.Collections.Generic.List<ModelExportViewSettings>()).Select(view => new FutureExportView
                {
                    ViewName = view.ViewName,
                    NwcFileName = view.OutputName,
                    IfcFileName = view.OutputName,
                    Export = view.IsExport,
                }).ToList(),
            }).ToList(),
            ExportNwcOptions = ConvertNwc(project.ExportOptions),
            ExportIfcOptions = ConvertIfc(project.ExportOptions),
            TimeSettings = new FutureTimeSettings
            {
                DelayExport = project.IsScheduled,
                ExportNow = !project.IsScheduled,
                ExportDate = project.ScheduledAt,
                Interval = 1,
            },
            ToRvt = formats.Any(format => format != ModelExportFormats.Nwc && format != ModelExportFormats.Ifc),
            ToNwc = formats.Contains(ModelExportFormats.Nwc),
            ToIfc = formats.Contains(ModelExportFormats.Ifc),
            AsCM = formats.Contains(ModelExportFormats.RvtCentral),
        };
    }

    private static FutureNwcOptions ConvertNwc(ExportOptionsSettings options)
    {
        options = options ?? new ExportOptionsSettings();
        return new FutureNwcOptions
        {
            ExportRoomAsAttribute = options.NwcExportRoomAsAttribute,
            DivideFileIntoLevels = options.NwcDivideFileIntoLevels,
            FindMissingMaterials = options.NwcFindMissingMaterials,
            ExportRoomGeometry = options.NwcExportRoomGeometry,
            FacetingFactor = options.NwcFacetingFactor,
            ExportElementIds = options.NwcExportElementIds,
            ConvertElementProperties = options.NwcConvertElementProperties,
            ExportUrls = options.NwcExportUrls,
            ExportParts = options.NwcExportParts,
            ExportLinks = options.NwcExportLinks,
            ConvertLinkedCADFormats = options.NwcConvertLinkedCadFormats,
            ConvertLights = options.NwcConvertLights,
            ExportScope = 1,
            Parameters = options.NwcParametersAll ? 2 : 1,
            Coordinates = options.NwcSharedCoordinates ? 1 : 0,
        };
    }

    private static FutureIfcOptions ConvertIfc(ExportOptionsSettings options)
    {
        options = options ?? new ExportOptionsSettings();
        return new FutureIfcOptions
        {
            IFCVer = IfcVersion(options.IfcFileVersion),
            SpaceBoundaries = options.IfcSpaceBoundaryLevel,
            SplitWallsAndColumns = options.IfcWallAndColumnSplitting,
            ExportBaseQuantities = options.IfcExportBaseQuantities,
        };
    }

    private static int IfcVersion(string value)
    {
        switch (value)
        {
            case "IFCBCA": return 8;
            case "IFC2x2": return 9;
            case "IFC2x3": return 10;
            case "IFCCOBIE": return 17;
            case "IFC2x3CV2": return 21;
            case "IFC4": return 23;
            case "IFC2x3FM": return 24;
            case "IFC4RV": return 25;
            case "IFC4DTV": return 26;
            case "IFC2x3BFM": return 27;
            case "IFC4x3": return 29;
            case "IFCSG": return 30;
            default: return 0;
        }
    }
}
