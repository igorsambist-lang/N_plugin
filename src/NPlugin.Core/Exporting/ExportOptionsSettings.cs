namespace NPlugin.Core.Exporting;

public sealed class ExportOptionsSettings
{
    public int SchemaVersion { get; set; } = 1;
    public bool NwcConvertElementProperties { get; set; } = true;
    public bool NwcParametersAll { get; set; } = true;
    public bool NwcExportElementIds { get; set; } = true;
    public bool NwcExportLinks { get; set; } = true;
    public bool NwcExportParts { get; set; } = true;
    public bool NwcExportRoomGeometry { get; set; } = true;
    public bool NwcExportRoomAsAttribute { get; set; } = true;
    public bool NwcSharedCoordinates { get; set; } = true;
    public bool NwcDivideFileIntoLevels { get; set; }
    public bool NwcFindMissingMaterials { get; set; }
    public bool NwcExportUrls { get; set; } = true;
    public bool NwcConvertLinkedCadFormats { get; set; }
    public bool NwcConvertLights { get; set; }
    public double NwcFacetingFactor { get; set; } = 1.0;
    public string IfcFileVersion { get; set; } = "Default";
    public bool IfcExportBaseQuantities { get; set; } = true;
    public int IfcSpaceBoundaryLevel { get; set; }
    public bool IfcWallAndColumnSplitting { get; set; }
    public bool RvtDetachAndPreserveWorksets { get; set; } = true;
    public bool RvtUnloadLinksAfterSave { get; set; } = true;

    public ExportOptionsSettings Clone() => (ExportOptionsSettings)MemberwiseClone();
}
