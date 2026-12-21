using System;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using NPlugin.Core.Documentation;

namespace NPlugin.Services.Documentation.Dimensions;

internal static class DimensionOwnership
{
    private static readonly Guid Id = new Guid("416319e4-d562-4256-be40-610c1b6d07e6");
    private static readonly string[] Fields = { "Algorithm", "Run", "Preset", "View", "References", "Anchor", "Support" };

    public static bool IsOwned(Dimension dimension)
    {
        var schema = Schema.Lookup(Id);
        return schema != null && dimension != null && dimension.GetEntity(schema).IsValid();
    }

    public static void Write(Dimension dimension, Guid run, SmartDimensionSettings settings, DimensionAnchor anchor, DimensionSupport support)
    {
        var schema = Schema.Lookup(Id);
        if (schema == null)
        {
            var builder = new SchemaBuilder(Id);
            builder.SetSchemaName("NPluginSmartDimensionOwnership");
            builder.SetReadAccessLevel(AccessLevel.Public);
            builder.SetWriteAccessLevel(AccessLevel.Public);
            foreach (var name in Fields) builder.AddSimpleField(name, typeof(string));
            schema = builder.Finish();
        }
        var entity = new Entity(schema);
        var values = new[]
        {
            "1", run.ToString("D"), settings.PresetId.ToString("D"), dimension.Document.GetElement(dimension.OwnerViewId)?.UniqueId ?? string.Empty,
            string.Join("|", dimension.References.Cast<Reference>().Select(reference => reference.ConvertToStableRepresentation(dimension.Document))), anchor.ToString(), support.ToString()
        };
        for (var i = 0; i < Fields.Length; i++) entity.Set(schema.GetField(Fields[i]), values[i]);
        dimension.SetEntity(entity);
    }
}
