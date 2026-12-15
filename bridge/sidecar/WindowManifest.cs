// ============================================================================
//  rynth-sidecar - WindowManifest.cs
//  The windows a plugin asks its host to draw, from its manifest of sections and windows
//  (RynthPluginGetSectionsJson, schema version 1: its "windows"), as RynthCore reads them
//  (UI/Sections/SectionManifest.cs): the window's title (its panel key), the surface the plugin
//  draws its body with (RynthPluginRenderEmbed), its first and least sizes, how it is drawn, and the
//  corner of the screen it first goes to ("corner").
//  A window for one server only ("server") is left out: the sidecar knows no server's name.
// ============================================================================

using System.Numerics;
using System.Text.Json;

namespace RynthSidecar;

/// <summary>One window a plugin's manifest asks for.</summary>
/// <param name="Frameless">No header, background or border: the plugin draws the whole window ("chrome": "none").</param>
/// <param name="EdgeToEdge">The body has no padding of the host's ("edgeToEdge").</param>
/// <param name="FitHeight">As tall as the plugin draws it; its width follows the text size ("fitHeight").</param>
/// <param name="DrawScale">Ctrl+wheel steps the size it draws at, not its text ("scale": "draw").</param>
/// <param name="Corner">Where it first goes on the screen ("corner": "top", "topRight", "bottomRight", ...); "" for anywhere.</param>
public sealed record WindowDecl(string Plugin, string Id, string Title, string Surface, Vector2 Size, Vector2 MinSize,
    bool Frameless, bool EdgeToEdge, bool FitHeight, bool DrawScale, string Corner = "");

public static class WindowManifest
{
    /// <summary>The windows in <paramref name="plugin"/>'s manifest; none for one that isn't JSON or has none.</summary>
    public static List<WindowDecl> Parse(string plugin, string json)
    {
        var found = new List<WindowDecl>();
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("windows", out JsonElement windows)
                || windows.ValueKind != JsonValueKind.Array)
                return found;
            foreach (JsonElement w in windows.EnumerateArray())
            {
                if (w.ValueKind != JsonValueKind.Object) continue;
                string title = Text(w, "title"), surface = Text(w, "surface");
                if (title.Length == 0 || surface.Length == 0 || Text(w, "server").Length > 0) continue;
                found.Add(new WindowDecl(plugin, Text(w, "id"), title, surface,
                    new Vector2(Number(w, "width"), Number(w, "height")),
                    new Vector2(Number(w, "minWidth"), Number(w, "minHeight")),
                    Text(w, "chrome") == "none", Flag(w, "edgeToEdge"), Flag(w, "fitHeight"), Text(w, "scale") == "draw",
                    Text(w, "corner")));
            }
        }
        catch (JsonException) { }
        return found;
    }

    /// <summary>The margin a window placed in a corner keeps from the screen's edges.</summary>
    public const float CornerMargin = 8f;

    /// <summary>
    /// Where a window of <paramref name="size"/> first goes for its <paramref name="corner"/> on a screen of
    /// <paramref name="screen"/>, as the engine places a manifest's window the first time; null for no corner.
    /// </summary>
    public static Vector2? CornerPlace(string corner, Vector2 size, Vector2 screen)
    {
        float m = CornerMargin;
        float left = m, centre = (screen.X - size.X) / 2, right = screen.X - size.X - m;
        float top = m, middle = (screen.Y - size.Y) / 2, bottom = screen.Y - size.Y - m;
        Vector2? at = corner.ToLowerInvariant() switch
        {
            "top" => new Vector2(centre, top),
            "topleft" => new Vector2(left, top),
            "topright" => new Vector2(right, top),
            "bottom" => new Vector2(centre, bottom),
            "bottomleft" => new Vector2(left, bottom),
            "bottomright" => new Vector2(right, bottom),
            "left" => new Vector2(left, middle),
            "right" => new Vector2(right, middle),
            _ => null,
        };
        return at is { } p ? Vector2.Max(p, Vector2.Zero) : null;
    }

    private static string Text(JsonElement o, string name) =>
        o.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static float Number(JsonElement o, string name) =>
        o.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.TryGetSingle(out float f) && float.IsFinite(f)
            ? Math.Max(0f, f) : 0f;

    private static bool Flag(JsonElement o, string name) =>
        o.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.True;
}
