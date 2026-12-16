using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace NPlugin.Core.Exporting;

public sealed class FutureExportFile
{
    public List<FutureExportProject> ExportDatas { get; set; } = new List<FutureExportProject>();
}

public sealed class FutureExportProject
{
    public List<FutureExportModel> Models { get; set; } = new List<FutureExportModel>();
    public string Name { get; set; } = "";
    public bool IsChecked { get; set; }
    public FutureNwcOptions ExportNwcOptions { get; set; } = new FutureNwcOptions();
    public FutureIfcOptions ExportIfcOptions { get; set; } = new FutureIfcOptions();
    public FutureTimeSettings TimeSettings { get; set; } = new FutureTimeSettings();
    public string JobId { get; set; } = "";
    public int Version { get; set; }
    public bool ToRvt { get; set; }
    public bool ToNwc { get; set; }
    public bool ToIfc { get; set; }
    public bool AsCM { get; set; }
}

public sealed class FutureExportModel
{
    public bool IsExport { get; set; } = true;
    public bool IsExpanded { get; set; }
    public List<FutureExportView> Views { get; set; } = new List<FutureExportView>();
    public string Path { get; set; } = "";
    public string SaveRvtFile { get; set; } = "";
    public string SaveNwcFolder { get; set; } = "";
    public string SaveIfcFolder { get; set; } = "";
}

public sealed class FutureExportView
{
    public string ViewName { get; set; } = "";
    public string IfcFileName { get; set; } = "";
    public string NwcFileName { get; set; } = "";
    public bool Export { get; set; } = true;
}

public sealed class FutureNwcOptions
{
    public bool ExportRoomAsAttribute { get; set; } = true;
    public bool DivideFileIntoLevels { get; set; }
    public bool FindMissingMaterials { get; set; }
    public bool ExportRoomGeometry { get; set; }
    public double FacetingFactor { get; set; } = 1.0;
    public bool ExportElementIds { get; set; } = true;
    public bool ConvertElementProperties { get; set; } = true;
    public bool ExportUrls { get; set; } = true;
    public bool ExportParts { get; set; } = true;
    public bool ExportLinks { get; set; }
    public bool ConvertLinkedCADFormats { get; set; }
    public bool ConvertLights { get; set; }
    public int ExportScope { get; set; } = 1;
    public int Parameters { get; set; } = 2;
    public int Coordinates { get; set; } = 1;
}

public sealed class FutureIfcOptions
{
    public int IFCVer { get; set; }
    public int SpaceBoundaries { get; set; }
    public bool SplitWallsAndColumns { get; set; }
    public bool ExportBaseQuantities { get; set; }
}

public sealed class FutureTimeSettings
{
    public bool ExportNow { get; set; } = true;
    public bool DelayExport { get; set; }
    public DateTime ExportDate { get; set; }
    public int Interval { get; set; }
}

public static class FutureExportTemplateReader
{
    public static FutureExportFile Read(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) throw new FileNotFoundException("JSON-шаблон Future не найден.", path);
        var file = Json.Deserialize<FutureExportFile>(File.ReadAllText(path));
        if (file?.ExportDatas == null) throw new InvalidDataException("В JSON отсутствует массив ExportDatas.");
        if (file.ExportDatas.Any(project => string.IsNullOrWhiteSpace(project.Name))) throw new InvalidDataException("Объект Future без имени.");
        return file;
    }

    public static bool IsFutureFile(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        using var document = System.Text.Json.JsonDocument.Parse(json);
        return document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object && document.RootElement.TryGetProperty("ExportDatas", out _);
    }
}
