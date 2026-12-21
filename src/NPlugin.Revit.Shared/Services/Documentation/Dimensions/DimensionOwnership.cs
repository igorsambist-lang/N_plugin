using System;
using System.Collections.Generic;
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

    public static bool TryRead(Dimension dimension, out DimensionAnchor anchor, out DimensionSupport support)
    {
        anchor = DimensionAnchor.Center;
        support = DimensionSupport.Any;
        var schema = Schema.Lookup(Id);
        if (schema == null || dimension == null) return false;
        var entity = dimension.GetEntity(schema);
        return entity.IsValid() && Enum.TryParse(entity.Get<string>(schema.GetField("Anchor")), out anchor) && Enum.TryParse(entity.Get<string>(schema.GetField("Support")), out support);
    }

    public static Reference[] ReadCreationReferences(Dimension dimension)
    {
        var schema = Schema.Lookup(Id);
        if (schema == null) return null;
        var entity = dimension.GetEntity(schema);
        if (!entity.IsValid()) return null;
        try
        {
            var references = entity.Get<string>(schema.GetField("References")).Split('|').Select(value => Reference.ParseFromStableRepresentation(dimension.Document, value)).ToArray();
            string Identity(Reference reference) => reference.ElementId + ":" + reference.LinkedElementId;
            return references.Select(Identity).OrderBy(value => value, StringComparer.Ordinal).SequenceEqual(dimension.References.Cast<Reference>().Select(Identity).OrderBy(value => value, StringComparer.Ordinal)) ? references : null;
        }
        catch { return null; }
    }

    public static void Write(Dimension dimension, Guid run, SmartDimensionSettings settings, DimensionAnchor anchor, DimensionSupport support, IEnumerable<Reference> creationReferences = null)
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
        var old = dimension.GetEntity(schema);
        var stored = creationReferences != null ? string.Join("|", creationReferences.Select(reference => reference.ConvertToStableRepresentation(dimension.Document))) : old.IsValid() ? old.Get<string>(schema.GetField("References")) : string.Join("|", dimension.References.Cast<Reference>().Select(reference => reference.ConvertToStableRepresentation(dimension.Document)));
        var entity = new Entity(schema);
        var values = new[]
        {
            "1", run.ToString("D"), settings.PresetId.ToString("D"), dimension.Document.GetElement(dimension.OwnerViewId)?.UniqueId ?? string.Empty,
            stored, anchor.ToString(), support.ToString()
        };
        for (var i = 0; i < Fields.Length; i++) entity.Set(schema.GetField(Fields[i]), values[i]);
        dimension.SetEntity(entity);
    }
}
