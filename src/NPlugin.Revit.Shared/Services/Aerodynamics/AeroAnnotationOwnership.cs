using System;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;

namespace NPlugin.Services.Aerodynamics;

internal static class AeroAnnotationOwnership
{
    private static readonly Guid SchemaId = new Guid("0c17d3a3-2959-49db-b5a3-3780faf2c182");
    private const string Field = "Owner";
    private const string Owner = "NPlugin.Aerodynamics";

    internal static void Mark(TextNote note)
    {
        var schema = Schema.Lookup(SchemaId);
        if (schema == null)
        {
            var builder = new SchemaBuilder(SchemaId);
            builder.SetSchemaName("NPluginAeroNotes");
            builder.AddSimpleField(Field, typeof(string));
            schema = builder.Finish();
        }
        var entity = new Entity(schema);
        entity.Set(Field, Owner);
        note.SetEntity(entity);
    }

    internal static bool IsOwned(TextNote note)
    {
        var schema = Schema.Lookup(SchemaId);
        if (schema == null) return false;
        var entity = note.GetEntity(schema);
        return entity.IsValid() && entity.Get<string>(Field) == Owner;
    }
}
