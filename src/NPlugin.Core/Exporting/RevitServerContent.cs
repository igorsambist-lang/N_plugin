using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace NPlugin.Core.Exporting;

public sealed class RevitServerContent
{
    public string Path { get; set; } = "";
    public List<string> Folders { get; set; } = new List<string>();
    public List<RevitServerModelInfo> Models { get; set; } = new List<RevitServerModelInfo>();
}

public sealed class RevitServerModelInfo
{
    public string Name { get; set; } = "";
    public long ModelSize { get; set; }
}

public static class RevitServerContentReader
{
    public static RevitServerContent Read(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var result = new RevitServerContent { Path = String(root, "Path") };
        if (root.TryGetProperty("Folders", out var folders) && folders.ValueKind == JsonValueKind.Array)
        {
            foreach (var folder in folders.EnumerateArray())
            {
                var name = folder.ValueKind == JsonValueKind.String ? folder.GetString() : String(folder, "Name");
                if (!string.IsNullOrWhiteSpace(name)) result.Folders.Add(name);
            }
        }
        if (root.TryGetProperty("Models", out var models) && models.ValueKind == JsonValueKind.Array)
        {
            foreach (var model in models.EnumerateArray())
            {
                var name = String(model, "Name");
                if (string.IsNullOrWhiteSpace(name)) continue;
                long size;
                result.Models.Add(new RevitServerModelInfo
                {
                    Name = name,
                    ModelSize = model.TryGetProperty("ModelSize", out var value) && value.TryGetInt64(out size) ? size : 0,
                });
            }
        }
        result.Folders = result.Folders.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name).ToList();
        result.Models = result.Models.OrderBy(model => model.Name).ToList();
        return result;
    }

    private static string String(JsonElement element, string name)
    {
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";
    }
}
