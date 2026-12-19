using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LiveWall;

/// <summary>Uygulamayla gelen hazır sahne duvar kağıdı (web/scenes/&lt;id&gt;/scene.json).</summary>
internal sealed class SceneInfo
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public JsonObject Manifest { get; init; } = new();

    /// <summary>Manifestteki her özelliğin varsayılan değeri.</summary>
    public Dictionary<string, JsonElement> DefaultProps()
    {
        var result = new Dictionary<string, JsonElement>();
        if (Manifest["props"] is not JsonArray props) return result;
        foreach (var p in props.OfType<JsonObject>())
        {
            string? key = p["key"]?.GetValue<string>();
            var def = p["default"];
            if (key == null || def == null) continue;
            result[key] = JsonSerializer.SerializeToElement(def);
        }
        return result;
    }
}

internal static class SceneCatalog
{
    private static List<SceneInfo>? _scenes;

    public static string Folder => Path.Combine(WebEnv.WebRoot, "scenes");

    public static IReadOnlyList<SceneInfo> All => _scenes ??= Load();

    public static SceneInfo? Find(string? id) => id == null ? null : All.FirstOrDefault(s => s.Id == id);

    private static List<SceneInfo> Load()
    {
        var list = new List<SceneInfo>();
        try
        {
            if (!Directory.Exists(Folder)) return list;
            foreach (var dir in Directory.GetDirectories(Folder))
            {
                string manifest = Path.Combine(dir, "scene.json");
                if (!File.Exists(manifest)) continue;
                try
                {
                    var obj = JsonNode.Parse(File.ReadAllText(manifest)) as JsonObject;
                    if (obj == null) continue;
                    string id = Path.GetFileName(dir);
                    obj["id"] = id;
                    list.Add(new SceneInfo
                    {
                        Id = id,
                        Title = obj["title"]?.GetValue<string>() ?? id,
                        Manifest = obj
                    });
                }
                catch (Exception ex)
                {
                    Log.Write("Sahne okunamadı: " + manifest + " (" + ex.Message + ")");
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write("Sahne klasörü okunamadı: " + ex.Message);
        }
        return list.OrderBy(s => s.Manifest["order"]?.GetValue<int>() ?? 99).ToList();
    }
}
